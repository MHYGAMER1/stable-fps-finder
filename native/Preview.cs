using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class Preview
{
    private static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    private static readonly HashSet<string> Assets = new HashSet<string>(StringComparer.Ordinal)
    { "", "src/style.css", "src/analysis.js", "src/demo.js", "src/i18n.js", "src/app.js", "src/capture-ui.js" };
    private static readonly Regex ExeName = new Regex(@"\A[a-zA-Z0-9_][a-zA-Z0-9_(). -]{0,119}\.[eE][xX][eE]\z");
    private static readonly SemaphoreSlim Clients = new SemaphoreSlim(12);
    private static readonly object CaptureLock = new object();
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 20000000 };
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static bool captureBusy;
    private static int retryPid;
    private static DateTime retryUntil;
    private static string host;
    private static string basePath;

    private static void Main(string[] args)
    {
        TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        host = "127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
        var secret = new byte[24];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(secret);
        basePath = "/" + BitConverter.ToString(secret).Replace("-", "").ToLowerInvariant() + "/";
        var url = "http://" + host + basePath;
        Console.WriteLine("Stable FPS Finder — Capture Preview");
        Console.WriteLine("Open: " + url);
        Console.WriteLine("Close this window to stop.");
        Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            DxgiProbe.CancelCapture();
            listener.Stop();
        };
        if (Array.IndexOf(args, "--no-browser") < 0)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { Console.WriteLine("Open the address above in your browser."); }
        }

        try
        {
            while (true)
            {
                var client = listener.AcceptTcpClient();
                if (!Clients.Wait(0)) { client.Close(); continue; }
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { Handle(client); }
                    catch (IOException) { }
                    catch (SocketException) { }
                    catch (DecoderFallbackException) { }
                    finally { client.Close(); Clients.Release(); }
                });
            }
        }
        catch (SocketException) { }
        finally { listener.Stop(); }
    }

    private static void Handle(TcpClient client)
    {
        client.ReceiveTimeout = 4000;
        client.SendTimeout = 5000;
        var stream = client.GetStream();
        var request = new List<byte>();
        while (request.Count < 16384)
        {
            int b = stream.ReadByte();
            if (b < 0) return;
            request.Add((byte)b);
            int count = request.Count;
            if (count >= 4 && request[count - 4] == 13 && request[count - 3] == 10 &&
                request[count - 2] == 13 && request[count - 1] == 10) break;
        }
        if (request.Count == 16384) return;
        var lines = Encoding.ASCII.GetString(request.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.None);
        var parts = lines[0].Split(' ');
        if (parts.Length != 3 || parts[2] != "HTTP/1.1") return;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            var delimiter = line.IndexOf(':');
            if (delimiter <= 0) continue;
            var key = line.Substring(0, delimiter);
            if (headers.ContainsKey(key)) return;
            headers.Add(key, line.Substring(delimiter + 1).Trim());
        }
        if (Header(headers, "Host") != host || !parts[1].StartsWith(basePath, StringComparison.Ordinal))
        { Error(stream, 404, "not_found"); return; }

        var route = parts[1].Substring(basePath.Length);
        if (parts[0] == "GET" && Assets.Contains(route))
        {
            var file = route.Length == 0 ? "index.html" : route;
            var type = file.EndsWith(".html") ? "text/html" : file.EndsWith(".css") ? "text/css" : "text/javascript";
            Send(stream, 200, type, File.ReadAllBytes(Path.Combine(Root, file)));
            return;
        }
        if (parts[0] == "GET" && route == "api/status")
        { Reply(stream, 200, new { engine = "windows-dxgi", seconds = 30, delay = 5, canElevate = File.Exists(Path.Combine(Root, "native", "Stable FPS Capture Helper.exe")) }); return; }

        if (parts[0] == "GET" && route == "api/games") { Reply(stream, 200, new { games = ListOpenApps() }); return; }

        if (parts[0] != "POST" || (route != "api/capture" && route != "api/capture-elevated")) { Error(stream, 404, "not_found"); return; }
        int size;
        if (Header(headers, "Origin") != "http://" + host || Header(headers, "Content-Type") != "application/json" ||
            headers.ContainsKey("Transfer-Encoding") || !int.TryParse(Header(headers, "Content-Length"), out size) || size < 1 || size > 512)
        { Error(stream, 403, "invalid_request"); return; }

        var body = new byte[size];
        for (int offset = 0; offset < size;)
        {
            int length = stream.Read(body, offset, size - offset);
            if (length == 0) return;
            offset += length;
        }
        string exe = null;
        try
        {
            var input = new JavaScriptSerializer().Deserialize<Dictionary<string, string>>(Utf8.GetString(body));
            if (input != null) input.TryGetValue("exe", out exe);
        }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
        if (exe == null || !ExeName.IsMatch(exe)) { Error(stream, 400, "invalid_exe"); return; }
        int pid = ResolveProcess(exe);
        if (pid == 0) { Error(stream, 422, "game_not_found"); return; }
        if (pid < 0) { Error(stream, 422, "multiple_processes"); return; }
        Record(stream, pid, route == "api/capture-elevated");
    }

    private static List<object> ListOpenApps()
    {
        var apps = new SortedDictionary<string, string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.MainWindowHandle == IntPtr.Zero) continue;
                    var exe = process.ProcessName + ".exe";
                    if (!ExeName.IsMatch(exe) || apps.ContainsKey(exe)) continue;
                    var name = process.MainWindowTitle.Trim();
                    if (name.Length > 80) name = name.Substring(0, 80) + "…";
                    apps.Add(exe, name.Length == 0 ? exe : name + " (" + exe + ")");
                }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
            }
        }
        var result = new List<object>();
        foreach (var app in apps) result.Add(new { exe = app.Key, label = app.Value });
        return result;
    }

    private static int ResolveProcess(string exe)
    {
        var candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
        try
        {
            if (candidates.Length == 0) return 0;
            if (candidates.Length == 1) return candidates[0].Id;
            int selected = 0;
            foreach (var candidate in candidates)
            {
                if (candidate.MainWindowHandle == IntPtr.Zero) continue;
                if (selected != 0) return -1;
                selected = candidate.Id;
            }
            return selected == 0 ? -1 : selected;
        }
        catch (InvalidOperationException) { return 0; }
        catch (System.ComponentModel.Win32Exception) { return 0; }
        finally { foreach (var candidate in candidates) candidate.Dispose(); }
    }

    private static void Record(NetworkStream stream, int pid, bool elevated)
    {
        lock (CaptureLock)
        {
            if (captureBusy) { Error(stream, 409, "busy"); return; }
            if (elevated && (retryPid != pid || DateTime.UtcNow > retryUntil))
            { Error(stream, 422, "retry_normal"); return; }
            if (!elevated) retryPid = 0;
            captureBusy = true;
        }
        try
        {
            var csv = elevated ? CaptureBroker.Record(pid) : DxgiProbe.RecordCsv(pid, 5);
            if (!csv.StartsWith("Frame Time (ms)\n", StringComparison.Ordinal)) Error(stream, 422, "invalid_csv");
            else Reply(stream, 200, new { csv = csv });
            lock (CaptureLock) retryPid = 0;
        }
        catch (Exception error)
        {
            var kind = elevated ? error.Message : DxgiProbe.ErrorKind(error);
            if (!elevated && kind == "permissions")
            {
                lock (CaptureLock) { retryPid = pid; retryUntil = DateTime.UtcNow.AddMinutes(3); }
                kind = "elevation_available";
            }
            Error(stream, 422, kind);
        }
        finally { lock (CaptureLock) captureBusy = false; }
    }

    private static string Header(Dictionary<string, string> headers, string key)
    { string value; return headers.TryGetValue(key, out value) ? value : ""; }

    private static void Error(NetworkStream stream, int code, string value)
    { Console.WriteLine(DateTime.Now.ToString("HH:mm:ss") + " " + value); Reply(stream, code, new { error = value }); }

    private static void Reply(NetworkStream stream, int code, object value)
    {
        string body;
        lock (Json) body = Json.Serialize(value);
        Send(stream, code, "application/json", Utf8.GetBytes(body));
    }

    private static void Send(NetworkStream stream, int code, string type, byte[] body)
    {
        var status = code == 200 ? "OK" : code == 404 ? "Not Found" : code == 403 ? "Forbidden" :
            code == 409 ? "Conflict" : code == 422 ? "Unprocessable Content" : code == 503 ? "Service Unavailable" : "Bad Request";
        var headers = Encoding.ASCII.GetBytes("HTTP/1.1 " + code + " " + status + "\r\nContent-Type: " + type +
            "; charset=utf-8\r\nContent-Length: " + body.Length + "\r\nConnection: close\r\nCache-Control: no-store\r\n" +
            "X-Content-Type-Options: nosniff\r\nReferrer-Policy: no-referrer\r\n\r\n");
        stream.Write(headers, 0, headers.Length);
        stream.Write(body, 0, body.Length);
    }
}