using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace VeronicaUnlocker.Devices.A5A6;

/// <summary>
/// Local HTTP service used only for the duration of an A5/A6 activation.
/// iOS's media downloader requests the patched MobileGestalt plist from here.
/// </summary>
internal sealed class A5A6BackendServer : IDisposable
{
    private const string ServerVersion = "A5Backend/1.0";

    private static readonly Regex ModelPattern = new(@"model/([A-Za-z0-9,]+)", RegexOptions.Compiled);
    private static readonly Regex BuildPattern = new(@"build/([A-Za-z0-9]+)", RegexOptions.Compiled);

    private readonly TcpListener listener;
    private readonly CancellationTokenSource cancellation = new();
    private readonly ConcurrentDictionary<TcpClient, byte> clients = new();
    private readonly Task acceptTask;
    private readonly string plistsRoot;
    private int requestCount;
    private int plistRequestCount;

    private A5A6BackendServer(TcpListener listener, string plistsRoot, string address)
    {
        this.listener = listener;
        this.plistsRoot = plistsRoot;
        this.BaseUrl = "http://" + address + ":" + ((IPEndPoint)listener.LocalEndpoint).Port + "/server.php";
        this.acceptTask = Task.Run(() => this.AcceptLoopAsync(this.cancellation.Token));
    }

    internal string BaseUrl { get; }
    internal int RequestCount => Volatile.Read(ref this.requestCount);
    internal int PlistRequestCount => Volatile.Read(ref this.plistRequestCount);

    internal static A5A6BackendServer Start(string plistsRoot, int preferredPort = 8080, bool allowFallback = true)
    {
        if (!Directory.Exists(plistsRoot))
            throw new DirectoryNotFoundException("The A5/A6 plist workspace is missing: " + plistsRoot);

        string address = GetLanAddress();
        if (address.Length == 0)
            throw new IOException("No usable LAN IPv4 address was found. Connect this PC to the same Wi-Fi/router as the device.");

        Exception? lastError = null;
        int lastPort = allowFallback ? preferredPort + 10 : preferredPort;
        for (int port = preferredPort; port <= lastPort; port++)
        {
            var listener = new TcpListener(IPAddress.Any, port);
            listener.ExclusiveAddressUse = true;
            try
            {
                listener.Start(64);
                var server = new A5A6BackendServer(listener, plistsRoot, address);
                A5A6Log.Write("A5/A6 server listening at " + server.BaseUrl + " (all IPv4 interfaces).");
                return server;
            }
            catch (Exception error) when (error is SocketException or UnauthorizedAccessException)
            {
                listener.Stop();
                lastError = error;
                A5A6Log.Write("A5/A6 server port " + port + " is unavailable: " + error.Message);
            }
        }

        throw new IOException("Could not start the local A5/A6 server on port " + preferredPort + "." +
                              (allowFallback ? " Ports " + preferredPort + "-" + lastPort + " were tried." : "") +
                              " " + (lastError?.Message ?? ""), lastError);
    }

    internal static string GetLanAddress()
    {
        var candidates = new List<(string Address, int Score, string Interface)>();
        foreach (NetworkInterface network in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (network.OperationalStatus != OperationalStatus.Up ||
                network.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;

            try
            {
                IPInterfaceProperties properties = network.GetIPProperties();
                bool hasGateway = properties.GatewayAddresses.Any(gateway =>
                    gateway.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !gateway.Address.Equals(IPAddress.Any));
                foreach (UnicastIPAddressInformation unicast in properties.UnicastAddresses)
                {
                    IPAddress address = unicast.Address;
                    if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address)) continue;
                    string text = address.ToString();
                    if (text.StartsWith("169.254.", StringComparison.Ordinal)) continue;

                    int score = hasGateway ? 100 : 0;
                    if (network.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) score += 30;
                    else if (network.NetworkInterfaceType == NetworkInterfaceType.Ethernet) score += 20;
                    if (IsPrivate(address)) score += 20;
                    string name = network.Name.ToLowerInvariant();
                    if (name.Contains("vethernet") || name.Contains("virtual") || name.Contains("vmware") ||
                        name.Contains("vbox") || name.Contains("hyper-v") || name.Contains("tailscale") ||
                        name.Contains("zerotier"))
                        score -= 60;
                    if (text.StartsWith("192.168.", StringComparison.Ordinal)) score += 10;
                    candidates.Add((text, score, network.Name + "/" + network.NetworkInterfaceType));
                }
            }
            catch (Exception error)
            {
                A5A6Log.Write("Could not inspect network interface " + network.Name + ": " + error.Message);
            }
        }

        foreach (var candidate in candidates.OrderByDescending(c => c.Score))
            A5A6Log.Write("LAN candidate " + candidate.Address + " score=" + candidate.Score + " interface=" + candidate.Interface);

        return candidates.OrderByDescending(c => c.Score).Select(c => c.Address).FirstOrDefault() ?? "";
    }

    private static bool IsPrivate(IPAddress address)
    {
        byte[] bytes = address.GetAddressBytes();
        return bytes[0] == 10 ||
               (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31) ||
               (bytes[0] == 192 && bytes[1] == 168);
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await this.listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) when (token.IsCancellationRequested) { break; }
            catch (Exception error)
            {
                A5A6Log.Write("A5/A6 server accept failed: " + error.Message);
                continue;
            }

            this.clients[client] = 0;
            _ = this.HandleClientAsync(client, token);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken token)
    {
        string remote = "unknown";
        try
        {
            remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
            client.NoDelay = true;
            using (client)
            using (NetworkStream stream = client.GetStream())
            {
                byte[] request = new byte[16 * 1024];
                int length = 0;
                int headerEnd = -1;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                while (length < request.Length)
                {
                    int read = await stream.ReadAsync(request.AsMemory(length), timeout.Token).ConfigureAwait(false);
                    if (read == 0) break;
                    length += read;
                    headerEnd = FindHeaderEnd(request, length);
                    if (headerEnd >= 0) break;
                }
                if (length == 0) return;
                if (headerEnd < 0)
                {
                    await SendAsync(stream, 400, "Bad Request", "text/plain", Encoding.ASCII.GetBytes("Bad Request"),
                        headOnly: false, token).ConfigureAwait(false);
                    return;
                }

                string headerText = Encoding.UTF8.GetString(request, 0, headerEnd);
                string[] lines = headerText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                string[] requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (requestLine.Length < 2)
                {
                    await SendAsync(stream, 400, "Bad Request", "text/plain", Encoding.ASCII.GetBytes("Bad Request"),
                        headOnly: false, token).ConfigureAwait(false);
                    return;
                }

                string method = requestLine[0].ToUpperInvariant();
                string path = requestLine[1].Split('?', 2)[0];
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon <= 0) continue;
                    headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
                }

                bool headOnly = method == "HEAD";
                if (method is not ("GET" or "HEAD"))
                {
                    Interlocked.Increment(ref this.requestCount);
                    A5A6Log.Write("HTTP " + remote + " " + method + " " + path + " -> 405");
                    await SendAsync(stream, 405, "Method Not Allowed", "text/plain",
                        Encoding.ASCII.GetBytes("Method Not Allowed"), headOnly, token).ConfigureAwait(false);
                    return;
                }

                Interlocked.Increment(ref this.requestCount);
                if (path is "/health" or "/healthz")
                {
                    A5A6Log.Write("HTTP " + remote + " " + method + " " + path + " -> 200 health");
                    await SendAsync(stream, 200, "OK", "text/plain", Encoding.ASCII.GetBytes("ok\n"), headOnly, token)
                        .ConfigureAwait(false);
                    return;
                }

                headers.TryGetValue("User-Agent", out string? userAgent);
                string model = ModelPattern.Match(userAgent ?? "").Groups[1].Value;
                string build = BuildPattern.Match(userAgent ?? "").Groups[1].Value;
                string plistPath = "";
                bool valid = model.Length > 0 && build.Length > 0 &&
                             A5A6Support.TryGetPlistPath(this.plistsRoot, model, build, out plistPath) &&
                             File.Exists(plistPath);
                if (!valid)
                {
                    A5A6Log.Write("HTTP " + remote + " " + method + " " + path + " -> 403 model=" +
                                  Quote(model) + " build=" + Quote(build) + " UA=" + Quote(userAgent ?? ""));
                    await SendAsync(stream, 403, "Forbidden", "text/plain", Encoding.ASCII.GetBytes("Forbidden"),
                        headOnly, token).ConfigureAwait(false);
                    return;
                }

                byte[] data = await File.ReadAllBytesAsync(plistPath, token).ConfigureAwait(false);
                Interlocked.Increment(ref this.plistRequestCount);
                A5A6Log.Write("HTTP " + remote + " " + method + " " + path + " -> 200 model=" + model +
                              " build=" + build + " bytes=" + data.Length);
                await SendPlistAsync(stream, data, headOnly, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            A5A6Log.Write("HTTP " + remote + " failed: " + error.Message);
        }
        finally
        {
            this.clients.TryRemove(client, out _);
            try { client.Close(); } catch { }
        }
    }

    private static int FindHeaderEnd(byte[] buffer, int length)
    {
        for (int i = 3; i < length; i++)
        {
            if (buffer[i - 3] == '\r' && buffer[i - 2] == '\n' && buffer[i - 1] == '\r' && buffer[i] == '\n')
                return i - 3;
        }
        for (int i = 1; i < length; i++)
            if (buffer[i - 1] == '\n' && buffer[i] == '\n') return i - 1;
        return -1;
    }

    private static Task SendPlistAsync(NetworkStream stream, byte[] data, bool headOnly, CancellationToken token)
    {
        string headers =
            "HTTP/1.1 200 OK\r\n" +
            "Server: " + ServerVersion + "\r\n" +
            "Content-Description: File Transfer\r\n" +
            "Content-Encoding: identity\r\n" +
            "Content-Type: application/xml\r\n" +
            "Content-Disposition: attachment; filename=\"patched.plist\"\r\n" +
            "Content-Length: " + data.Length + "\r\n" +
            "Cache-Control: must-revalidate\r\n" +
            "Pragma: public\r\n" +
            "Connection: close\r\n\r\n";
        return SendResponseAsync(stream, headers, headOnly ? Array.Empty<byte>() : data, token);
    }

    private static Task SendAsync(NetworkStream stream, int status, string reason, string contentType,
        byte[] body, bool headOnly, CancellationToken token)
    {
        string headers =
            "HTTP/1.1 " + status + " " + reason + "\r\n" +
            "Server: " + ServerVersion + "\r\n" +
            "Content-Type: " + contentType + "\r\n" +
            "Content-Length: " + body.Length + "\r\n" +
            "Connection: close\r\n\r\n";
        return SendResponseAsync(stream, headers, headOnly ? Array.Empty<byte>() : body, token);
    }

    private static async Task SendResponseAsync(NetworkStream stream, string headers, byte[] body, CancellationToken token)
    {
        byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(headerBytes, token).ConfigureAwait(false);
        if (body.Length > 0) await stream.WriteAsync(body, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    private static string Quote(string value) => "\"" + (value.Length > 500 ? value[..500] : value) + "\"";

    public void Dispose()
    {
        try { this.cancellation.Cancel(); } catch { }
        try { this.listener.Stop(); } catch { }
        foreach (TcpClient client in this.clients.Keys)
        {
            try { client.Close(); } catch { }
        }
        try { this.acceptTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
        A5A6Log.Write("A5/A6 server stopped. Requests=" + this.RequestCount +
                      ", plist responses=" + this.PlistRequestCount + ".");
        this.cancellation.Dispose();
    }
}
