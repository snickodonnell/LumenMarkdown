using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.IO;
using System.Text;

namespace LumenMarkdown;

internal sealed class SingleInstanceCoordinator : IDisposable
{
    private const string MutexName = @"Local\LumenMarkdown.SingleInstance.v1";
    private readonly string _pipeName;
    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _stop = new();
    private Task? _listener;

    /// <param name="scope">Separates tests from the installed app.</param>
    public SingleInstanceCoordinator(string scope = "")
    {
        // Pipe names are shared by everyone signed in to the computer, unlike the mutex, which belongs to one session.
        using var process = Process.GetCurrentProcess();
        using var user = WindowsIdentity.GetCurrent();
        _pipeName = $"LumenMarkdown.FileOpen.v2.{user.User}.{process.SessionId}{scope}";
        _mutex = new Mutex(initiallyOwned: true, MutexName + scope, out var created);
        IsPrimary = created;
    }

    public bool IsPrimary { get; }
    internal string PipeName => _pipeName;

    public void StartListening(Action<string[]> onFilesReceived)
    {
        if (!IsPrimary || _listener is not null) return;
        _listener = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                    using var reader = new BinaryReader(server, Encoding.UTF8, leaveOpen: true);
                    var count = reader.ReadInt32();
                    if (count is < 0 or > 256) continue;
                    var paths = new string[count];
                    for (var i = 0; i < count; i++) paths[i] = reader.ReadString();
                    onFilesReceived(paths);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // The name can be taken for a while, so don't retry in a tight loop.
                    try { await Task.Delay(1000, _stop.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
            }
        });
    }

    /// <summary>Hands files to the window that is already open. Returns false when it doesn't answer.</summary>
    public async Task<bool> SendToPrimaryAsync(string[] paths)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await client.ConnectAsync(1500).ConfigureAwait(false);
                using var writer = new BinaryWriter(client, Encoding.UTF8, leaveOpen: true);
                writer.Write(paths.Length);
                foreach (var path in paths) writer.Write(path);
                writer.Flush();
                await client.FlushAsync().ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException) { await Task.Delay(150).ConfigureAwait(false); }
        }
        return false;
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
        if (IsPrimary)
        {
            try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
        }
        _mutex.Dispose();
    }
}
