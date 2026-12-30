using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Tooliko.Core;

namespace Tooliko.Tools.Pictures;

/// <summary>Something went wrong that the user can be told in these words.</summary>
internal sealed class EngineException(string message, bool needsRuntime = false) : Exception(message)
{
    /// <summary>Windows lacks the Visual C++ files of Microsoft.</summary>
    public bool NeedsRuntime => needsRuntime;
}

/// <summary>A program without a window that works for this app. Only this PC can reach it, it needs a password that is new each time,
/// and Windows ends it together with the app, whatever happens.</summary>
internal sealed class LocalServer : IDisposable
{
    private static readonly nint Job = CreateJob();
    private readonly Process process;
    private readonly Queue<string> log = new();

    public HttpClient Client { get; }
    public int ProcessId => process.Id;
    public bool Running => !process.HasExited;

    /// <summary>The end of what the program wrote, to find out what went wrong.</summary>
    public string Log { get { lock (log) return string.Join("\n", log); } }

    private LocalServer(Process process, int port, string password)
    {
        this.process = process;
        Client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = Timeout.InfiniteTimeSpan };
        Client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", password);
        void Keep(object sender, DataReceivedEventArgs e)
        {
            if (e.Data is null) return;
            lock (log)
            {
                log.Enqueue(e.Data);
                if (log.Count > 60) log.Dequeue();
            }
        }
        process.OutputDataReceived += Keep;
        process.ErrorDataReceived += Keep;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    /// <param name="options">Gets the port and the password.</param>
    /// <param name="ready">An address that answers when the program is ready.</param>
    public static async Task<LocalServer> StartAsync(string program, Func<int, string, IEnumerable<string>> options, string ready, CancellationToken stop)
    {
        await ProgramCheck.VerifyAsync(program, stop);
        var (port, password) = (FreePort(), RandomNumberGenerator.GetHexString(32, lowercase: true));
        var start = new ProcessStartInfo(program)
        {
            WorkingDirectory = Path.GetDirectoryName(program)!, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var option in options(port, password)) start.ArgumentList.Add(option);
        LocalServer server;
        try
        {
            var process = Process.Start(start)!;
            AssignProcessToJobObject(Job, process.Handle);
            // The PC stays usable while a picture is made.
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
            server = new LocalServer(process, port, password);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            throw new EngineException(Texts.F($"The picture engine doesn't start: {e.Message}"));
        }
        try
        {
            var time = Stopwatch.StartNew();
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                if (!server.Running) throw server.Problem();
                try
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    limit.CancelAfter(TimeSpan.FromSeconds(3));
                    using var answer = await server.Client.GetAsync(ready, limit.Token);
                    if (answer.IsSuccessStatusCode) return server;
                }
                catch (Exception e) when (e is HttpRequestException or OperationCanceledException && !stop.IsCancellationRequested) { }
                if (time.Elapsed > TimeSpan.FromMinutes(5)) throw new EngineException(Texts.T("The picture engine doesn't answer."));
                await Task.Delay(120, stop);
            }
        }
        catch
        {
            server.Dispose();
            throw;
        }
    }

    /// <summary>Why the program ended by itself.</summary>
    public EngineException Problem()
    {
        var code = process.HasExited ? process.ExitCode : 0;
        ErrorLog.Write(new InvalidOperationException($"Exit code 0x{code:X8}\n{Log}"), "in " + Path.GetFileName(process.StartInfo.FileName));
        return code == unchecked((int)0xC0000135)
            ? new(Texts.T("Windows lacks the Visual C++ files that the picture engine needs. They are free from Microsoft."), needsRuntime: true)
            : new(Texts.T("The picture engine stopped. Close other programs that use the graphics card, or choose a smaller model."));
    }

    public void Dispose()
    {
        Client.Dispose();
        try { process.Kill(); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { } // Already ended.
        process.Dispose();
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>A group of processes that Windows ends when this app is gone.</summary>
    private static nint CreateJob()
    {
        var job = CreateJobObject(0, null);
        var limits = new JobLimits { Flags = 0x2000 }; // Kill on close
        SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<JobLimits>());
        return job;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinWorkingSet, MaxWorkingSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint Priority, Scheduling;
        public ulong Reads, Writes, Others, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode)]
    private static extern nint CreateJobObject(nint security, string? name);
    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(nint job, int kind, ref JobLimits limits, uint size);
    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(nint job, nint process);
}
