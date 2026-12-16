using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Renci.SshNet;

namespace VeronicaUnlocker
{
    public static class BypassManager
    {
        private static string libPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lib");
        internal static CompletionTicket? PendingNotification { get; private set; }
        internal static bool RestartRequested { get; private set; }
        internal static string NotificationPreparationError { get; private set; } = "";

        public static bool RunFullBypassSequence(string pt, IProgress<SequenceProgress>? progress)
            => RunFullBypassSequence(pt, progress, "");

        internal static bool RunFullBypassSequence(string pt, IProgress<SequenceProgress>? progress, string selectedUdid)
        {
            SequenceDiagnostics.Reset();
            PendingNotification = null;
            RestartRequested = false;
            NotificationPreparationError = "";
            try
            {
                DeviceFirmwareInfo firmware = new DeviceFirmwareReader(new DeviceToolRunner(libPath))
                    .ReadAsync(selectedUdid, pt).GetAwaiter().GetResult();
                string iosVersion = firmware.ProductVersion;
                SequenceDiagnostics.Write($"Device firmware: {firmware.ProductType}; iOS {firmware.ProductVersion}; build {firmware.BuildVersion} (read from selected device).");

                // ---   12  14.8.1 () ---
                if (IsLegacyVersion(iosVersion))
                {
                    UpdateProgress(progress, 10, "Running legacy activation script");
                    if (RunLegacyActivationScript(progress))
                    {
                        UpdateProgress(progress, 100, "Legacy activation sequence completed");
                        return true;
                    }
                    return false;
                }
                // ---      ( 15 ---
                else
                {
                    SequenceDiagnostics.SetStage("Opening device SSH session");
                    using (SshClient ssh = DeviceSshSession.CreateSshClient())
                    {
                        ssh.Connect();
                        if (!ssh.IsConnected) return SequenceDiagnostics.Fail("SSH session did not connect.");

                        EnsureRootlessPrerequisites(ssh);
                        SequenceDiagnostics.SetStage("Preparing " + ProductBrand.Name + " completion notification");
                        try
                        {
                            using var notificationSession = new NotificationRemote();
                            PendingNotification = CompletionNotification.Prepare(notificationSession);
                        }
                        catch (Exception alertError)
                        {
                            // The alert is optional. Never let its preparation stop
                            // activation or hide the real activation result.
                            PendingNotification = null;
                            NotificationPreparationError = alertError.Message;
                            SequenceDiagnostics.Write("Completion alert preparation failed; activation will continue. " +
                                alertError.Message);
                        }
                        UpdateProgress(progress, 15, "Preparing device services");
                        SequenceDiagnostics.SetStage("Preparing device services");
                        ExecuteCommands(ssh, HookingEngine.GetRootlessPreparationCommands());

                        UpdateProgress(progress, 35, "Processing device data");
                        SequenceDiagnostics.SetStage("Processing device data");
                        ExecuteCommands(ssh, BypassEngine.GetHelloBypassCommands());

                        UpdateProgress(progress, 55, "Restoring device service state");
                        SequenceDiagnostics.SetStage("Restoring device service state");
                        ExecuteCommands(ssh, NetworkEngine.GetNetworkStabilityCommands());

                        UpdateProgress(progress, 75, "Refreshing device caches");
                        SequenceDiagnostics.SetStage("Refreshing device caches");
                        ExecuteCommands(ssh, SecurityEngine.GetPersistenceCommands());

                        ssh.Disconnect();
                    }

                    UpdateProgress(progress, 85, "Rebuilding the MobileGestalt cache");

                    //   
                    bool gestaltSuccess = Task.Run(() => AutoMakeGestalt(progress)).Result;
                    if (!gestaltSuccess)
                    {
                        if (string.IsNullOrWhiteSpace(SequenceDiagnostics.LastError))
                            SequenceDiagnostics.Fail("Cache processing did not complete.");
                        return false;
                    }

                    UpdateProgress(progress, 95, "Verifying the resulting cache file");

                    // Verify the resulting cache before requesting a userspace restart.
                    SequenceDiagnostics.SetStage("Checking resulting cache file");
                    using (SshClient sshFinal = DeviceSshSession.CreateSshClient())
                    {
                        sshFinal.Connect();
                        if (sshFinal.IsConnected)
                        {
                            var checkCmd = sshFinal.RunCommand("ls /private/var/containers/Shared/SystemGroup/systemgroup.com.apple.mobilegestaltcache/Library/Caches/com.apple.MobileGestalt.plist");
                            if (checkCmd.ExitStatus == 0)
                            {
                                RunRequiredCommand(sshFinal, "sync", "Flushing cache writes before userspace restart");
                                SequenceDiagnostics.SetStage("Requesting userspace restart; reconnect to verify device state");
                                RestartRequested = true;
                                // Refresh service processes as well as SpringBoard. Never fall back to a full reboot.
                                try
                                {
                                    RunRequiredCommand(sshFinal, "launchctl reboot userspace", "Requesting userspace restart");
                                }
                                catch (Renci.SshNet.Common.SshConnectionException restartError)
                                {
                                    SequenceDiagnostics.Write("SSH disconnected during restart request; the UI must verify a new SpringBoard process before reporting success. " + restartError.Message);
                                }
                                catch (Renci.SshNet.Common.SshOperationTimeoutException restartError)
                                {
                                    SequenceDiagnostics.Write("Restart reply timed out; a new SpringBoard process must be verified before reporting success. " + restartError.Message);
                                }
                            }
                            else
                            {
                                sshFinal.Disconnect();
                                return SequenceDiagnostics.Fail("The generated cache file could not be found: " + checkCmd.Error);
                            }
                            sshFinal.Disconnect();
                        }
                        else
                        {
                            return SequenceDiagnostics.Fail("The final SSH session did not connect.");
                        }
                    }

                    UpdateProgress(progress, 100, "Device sequence completed");
                    return true;
                }
            }
            catch (Exception error)
            {
                return SequenceDiagnostics.Fail(error);
            }
        }

        internal static async Task<bool> AutoMakeGestalt(IProgress<SequenceProgress>? progress)
        {
            bool result = false;
            string baseRemotePath = RootlessPreflight.CacheDirectory;
            string pathMobileGestalt = baseRemotePath + "com.apple.MobileGestalt.plist";
            // A new directory is created exclusively for each attempt. Preserve
            // snapshots from older runs, including any existing temp.plist.
            string remoteWorkDirectory = baseRemotePath + ".veronica-unlocker-" + Guid.NewGuid().ToString("N");
            string pathTempGestalt = remoteWorkDirectory + "/intermediate.plist";
            string localBaseDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "work", "imobiledevice");

            try
            {
                DeleteFolderatutmpA1();
                Directory.CreateDirectory(localBaseDir);

                using (SshClient ssh = DeviceSshSession.CreateSshClient())
                using (ScpClient scp = DeviceSshSession.CreateScpClient())
                {
                    ssh.Connect();
                    scp.Connect();

                    if (!ssh.IsConnected || !scp.IsConnected) return SequenceDiagnostics.Fail("SSH or file-transfer session did not connect.");

                    // Cache files live on the data volume. Never remount / in this rootless path.
                    EnsureRootlessPrerequisites(ssh);

                    RunRequiredCommand(ssh, $"mkdir -m 700 '{remoteWorkDirectory}'", "Creating a separate cache snapshot directory");
                    SequenceDiagnostics.Write("Intermediate cache snapshot location: " + pathTempGestalt);

                    //      
                    SequenceDiagnostics.SetStage("Uploading device helper files");
                    UploadFileFromLib(scp, "getkey", baseRemotePath + "getkey");
                    UploadFileFromLib(scp, "z", baseRemotePath + "z");
                    UploadFileFromLib(scp, "recache", baseRemotePath + "recache");

                    Thread.Sleep(2000);

                    //   
                    RunRequiredCommand(ssh,
                        $"chmod +x {baseRemotePath}getkey {baseRemotePath}z {baseRemotePath}recache",
                        "Setting execute permission on the three uploaded helper files");

                    //    
                    RunRequiredCommand(ssh, baseRemotePath + "recache", "Running cache rebuild helper");
                    RunRequiredCommand(ssh, baseRemotePath + "z", "Running cache processing helper");
                    RunRequiredCommand(ssh, $"mv '{pathMobileGestalt}' '{pathTempGestalt}'", "Preserving intermediate cache file in this attempt's directory");
                    RunRequiredCommand(ssh, baseRemotePath + "recache", "Running cache rebuild helper");

                    UpdateProgress(progress, 90, "Downloading the generated cache files");

                    // 
                    SequenceDiagnostics.SetStage("Downloading generated cache files");
                    scp.Download(pathMobileGestalt, new DirectoryInfo(localBaseDir));
                    using (var snapshot = new FileStream(Path.Combine(localBaseDir, "temp.plist"), FileMode.CreateNew, FileAccess.Write))
                        scp.Download(pathTempGestalt, snapshot);

                    Thread.Sleep(500);

                    scp.Disconnect();
                    ssh.Disconnect();
                }

                //
                string localTempPlist = Path.Combine(localBaseDir, "temp.plist");
                string localGestaltPlist = Path.Combine(localBaseDir, "com.apple.MobileGestalt.plist");

                foreach (string downloaded in new[] { localTempPlist, localGestaltPlist })
                    if (File.Exists(downloaded))
                        SequenceDiagnostics.Write("Downloaded " + Path.GetFileName(downloaded) + " SHA256: " +
                            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(downloaded))));
                SequenceDiagnostics.SetStage("Merging local cache data");
                if (MergePlistCacheData(localTempPlist, localGestaltPlist))
                {
                    string localPlistPath = Path.Combine(localBaseDir, "com.apple.MobileGestalt.plist");
                    if (File.Exists(localPlistPath))
                    {
                        SequenceDiagnostics.SetStage("Uploading processed cache file");
                        using (ScpClient scpUpload = DeviceSshSession.CreateScpClient())
                        {
                            scpUpload.Connect();
                            if (scpUpload.IsConnected)
                            {
                                await Task.Run(() =>
                                {
                                    scpUpload.Upload(new FileInfo(localPlistPath), pathMobileGestalt);
                                });
                                SequenceDiagnostics.SetStage("Verifying uploaded cache bytes");
                                using var uploaded = new MemoryStream();
                                scpUpload.Download(pathMobileGestalt, uploaded);
                                byte[] expected = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(localPlistPath));
                                byte[] actual = System.Security.Cryptography.SHA256.HashData(uploaded.ToArray());
                                if (!expected.AsSpan().SequenceEqual(actual))
                                    return SequenceDiagnostics.Fail("Uploaded cache does not match local output. Userspace restart was not requested.");
                                SequenceDiagnostics.Write("Uploaded cache SHA256 verified: " + Convert.ToHexString(actual));
                                scpUpload.Disconnect();
                                result = true;
                            }
                        }
                    }
                }
            }
            catch (Exception error)
            {
                SequenceDiagnostics.Fail(error);
                result = false;
            }
            finally
            {
                DeleteFolderatutmpA1();
            }
            return result;
        }

        private static void UploadFileFromLib(ScpClient scp, string fileName, string remotePath)
        {
            string localFilePath = Path.Combine(libPath, fileName);
            if (!File.Exists(localFilePath)) throw new FileNotFoundException("A required device helper is missing.", localFilePath);
            if (File.Exists(localFilePath))
            {
                using (FileStream fs = new FileStream(localFilePath, FileMode.Open, FileAccess.Read))
                {
                    scp.Upload(fs, remotePath);
                }
            }
        }

        private static void DeleteFolderatutmpA1()
        {
            try
            {
                string localBaseDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "work", "imobiledevice");
                if (Directory.Exists(localBaseDir))
                {
                    Directory.Delete(localBaseDir, true);
                }
            }
            catch { }
        }

        private static bool MergePlistCacheData(string sourcePath, string destinationPath)
        {
            try
            {
                if (!File.Exists(sourcePath) || !File.Exists(destinationPath))
                    return SequenceDiagnostics.Fail("One or both downloaded cache files are missing.");
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = Path.Combine(libPath, "libplist.exe"),
                    WorkingDirectory = libPath,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                psi.ArgumentList.Add(sourcePath);
                psi.ArgumentList.Add(destinationPath);
                using (Process? p = Process.Start(psi))
                {
                    if (p == null) return SequenceDiagnostics.Fail("Local cache processor did not start.");
                    Task<string> output = p.StandardOutput.ReadToEndAsync();
                    Task<string> error = p.StandardError.ReadToEndAsync();
                    p.WaitForExit();
                    Task.WaitAll(output, error);
                    if (p.ExitCode != 0)
                        return SequenceDiagnostics.Fail("Local cache processor exited with " + p.ExitCode + ": " + error.Result + " " + output.Result);
                    return File.Exists(destinationPath) || SequenceDiagnostics.Fail("Local cache processor output file is missing.");
                }
            }
            catch (Exception error)
            {
                return SequenceDiagnostics.Fail(error);
            }
        }

        private static void UpdateProgress(IProgress<SequenceProgress>? progress, int val, string stage)
        {
            progress?.Report(new SequenceProgress(Math.Clamp(val, 0, 100), stage));
        }

        private static void EnsureRootlessPrerequisites(SshClient ssh)
        {
            SequenceDiagnostics.SetStage("Checking jailbreak environment and data-volume prerequisites");
            CompatibilityResult result = RootlessPreflight.CheckCurrentEnvironment(commandText =>
            {
                using var command = ssh.CreateCommand(commandText);
                command.CommandTimeout = TimeSpan.FromSeconds(10);
                command.Execute();
                return new RemoteProbe(command.ExitStatus, command.Error, command.Result);
            });
            SequenceDiagnostics.Write(result.Detail);
            if (!result.Ready) throw new NotSupportedException(result.Detail);
        }

        private static void ExecuteCommands(SshClient ssh, List<string> cmdList)
        {
            string stage = SequenceDiagnostics.Stage;
            for (int index = 0; index < cmdList.Count; index++)
                RunRequiredCommand(ssh, cmdList[index], stage + " / command " + (index + 1));
        }

        private static void RunRequiredCommand(SshClient ssh, string commandText, string stage)
        {
            SequenceDiagnostics.SetStage(stage);
            var command = ssh.RunCommand(commandText);
            if (command.ExitStatus != 0)
                throw new InvalidOperationException("Remote command returned " + command.ExitStatus + ": " + command.Error + " " + command.Result);
        }

        private static bool IsLegacyVersion(string version)
        {
            try
            {
                Version v;
                if (Version.TryParse(version, out v))
                {
                    Version low = new Version(12, 0);
                    Version high = new Version(14, 8, 1);
                    return v >= low && v <= high;
                }
            }
            catch
            {
            }
            return false;
        }

        private static bool RunLegacyActivationScript(IProgress<SequenceProgress>? progress)
        {
            try
            {
                using (SshClient ssh = DeviceSshSession.CreateSshClient())
                using (ScpClient scp = DeviceSshSession.CreateScpClient())
                {
                    ssh.Connect();
                    scp.Connect();
                    ssh.MountUnionRW();
                    UpdateProgress(progress, 30, "Preparing the legacy filesystem snapshot");

                    ssh.RunCommand("snappy -f / -r `snappy -f / -l | sed -n 2p` -t orig-fs");
                    ssh.RunCommand("rm -rf /usr/libexec/substrate /usr/libexec/substrated /usr/bin/cycc /usr/bin/cynject /./Library/Frameworks/* /usr/lib/cycript0.9 /usr/lib/libsubstrate.dylib /Library/MobileSubstrate /usr/include/substrate.h /usr/lib/substrate");

                    UpdateProgress(progress, 70, "Removing legacy substrate files");
                    Thread.Sleep(1000);
                    UpdateProgress(progress, 90, "Finalizing the legacy sequence");

                    scp.Disconnect();
                    ssh.Disconnect();
                    return true;
                }
            }
            catch (Exception error)
            {
                return SequenceDiagnostics.Fail(error);
            }
        }

        private static void MountUnionRW(this SshClient ssh)
        {
            try
            {
                ssh.RunCommand("mount -o rw,union,update /");
            }
            catch
            {
            }
        }
    }

    public static class HookingEngine
    {
        public static List<string> GetRootlessPreparationCommands()
        {
            return new List<string>
            {
                "launchctl unload /System/Library/LaunchDaemons/com.apple.commcenter.plist"
            };
        }
    }

    public static class BypassEngine
    {
        public static List<string> GetHelloBypassCommands()
        {
            return new List<string>
            {
                "rm -rf /var/mobile/Library/Accounts/*",
                "rm -rf /var/containers/Data/System/*/Library/Caches/*"
            };
        }
    }

    public static class NetworkEngine
    {
        public static List<string> GetNetworkStabilityCommands()
        {
            return new List<string>
            {
                "launchctl load /System/Library/LaunchDaemons/com.apple.commcenter.plist"
            };
        }
    }

    public static class SecurityEngine
    {
        public static List<string> GetPersistenceCommands()
        {
            return new List<string>
            {
                "uicache -a",
                "sync"
            };
        }
    }
}
