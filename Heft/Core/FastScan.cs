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
            return await Task.Run(() =>
            {
                _out!.Write(drive);
                _out.Flush();
                while (true)
                    switch (_in!.ReadByte())
                    {
                        case 1: progress(_in.ReadDouble()); break;
                        case 2: return FileTree.Read(_in);
                        default: throw new IOException(_in.ReadString());
                    }
            });
        }
        catch when (stop.IsCancellationRequested) { throw new OperationCanceledException(); }
        catch (EndOfStreamException) { Reset(); throw new IOException("The scan helper stopped unexpectedly."); }
    }

    async Task StartAsync(CancellationToken stop)
    {
        Reset();
        string name = "heft-" + Guid.NewGuid().ToString("N");
        _pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 1 << 20, 1 << 16);
        try
        {
            using var p = await Task.Run(() => Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--helper {name}") { UseShellExecute = true, Verb = "runas" }));
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { Reset(); throw new DeclinedException(); }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try { await _pipe.WaitForConnectionAsync(limit.Token); }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { Reset(); throw new IOException("The scan helper didn't start."); }
        _in = new BinaryReader(new BufferedStream(_pipe, 1 << 20));
        _out = new BinaryWriter(_pipe);
    }

    void Reset() { try { _pipe?.Dispose(); } catch (IOException) { } _pipe = null; }
    public void Dispose() => Reset();

    /// <summary>The elevated side.</summary>
    public static void RunHelper(string pipeName)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
            pipe.Connect(10_000);
            var input = new BinaryReader(pipe);
            var output = new BinaryWriter(new BufferedStream(pipe, 1 << 20));
            while (true)
            {
                char drive = input.ReadChar();
                try
                {
                    if (!char.IsAsciiLetter(drive)) throw new IOException("Not a drive.");
                    double last = 0;
                    var gate = new object();
                    var tree = NtfsScanner.ScanDrive(drive, p =>
                    {
                        lock (gate)
                        {
                            if (p < last + 0.02) return;
                            last = p;
                            output.Write((byte)1); output.Write(p); output.Flush();
                        }
                    }, default);
                    output.Write((byte)2);
                    tree.Write(output);
                }
                catch (Exception e) when (e is Win32Exception or InvalidDataException or OverflowException)
                {
                    output.Write((byte)3); output.Write(e.Message);
                }
                output.Flush();
            }
        }
        catch (Exception e) when (e is IOException or TimeoutException or AggregateException or ObjectDisposedException) { }
    }
}
