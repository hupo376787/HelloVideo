using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HelloVideo.Infrastructure;

// Every running window registers its own endpoint, including in multi-instance
// mode. Turning the option off therefore reuses a surviving window immediately.
internal sealed class InstanceRouter : IDisposable
{
    private readonly object _gate = new();
    private readonly Queue<string[]> _pending = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly string? _leasePath;
    private readonly FileStream? _lease;
    private readonly string? _pipeName;
    private NamedPipeServerStream? _server;
    private Action<string[]>? _handler;
    private bool _disposed;
    public bool Forwarded { get; }
    internal Task Completion { get; private set; } = Task.CompletedTask;

    private InstanceRouter(bool forwarded) => Forwarded = forwarded;
    private InstanceRouter(string path, string pipeName, FileStream lease, NamedPipeServerStream server)
    {
        _leasePath = path; _pipeName = pipeName; _lease = lease; _server = server;
        Completion = Task.Run(() => ListenAsync(server));
    }

    public static async Task<InstanceRouter> StartAsync(string[] paths, bool allowMultiple, string preferencesPath)
    {
        var profile = Path.GetFullPath(preferencesPath);
        if (OperatingSystem.IsWindows()) profile = profile.ToUpperInvariant();
        var prefix = "hellovideo-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserName + profile)))[..16] + "-";
        var folder = preferencesPath + ".instances";
        Directory.CreateDirectory(folder);
        using var registration = await ProcessFileLock.AcquireAsync(Path.Combine(folder, "launch.lock")).ConfigureAwait(false);
        var forwardingDeadline = Environment.TickCount64 + 2000;
        foreach (var path in Directory.GetFiles(folder, "*.lease").OrderBy(File.GetCreationTimeUtc))
        {
            var id = Path.GetFileNameWithoutExtension(path);
            var parts = id.Split('-');
            if (parts.Length != 2 || !int.TryParse(parts[0], out var pid) || pid <= 0 ||
                !Guid.TryParseExact(parts[1], "N", out _)) continue;
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                File.Delete(path); // No owner still holds this registration.
                continue;
            }
            catch (FileNotFoundException) { continue; }
            catch (IOException) { }
            if (!allowMultiple && Environment.TickCount64 < forwardingDeadline &&
                await TryForwardAsync(prefix + id, pid, paths).ConfigureAwait(false)) return new(true);
        }
        var identity = Environment.ProcessId + "-" + Guid.NewGuid().ToString("N");
        var pipeName = prefix + identity;
        var server = CreateServer(pipeName);
        try
        {
            var leasePath = Path.Combine(folder, identity + ".lease");
            var lease = new FileStream(leasePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
            return new(leasePath, pipeName, lease, server);
        }
        catch { server.Dispose(); throw; }
    }

    public void SetHandler(Action<string[]> handler)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _handler = handler;
            while (_pending.TryDequeue(out var paths)) handler(paths);
        }
    }

    private bool Accept(string[] paths)
    {
        lock (_gate)
        {
            if (_disposed || _pending.Count >= 128) return false;
            if (_handler is { } handler) handler(paths); else _pending.Enqueue(paths);
            return true;
        }
    }

    private static NamedPipeServerStream CreateServer(string name) => new(name, PipeDirection.InOut, 1,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task ListenAsync(NamedPipeServerStream first)
    {
        NamedPipeServerStream? next = first;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var server = next ?? CreateServer(_pipeName!);
                next = null;
                lock (_gate)
                {
                    if (_disposed) return;
                    _server = server;
                }
                await server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                var header = new byte[4];
                await server.ReadExactlyAsync(header, timeout.Token).ConfigureAwait(false);
                var length = BinaryPrimitives.ReadInt32LittleEndian(header);
                if (length is <= 0 or > 1_048_576) continue;
                var bytes = new byte[length];
                await server.ReadExactlyAsync(bytes, timeout.Token).ConfigureAwait(false);
                var paths = JsonSerializer.Deserialize<string[]>(bytes);
                var valid = paths is { Length: <= 4096 } && paths.All(path => path is not null && path.Length <= 32768 && !path.Contains('\0'));
                var accepted = valid && Accept(paths!);
                await server.WriteAsync(new byte[] { accepted ? (byte)1 : (byte)0 }, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or JsonException)
            {
                if (!_stop.IsCancellationRequested) System.Diagnostics.Trace.WriteLine("HelloVideo instance input: " + ex.Message);
            }
        }
    }

    private static async Task<bool> TryForwardAsync(string pipeName, int processId, string[] paths)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(750, timeout.Token).ConfigureAwait(false);
            if (OperatingSystem.IsWindows()) AllowSetForegroundWindow((uint)processId);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(paths);
            if (bytes.Length > 1_048_576) return false;
            var header = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
            await pipe.WriteAsync(header, timeout.Token).ConfigureAwait(false);
            await pipe.WriteAsync(bytes, timeout.Token).ConfigureAwait(false);
            var reply = new byte[1];
            await pipe.ReadExactlyAsync(reply, timeout.Token).ConfigureAwait(false);
            return reply[0] == 1;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException) { return false; }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _pending.Clear();
            _handler = null;
            _stop.Cancel();
            _server?.Dispose();
            _lease?.Dispose();
            if (_leasePath is not null)
                try { File.Delete(_leasePath); } catch (IOException) { }
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
