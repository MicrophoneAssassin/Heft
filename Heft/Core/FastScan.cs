using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;

namespace Heft.Core;

/// <summary>
/// Keeps the window unprivileged. One elevated copy of the app, approved once per session, reads file tables
/// and sends them back over a private pipe. It can do nothing else, and ends when the window closes.
/// </summary>
public sealed class FastScan : IDisposable
{
    NamedPipeServerStream? _pipe;
    BinaryReader? _in;
    BinaryWriter? _out;

    public sealed class DeclinedException : Exception;

    public async Task<FileTree> ScanAsync(char drive, Action<double> progress, CancellationToken stop)
    {
        if (_pipe is not { IsConnected: true }) await StartAsync(stop);
        using var _ = stop.Register(Reset); // the helper sees the pipe close and exits
        try
        {
            var (tree, problem) = await Task.Run<(FileTree?, string)>(() =>
            {
                _out!.Write(drive);
                _out.Flush();
                while (true)
                    switch (_in!.ReadByte())
                    {
                        case 1: progress(_in.ReadDouble()); break;
                        case 2: return (FileTree.Read(_in), "");
                        case 3: return (null, _in.ReadString());
                        default: throw new InvalidDataException("The scan helper sent something that couldn't be read.");
                    }
            });
            return tree ?? throw new ReportedException(problem);
        }
        catch when (stop.IsCancellationRequested) { throw new OperationCanceledException(); }
        catch (ReportedException) { throw; } // the helper is still fine
        catch (EndOfStreamException) { Reset(); throw new IOException("The scan helper stopped unexpectedly."); }
        catch { Reset(); throw; } // whatever is left in the pipe can't be trusted
    }

    sealed class ReportedException(string message) : IOException(message);

    async Task StartAsync(CancellationToken stop)
    {
        Reset();
        string name = "heft-" + Guid.NewGuid().ToString("N");
        var pipe = _pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 1 << 20, 1 << 16);
        try
        {
            using var p = await Task.Run(() => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--helper {name}") { UseShellExecute = true, Verb = "runas" }));
            stop.ThrowIfCancellationRequested();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            var connected = pipe.WaitForConnectionAsync(limit.Token);
            try { if (await Task.WhenAny(connected, Exited(p, limit.Token)) != connected && !pipe.IsConnected && !limit.IsCancellationRequested) throw new IOException(Refused(p)); await connected; }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new IOException("The scan helper didn't start."); }
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { Reset(); throw new DeclinedException(); }
        catch { Reset(); throw; } // an approved helper sees the pipe close and exits
        _in = new BinaryReader(new BufferedStream(pipe, 1 << 20));
        _out = new BinaryWriter(pipe);
    }

    /// <summary>Finishes when the helper does. Windows may not let us watch it, in which case the time limit decides.</summary>
    static async Task Exited(Process? p, CancellationToken stop)
    {
        try { if (p != null) { await p.WaitForExitAsync(stop); return; } }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
        await Task.Delay(Timeout.Infinite, stop);
    }

    const int WrongAccount = 5;

    static string Refused(Process? p)
    {
        int code = 0;
        try { code = p?.ExitCode ?? 0; } catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
        return code == WrongAccount
            ? "The helper was approved with a different account, so it can't reach this window. The admin scan only works when your own account is an administrator."
            : "The scan helper didn't start.";
    }

    void Reset() { try { _pipe?.Dispose(); } catch (IOException) { } _pipe = null; }
    public void Dispose() => Reset();

    /// <summary>The elevated side.</summary>
    /// <returns>The exit code: 0, or 5 when the pipe belongs to someone else.</returns>
    public static int RunHelper(string pipeName)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
            pipe.Connect(10_000);
            Serve(pipe, NtfsScanner.ScanDrive);
        }
        catch (UnauthorizedAccessException) { return WrongAccount; }
        catch (Exception e) when (e is IOException or TimeoutException or ObjectDisposedException) { }
        return 0;
    }

    /// <summary>Answers requests until the other end closes, which ends in an IOException.</summary>
    public static void Serve(Stream pipe, Func<char, Action<double>?, CancellationToken, FileTree> scan)
    {
        var input = new BinaryReader(pipe);
        var output = new BinaryWriter(new BufferedStream(pipe, 1 << 20));
        while (true)
        {
            char drive = input.ReadChar();
            FileTree? tree = null;
            string problem = "Not a drive.";
            using var closed = new CancellationTokenSource();
            if (char.IsAsciiLetter(drive))
                try
                {
                    double last = 0;
                    var gate = new object();
                    tree = scan(drive, p =>
                    {
                        lock (gate)
                        {
                            if (p < last + 0.02 || closed.IsCancellationRequested) return;
                            last = p;
                            try { output.Write((byte)1); output.Write(p); output.Flush(); }
                            catch (Exception e) when (e is IOException or ObjectDisposedException) { closed.Cancel(); }
                        }
                    }, closed.Token);
                }
                catch (Exception) when (closed.IsCancellationRequested) { return; }
                catch (Exception e) { problem = (e as AggregateException)?.Flatten().InnerException?.Message ?? e.Message; }
            if (closed.IsCancellationRequested) return;
            if (tree != null) { output.Write((byte)2); tree.Write(output); }
            else { output.Write((byte)3); output.Write(problem); }
            output.Flush();
        }
    }
}
