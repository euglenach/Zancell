using Zancell.Core;

namespace Zancell.Agent.Devices;

// The receiver reports link changes and HID++ 1.0 errors on a second (7-byte)
// vendor collection, even for requests sent to the 20-byte HID++ 2.0 collection.
internal sealed class ReceiverEvents(Action<LinkState>? changed) : IDisposable
{
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _stop = new();
    private CancellationTokenSource? _pending;
    private byte _feature, _request;
    private volatile LinkState _link;
    private int _linkVersion;
    private Task? _reader;
    internal bool Stopped => _reader?.IsCompleted == true;
    internal LinkState Link => _link;
    internal int LinkVersion => Volatile.Read(ref _linkVersion);
    internal byte? Error { get; private set; }

    public void Start(FileStream input) => _reader = ListenAsync(input, _stop.Token);

    private async Task ListenAsync(FileStream input, CancellationToken token)
    {
        using (input)
        {
            byte[] packet = new byte[7];
            try
            {
                while (!token.IsCancellationRequested)
                {
                    int length = await input.ReadAsync(packet, token);
                    if (length == 0 || token.IsCancellationRequested) break;
                    Receive(packet.AsSpan(0, length));
                }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
        }
        // A missing collection is retried by the next device change or regular scan.
        // Do not schedule endless immediate retries when opening succeeds but reading fails.
    }

    internal void ConfirmReading(int version)
    {
        // A successful poll can recover from a missed reconnect. Never overwrite
        // a newer link notification with an older battery response.
        lock (_gate)
            if (version == _linkVersion && _link == LinkState.Disconnected)
                _link = LinkState.Connected;
    }

    internal void Arm(byte feature, byte request, CancellationTokenSource pending)
    {
        lock (_gate)
        {
            Error = null;
            _feature = feature;
            _request = request;
            _pending = pending;
        }
    }

    internal void Disarm()
    {
        lock (_gate) _pending = null;
    }

    internal void Receive(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != 7 || bytes[0] != 0x10 || bytes[1] != Lightspeed.Slot) return;
        CancellationTokenSource? interrupted;
        lock (_gate)
        {
            if (bytes[2] == 0x41 && bytes[3] == 0x11 && (bytes[4] & 0x0f) == 2)
            {
                var next = (bytes[4] & 0x40) != 0 ? LinkState.Disconnected : LinkState.Connected;
                if (_link == next) return;
                _link = next;
                _linkVersion++;
            }
            else if (bytes[2] == 0x8f && _pending != null &&
                     bytes[3] == _feature && bytes[4] == _request)
            {
                Error = bytes[5];
                // The token is shared by the three battery requests. Only cancel
                // while this feature and function are still armed.
                _pending.Cancel();
                return;
            }
            else return;
            interrupted = _pending;
        }

        // Invalidate results before unblocking a read belonging to the old connection.
        changed?.Invoke(_link);
        try { interrupted?.Cancel(); }
        catch (ObjectDisposedException) { } // The query finished at the same time.
    }

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        _stop.Dispose();
    }
}
