using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Globalization;
using System.Text;

internal static class CaptureBroker
{
    internal static string Record(int pid)
    {
        var token = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var accept = listener.AcceptTcpClientAsync();
            var nativeDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "native");
            var executable = Path.Combine(nativeDir, "Stable FPS Capture Helper.exe");
            var args = "--capture " + pid.ToString(CultureInfo.InvariantCulture) + " " +
                port.ToString(CultureInfo.InvariantCulture) + " " + token;
            var info = new ProcessStartInfo(executable, args)
            {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = nativeDir, WindowStyle = ProcessWindowStyle.Hidden
            };
            using (var worker = Process.Start(info))
            {
                var clock = Stopwatch.StartNew();
                while (!accept.Wait(200))
                {
                    if (worker == null || worker.HasExited || clock.Elapsed.TotalSeconds > 15)
                        throw new InvalidOperationException("helper_no_connection");
                }
                using (var client = accept.Result)
                using (var reader = new StreamReader(client.GetStream(), new UTF8Encoding(false, true)))
                {
                    client.ReceiveTimeout = 55000;
                    if (reader.ReadLine() != token) throw new InvalidOperationException("helper_invalid_response");
                    var status = reader.ReadLine();
                    if (status != "ok")
                    {
                        if (status == "no_frames" || status == "multiple_streams" || status == "events_lost" ||
                            status == "unsupported_windows" || status == "permissions" || status == "game_not_found" ||
                            status == "trace_failed") throw new InvalidOperationException(status);
                        throw new InvalidOperationException("helper_invalid_response");
                    }
                    var output = new StringBuilder();
                    var buffer = new char[8192];
                    int read;
                    while ((read = reader.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        if (output.Length + read > 4000000) throw new InvalidOperationException("helper_invalid_response");
                        output.Append(buffer, 0, read);
                    }
                    return output.ToString();
                }
            }
        }
        catch (Win32Exception error)
        { throw new InvalidOperationException(error.NativeErrorCode == 1223 ? "elevation_cancelled" : "helper_launch:" + error.NativeErrorCode); }
        catch (IOException) { throw new InvalidOperationException("helper_invalid_response"); }
        finally { listener.Stop(); }
    }
}