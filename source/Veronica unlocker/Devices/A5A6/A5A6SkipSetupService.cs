using System;
using System.IO;
using System.Xml.Linq;

namespace VeronicaUnlocker.Devices.A5A6;

internal sealed record A5A6SkipSetupResult(bool Applied, bool Confirmed, string Detail,
    bool RequiresSetupState = true);

/// <summary>
/// Opt-in setup step for A5/A6 devices. It writes the PurpleBuddy completion
/// state, including the SetupState value Setup Assistant uses on iOS 9+, through
/// the lockdown service so it also works on devices that do not have SSH.
/// </summary>
internal static class A5A6SkipSetupService
{
    // iOS mirrors writes made to the lower-case domain into the upper-case
    // domain that Setup Assistant reads. Reading the upper-case domain is what
    // the device and ideviceinfo expose after the write.
    private const string WriteDomain = "com.apple.purplebuddy";
    private const string ReadDomain = "com.apple.PurpleBuddy";
    private const string CompletedState = "SetupCompleted";

    // Pane flags used by the setup UI. They are written before the completion
    // state so a later setup pane cannot re-prompt even if it is launched.
    private static readonly string[] PresentedKeys =
    [
        "AssistantPresented", "DictationPresented", "WiFiPresented", "SafetyPresented",
        "ScreenTimePresented", "MesaPresented", "PBDiagnostics", "AppleIDPB10Presented",
        "AssistantSOffered", "PBAppActivity2Presented", "HSA2UpgradeMiniBuddy3Ran",
        "PaymentMiniBuddy4Ran"
    ];

    internal static A5A6SkipSetupResult Apply(string libPath, string udid, Action<string>? log = null)
    {
        try
        {
            bool requiresSetupState;
            using (var client = new A5A6LockdownClient(libPath, udid))
            {
                XDocument before = Read(client);
                // Older iOS builds may not expose SetupState at all. Only require
                // it when the device already uses it, so legacy devices keep the
                // two-flag behaviour while iOS 9+ gets the state that actually
                // dismisses Setup Assistant.
                string? productVersion = ReadString(client, "ProductVersion", log);
                requiresSetupState = SetupPreferences.Value(before, "SetupState") != null ||
                                     !IsIos8OrOlder(productVersion);
                if (IsComplete(before, requiresSetupState))
                {
                    const string already = "Setup preferences already report completion; no values were changed.";
                    log?.Invoke(already);
                    return new(false, true, already, requiresSetupState);
                }

                string? buildVersion = ReadString(client, "BuildVersion", log);
                string? hardwareModel = ReadString(client, "HardwareModel", log);

                // Set the visible language values first. They are optional.
                TryOptional(client, "Language", () => SetString(client, "Language", "en-US"), log);
                TryOptional(client, "Locale", () => SetString(client, "Locale", "en_US"), log);
                TryOptional(client, "UserChoseLanguage", () => SetBool(client, "UserChoseLanguage", true), log);

                // The upgrade mini-buddy checks the build identity and migration
                // version before it will trust the completion state.
                if (buildVersion is { Length: > 0 })
                    TryOptional(client, "buildVersion", () => SetString(client, "buildVersion", buildVersion), log);
                if (hardwareModel is { Length: > 0 })
                    TryOptional(client, "hardwareModel", () => SetString(client, "hardwareModel", hardwareModel), log);
                TryOptional(client, "setupMigratorVersion", () => SetUint(client, "setupMigratorVersion", 99), log);

                foreach (string key in PresentedKeys)
                    TryOptional(client, key, () => SetBool(client, key, true), log);

                // These are the values Setup Assistant checks. SetupState is
                // written last: on iOS 9 it is the value that makes Setup.app
                // leave its UI. SetupDone/SetupFinishedAllSteps alone are not
                // enough and caused Skip Setup to report success while the
                // device stayed in Setup Assistant.
                SetBool(client, "SetupDone", true);
                SetBool(client, "SetupFinishedAllSteps", true);
                SetBool(client, "BuddySetupDone", true);
                SetBool(client, "ForceNoBuddy", true);
                SetString(client, "SetupState", CompletedState);
                log?.Invoke("Wrote SetupState=" + CompletedState + " and the setup completion flags.");
            }

            // lockdownd_get_value can keep returning the pre-write domain for the
            // remainder of the session that performed the write, and the mirrored
            // upper-case domain can take a moment to appear. Poll with a fresh
            // connection so a slow mirror is not reported as a failed write.
            bool completed = false;
            string readbackError = "";
            for (int attempt = 0; attempt < 6 && !completed; attempt++)
            {
                if (attempt > 0) Thread.Sleep(750);
                try
                {
                    using var verifyClient = new A5A6LockdownClient(libPath, udid);
                    XDocument after = Read(verifyClient);
                    completed = IsComplete(after, requiresSetupState);
                    if (!completed)
                        log?.Invoke("Setup completion flags are not visible yet (read-back " +
                                    (attempt + 1) + "/6): " + Describe(after));
                }
                catch (Exception error)
                {
                    readbackError = error.Message;
                    log?.Invoke("Setup completion read-back " + (attempt + 1) + "/6 failed: " + error.Message);
                }
            }

            string detail = completed
                ? "Setup completion flags were written and verified in the PurpleBuddy domain."
                : "The device accepted setup flags, but the completion values could not be read back." +
                  (readbackError.Length == 0 ? "" : " Last error: " + readbackError);
            log?.Invoke(detail);
            return new(true, completed, detail, requiresSetupState);
        }
        catch (Exception error)
        {
            string detail = "Skip setup could not be applied: " + error.Message;
            log?.Invoke(detail);
            return new(false, false, detail);
        }
    }

    internal static A5A6SkipSetupResult Verify(A5A6SkipSetupResult previous, string libPath, string udid,
        Action<string>? log = null)
    {
        if (!previous.Applied) return previous;
        try
        {
            using var client = new A5A6LockdownClient(libPath, udid);
            XDocument document = Read(client);
            bool completed = IsComplete(document, previous.RequiresSetupState);
            string detail = completed
                ? "Setup completion flags persisted after the restart."
                : "Setup completion flags were not present after the restart: " + Describe(document);
            log?.Invoke(detail);
            return previous with { Confirmed = completed, Detail = previous.Detail + " " + detail };
        }
        catch (Exception error)
        {
            string detail = "Skip setup could not be verified after the restart: " + error.Message;
            log?.Invoke(detail);
            return previous with { Confirmed = false, Detail = previous.Detail + " " + detail };
        }
    }

    private static bool IsComplete(XDocument document, bool requireSetupState)
    {
        if (!SetupPreferences.Completed(document)) return false;
        if (!requireSetupState) return true;
        return string.Equals(SetupPreferences.Value(document, "SetupState")?.Value.Trim(),
            CompletedState, StringComparison.Ordinal);
    }

    private static string Describe(XDocument document)
    {
        string[] keys = ["SetupDone", "SetupFinishedAllSteps", "SetupState", "ForceNoBuddy"];
        var parts = new string[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            XElement? value = SetupPreferences.Value(document, keys[i]);
            parts[i] = keys[i] + "=" + (value == null ? "<missing>" : value.Name.LocalName + ":" + value.Value);
        }
        return string.Join(", ", parts);
    }

    private static bool IsIos8OrOlder(string? productVersion)
    {
        // An unknown version is treated as modern so SetupState is still
        // required. Only an explicitly parsed iOS 8-or-older version falls back
        // to the legacy two-flag check.
        if (string.IsNullOrWhiteSpace(productVersion)) return false;
        int dot = productVersion.IndexOf('.');
        string majorText = dot < 0 ? productVersion : productVersion[..dot];
        return int.TryParse(majorText, out int major) && major <= 8;
    }

    private static string? ReadString(A5A6LockdownClient client, string key, Action<string>? log)
    {
        try
        {
            string? value = client.ReadStringValue(null, key);
            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
            log?.Invoke("The device did not return " + key + ".");
        }
        catch (Exception error)
        {
            log?.Invoke("Could not read " + key + ": " + error.Message);
        }
        return null;
    }

    private static XDocument Read(A5A6LockdownClient client)
    {
        try
        {
            return client.ReadDomain(ReadDomain);
        }
        catch (IOException)
        {
            // A few old builds expose only the lower-case domain.
            return client.ReadDomain(WriteDomain);
        }
    }

    private static void SetBool(A5A6LockdownClient client, string key, bool value)
    {
        try
        {
            client.SetBool(WriteDomain, key, value);
        }
        catch (IOException)
        {
            client.SetBool(ReadDomain, key, value);
        }
    }

    private static void SetString(A5A6LockdownClient client, string key, string value)
    {
        try
        {
            client.SetString(WriteDomain, key, value);
        }
        catch (IOException)
        {
            client.SetString(ReadDomain, key, value);
        }
    }

    private static void SetUint(A5A6LockdownClient client, string key, ulong value)
    {
        try
        {
            client.SetUint(WriteDomain, key, value);
        }
        catch (IOException)
        {
            client.SetUint(ReadDomain, key, value);
        }
    }

    private static void TryOptional(A5A6LockdownClient client, string key, Action action, Action<string>? log)
    {
        try
        {
            action();
            log?.Invoke("Set optional setup preference " + key + ".");
        }
        catch (Exception error)
        {
            log?.Invoke("Could not set optional setup preference " + key + ": " + error.Message);
        }
    }
}
