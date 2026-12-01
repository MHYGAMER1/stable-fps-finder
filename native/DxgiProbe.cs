using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

internal static class DxgiProbe
{
    private static readonly Guid Dxgi = new Guid("ca11c036-0102-4a2d-a6ad-f03cfed5d3c9");
    private const uint RealTime = 0x100;
    private const uint Stop = 1;
    private static readonly ManualResetEvent Cancel = new ManualResetEvent(false);

    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--capture") return RunAsWorker(args);
        if (args.Length == 1 && args[0] == "--self-test") return SelfTest();
        var name = args.Length == 0 ? "PBZ" : args[0];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
        var processes = Process.GetProcessesByName(name);
        int pid = 0;
        try
        {
            var selected = processes.FirstOrDefault(p => p.MainWindowHandle != IntPtr.Zero);
            if (selected == null && processes.Length == 1) selected = processes[0];
            if (selected != null) pid = selected.Id;
        }
        finally { foreach (var process in processes) process.Dispose(); }
        if (pid == 0) { Console.WriteLine("GAME_NOT_FOUND — Start the game first."); Pause(); return 2; }

        Console.CancelKeyPress += (sender, e) => { e.Cancel = true; Cancel.Set(); };
        Console.WriteLine("DXGI capture probe — " + name + ".exe");
        Console.WriteLine("Switch to the game within 5 seconds. Capture lasts 30 seconds.");
        int exit = 0;
        try
        {
            if (Cancel.WaitOne(5000)) return 0;
            var frames = Capture(pid);
            if (frames.Length == 0) throw new InvalidOperationException("NO_FRAME_INTERVALS");
            Console.WriteLine("Intervals measured: " + frames.Length);
            Console.WriteLine("Average present rate: " + (1000.0 / frames.Average()).ToString("F2", CultureInfo.InvariantCulture));
        }
        catch (TraceException error)
        {
            Console.WriteLine(error.Stage + " — Windows status " + error.Status);
            exit = error.Status == 5 ? 5 : 1;
        }
        catch (EntryPointNotFoundException)
        {
            Console.WriteLine("UNSUPPORTED_WINDOWS — Windows 11 version 22H2 or newer is required.");
            exit = 1;
        }
        catch (InvalidOperationException error) { Console.WriteLine(error.Message); exit = 1; }
        Pause();
        return exit;
    }

    internal static void CancelCapture() { Cancel.Set(); }

    internal static string RecordCsv(int pid, int delay)
    {
        if (Cancel.WaitOne(delay * 1000)) throw new InvalidOperationException("CAPTURE_CANCELLED");
        using (var process = Process.GetProcessById(pid))
        {
            if (process.HasExited) throw new InvalidOperationException("game_not_found");
        }
        var frames = Capture(pid);
        if (frames.Length == 0) throw new InvalidOperationException("NO_FRAME_INTERVALS");
        return FramesToCsv(frames);
    }

    private static string FramesToCsv(double[] frames)
    {
        var csv = new StringBuilder("Frame Time (ms)\n");
        foreach (var frame in frames) csv.Append(frame.ToString("0.0000", CultureInfo.InvariantCulture)).Append('\n');
        return csv.ToString();
    }

    internal static string ErrorKind(Exception error)
    {
        var trace = error as TraceException;
        if (trace != null) return trace.Status == 5 ? "permissions" : "trace_failed";
        if (error is EntryPointNotFoundException) return "unsupported_windows";
        if (error is ArgumentException || error.Message == "game_not_found") return "game_not_found";
        if (error.Message.StartsWith("NO_DXGI_FRAMES") || error.Message.StartsWith("NO_FRAME_INTERVALS")) return "no_frames";
        if (error.Message.StartsWith("MULTIPLE_SWAP_CHAINS")) return "multiple_streams";
        if (error.Message.StartsWith("EVENTS_LOST")) return "events_lost";
        return "trace_failed";
    }

    private static int RunAsWorker(string[] args)
    {
        int pid, port;
        if (args.Length != 4 || !Int32.TryParse(args[1], out pid) || pid <= 0 ||
            !Int32.TryParse(args[2], out port) || port < 1024 || port > 65535 ||
            !Regex.IsMatch(args[3], @"\A[0-9a-f]{64}\z")) return 2;
        using (var client = new TcpClient())
        {
            client.Connect(IPAddress.Loopback, port);
            using (var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)))
            {
                writer.WriteLine(args[3]);
                writer.Flush();
                try
                {
                    var csv = RecordCsv(pid, 10);
                    writer.WriteLine("ok");
                    writer.Write(csv);
                    return 0;
                }
                catch (Exception error) { writer.WriteLine(ErrorKind(error)); return 1; }
            }
        }
    }

    private static void Pause()
    {
        if (!Console.IsInputRedirected) { Console.WriteLine("Press Enter to close."); Console.ReadLine(); }
    }

    private static double[] Capture(int pid)
    {
        var session = "StableFPS-DXGI-" + Guid.NewGuid().ToString("N");
        int structSize = Marshal.SizeOf(typeof(TraceProperties));
        int total = structSize + 2 * (session.Length + 1);
        var block = Marshal.AllocHGlobal(total);
        var swapName = Marshal.StringToHGlobalUni("pIDXGISwapChain");
        var syncName = Marshal.StringToHGlobalUni("SyncInterval");
        var flagsName = Marshal.StringToHGlobalUni("Flags");
        var buffer = Marshal.AllocHGlobal(8);
        var streams = new Dictionary<ulong, List<long>>();
        ulong trace = ulong.MaxValue, logger = 0;
        bool started = false, stopIssued = false;
        Task<uint> consumer = null;
        var processingFailed = false;
        long from = long.MinValue, to = long.MaxValue;
        EventCallback callback = record =>
        {
            try
            {
                var header = (EventHeader)Marshal.PtrToStructure(record, typeof(EventHeader));
                if (header.Provider != Dxgi || header.ProcessId != (uint)pid || header.Descriptor.Opcode != 1 ||
                    header.Time < from || header.Time >= to) return;
                uint width = (header.Flags & 0x20) != 0 ? 4u : 8u;
                if (!Property(record, syncName, 4, buffer) || !Property(record, flagsName, 4, buffer) ||
                    (Marshal.ReadInt32(buffer) & 1) != 0 || !Property(record, swapName, width, buffer)) return;
                ulong key = width == 4 ? (uint)Marshal.ReadInt32(buffer) : (ulong)Marshal.ReadInt64(buffer);
                if (key == 0) return;
                List<long> times;
                if (!streams.TryGetValue(key, out times)) streams[key] = times = new List<long>();
                if (times.Count < 150000) times.Add(header.Time);
                else processingFailed = true;
            }
            catch { processingFailed = true; }
        };
        try
        {
            Marshal.Copy(new byte[total], 0, block, total);
            var properties = new TraceProperties
            {
                Wnode = new Wnode { BufferSize = (uint)total, ClientContext = 2, Flags = 0x20000 },
                BufferSize = 64, MinimumBuffers = 4, MaximumBuffers = 32, Mode = RealTime,
                FlushTimer = 1, LoggerNameOffset = (uint)structSize
            };
            Marshal.StructureToPtr(properties, block, false);
            Check("START_TRACE", StartTrace(out logger, session, block));
            started = true;
            var options = new OpenOptions { Callback = Marshal.GetFunctionPointerForDelegate(callback) };
            trace = OpenTraceFromRealTimeLogger(session, ref options, IntPtr.Zero);
            if (trace == ulong.MaxValue) throw new TraceException("OPEN_TRACE", (uint)Marshal.GetLastWin32Error());

            var provider = Dxgi;
            from = DateTime.UtcNow.ToFileTimeUtc();
            to = from + 30 * TimeSpan.TicksPerSecond;
            Check("ENABLE_DXGI", EnableTraceEx2(logger, ref provider, 1, 5, 0, 0, 5000, IntPtr.Zero));
            var handle = trace;
            consumer = Task.Factory.StartNew(() => ProcessTrace(new[] { handle }, 1, IntPtr.Zero, IntPtr.Zero),
                CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            bool cancelled = Cancel.WaitOne(30000);
            Check("STOP_TRACE", ControlTrace(logger, null, block, Stop));
            stopIssued = true;
            if (!consumer.Wait(5000)) throw new InvalidOperationException("TRACE_DRAIN_TIMEOUT");
            Check("PROCESS_TRACE", consumer.Result);
            properties = (TraceProperties)Marshal.PtrToStructure(block, typeof(TraceProperties));
            if (processingFailed || properties.EventsLost != 0 || properties.RealTimeBuffersLost != 0)
                throw new InvalidOperationException("EVENTS_LOST — Capture discarded.");
            if (cancelled) throw new InvalidOperationException("CAPTURE_CANCELLED");
            return Intervals(streams);
        }
        finally
        {
            if (started && !stopIssued) ControlTrace(logger, null, block, Stop);
            if (trace != ulong.MaxValue) CloseTrace(trace);
            if (consumer != null && !consumer.IsCompleted) consumer.Wait();
            GC.KeepAlive(callback);
            Marshal.FreeHGlobal(block);
            Marshal.FreeHGlobal(swapName);
            Marshal.FreeHGlobal(syncName);
            Marshal.FreeHGlobal(flagsName);
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static double[] Intervals(Dictionary<ulong, List<long>> streams)
    {
        var ranked = streams.Values.Where(s => s.Count > 1).OrderByDescending(s => s.Count).ToArray();
        if (ranked.Length == 0) throw new InvalidOperationException("NO_DXGI_FRAMES");
        if (ranked.Length > 1 && ranked[1].Count * 4 >= ranked[0].Count)
            throw new InvalidOperationException("MULTIPLE_SWAP_CHAINS — Capture discarded.");
        var sorted = ranked[0].OrderBy(t => t).ToArray();
        return sorted.Zip(sorted.Skip(1), (a, b) => (b - a) / (double)TimeSpan.TicksPerMillisecond).Where(ms => ms > 0).ToArray();
    }

    private static int SelfTest()
    {
        if (IntPtr.Size != 8 || Marshal.SizeOf(typeof(EventHeader)) != 80 ||
            Marshal.SizeOf(typeof(OpenOptions)) != 40 || Marshal.SizeOf(typeof(TraceProperties)) != 120)
            throw new InvalidOperationException("x64 ETW structure size mismatch");
        var sample = new Dictionary<ulong, List<long>> { { 1, new List<long> { 400000, 0, 200000, 200000 } } };
        if (!Intervals(sample).SequenceEqual(new[] { 20.0, 20.0 })) return 1;
        sample[2] = new List<long> { 100000, 200000 };
        try { Intervals(sample); return 1; }
        catch (InvalidOperationException error)
        {
            if (!error.Message.StartsWith("MULTIPLE_SWAP_CHAINS")) return 1;
        }
        if (FramesToCsv(new[] { 20.0, 16.66666 }) != "Frame Time (ms)\n20.0000\n16.6667\n") return 1;
        if (ErrorKind(new TraceException("START_TRACE", 5)) != "permissions") return 1;
        Console.WriteLine("ETW layout, timing, CSV and access-denied mapping: PASS");
        return 0;
    }

    private static bool Property(IntPtr record, IntPtr name, uint size, IntPtr buffer)
    {
        var descriptor = new PropertyDescriptor { Name = (ulong)name.ToInt64(), Index = uint.MaxValue };
        return TdhGetProperty(record, 0, IntPtr.Zero, 1, ref descriptor, size, buffer) == 0;
    }

    private static void Check(string stage, uint status) { if (status != 0) throw new TraceException(stage, status); }
    private sealed class TraceException : Exception
    {
        internal readonly string Stage;
        internal readonly uint Status;
        internal TraceException(string stage, uint status) { Stage = stage; Status = status; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Wnode
    {
        public uint BufferSize, ProviderId;
        public ulong HistoricalContext;
        public long Timestamp;
        public Guid Guid;
        public uint ClientContext, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TraceProperties
    {
        public Wnode Wnode;
        public uint BufferSize, MinimumBuffers, MaximumBuffers, MaximumFileSize, Mode, FlushTimer, EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers, FreeBuffers, EventsLost, BuffersWritten, LogBuffersLost, RealTimeBuffersLost;
        public IntPtr LoggerThreadId;
        public uint LogFileNameOffset, LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Descriptor { public ushort Id; public byte Version, Channel, Level, Opcode; public ushort Task; public ulong Keyword; }

    [StructLayout(LayoutKind.Sequential)]
    private struct EventHeader
    {
        public ushort Size, HeaderType, Flags, EventProperty;
        public uint ThreadId, ProcessId;
        public long Time;
        public Guid Provider;
        public Descriptor Descriptor;
        public ulong ProcessorTime;
        public Guid Activity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyDescriptor { public ulong Name; public uint Index, Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenOptions { public uint Modes; public IntPtr Callback, Context, BufferCallback, BufferContext; }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void EventCallback(IntPtr record);
    [DllImport("advapi32.dll", EntryPoint="StartTraceW", CharSet=CharSet.Unicode)]
    private static extern uint StartTrace(out ulong handle, string name, IntPtr properties);
    [DllImport("advapi32.dll", EntryPoint="ControlTraceW", CharSet=CharSet.Unicode)]
    private static extern uint ControlTrace(ulong handle, string name, IntPtr properties, uint control);
    [DllImport("advapi32.dll")]
    private static extern uint EnableTraceEx2(ulong handle, ref Guid provider, uint enabled, byte level,
        ulong anyKeyword, ulong allKeyword, uint timeout, IntPtr parameters);
    [DllImport("sechost.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    private static extern ulong OpenTraceFromRealTimeLogger(string name, ref OpenOptions options, IntPtr header);
    [DllImport("advapi32.dll")]
    private static extern uint ProcessTrace([In] ulong[] handles, uint count, IntPtr from, IntPtr to);
    [DllImport("advapi32.dll")]
    private static extern uint CloseTrace(ulong handle);
    [DllImport("tdh.dll")]
    private static extern uint TdhGetProperty(IntPtr record, uint count, IntPtr context, uint propertyCount,
        ref PropertyDescriptor descriptor, uint bufferSize, IntPtr buffer);
}