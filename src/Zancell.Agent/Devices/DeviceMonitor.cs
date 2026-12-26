using Zancell.Core;

namespace Zancell.Agent.Devices;

internal sealed class DeviceMonitor(Action<Device[]> publish)
{
    private readonly SemaphoreSlim _refresh = new(0, 1);
    private readonly Lock _gate = new();
    private readonly Source _audio = new(), _mouse = new();
    private long _generation;
    private bool _suspended, _scanAll;
    private HashSet<string>? _lostLinks;

    // Wake the worker once for a burst of device-change notifications. A scan that
    // straddles an unplug, resume or suspend must never replace newer readings.
    public void Refresh(bool? suspended = null) => Wake(true, suspended);

    internal void ReceiverChanged(string id, LinkState link) =>
        Wake(false, lost: link == LinkState.Disconnected ? id : null);

    private void Wake(bool both, bool? suspended = null, string? lost = null)
    {
        lock (_gate)
        {
            // A disconnect/reconnect pair can occur entirely inside the debounce window.
            // Its first failed query must not inherit a value from the previous connection.
            if (lost != null) (_lostLinks ??= new(StringComparer.Ordinal)).Add(lost);
            _scanAll |= both;
            // The shell can repaint before the first scan, and suspend/resume can
            // coalesce into one wake-up. Retire the readings under the scan lock now.
            bool cleared = suspended == true && !_suspended && _audio.SuspendBluetooth();
            if (suspended.HasValue) _suspended = suspended.Value;
            _generation++;
            if (_refresh.CurrentCount == 0) _refresh.Release();
            if (cleared) Publish();
        }
    }

    private void Publish() =>
        publish(_audio.Rows.Concat(_mouse.Rows).OrderByDescending(d => d.Connection == LinkState.Connected)
            .ThenBy(d => d.Transport != Transport.Bluetooth).ThenBy(d => d.Name, StringComparer.Ordinal).Take(128).ToArray());

    public async Task RunAsync(CancellationToken token, Action<string>? trace = null)
    {
        using var receiver = new Lightspeed((id, link) =>
        {
            ReceiverChanged(id, link);
            trace?.Invoke($"Wireless link {link}");
        });
        await RunAsync(BluetoothAudio.Scan, ct => receiver.ScanAsync(ct, trace), token);
    }

    internal async Task RunAsync(Func<List<Device>> bluetooth,
        Func<CancellationToken, Task<List<Device>>> receiver, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            long version;
            bool suspended;
            lock (_gate) { version = _generation; suspended = _suspended; }
            int wait = Timeout.Infinite;
            if (!suspended)
            {
                long now = Environment.TickCount64;
                if (now >= _audio.Due)
                {
                    List<Device>? samples;
                    try { samples = bluetooth(); }
                    catch (IOException) { samples = null; }
                    // Display known values before waiting for a sleeping receiver.
                    Accept(_audio, samples, version, now);
                }
                if (now >= _mouse.Due && version == Interlocked.Read(ref _generation))
                {
                    List<Device>? samples;
                    try { samples = await receiver(token); }
                    catch (IOException) { samples = null; }
                    Accept(_mouse, samples, version, now);
                }
                wait = (int)Math.Max(0, Math.Min(_audio.Due, _mouse.Due) - Environment.TickCount64);
            }

            if (await _refresh.WaitAsync(wait, token))
            {
                await Task.Delay(300, token);
                lock (_gate)
                {
                    _refresh.Wait(0);
                    if (_scanAll) _audio.Reset();
                    _mouse.Reset();
                    _scanAll = false;
                }
            }
        }

        void Accept(Source source, List<Device>? samples, long version, long started)
        {
            lock (_gate)
            {
                if (version != _generation || token.IsCancellationRequested) return;
                source.Accept(samples, started, source == _mouse ? _lostLinks : null);
                if (source == _mouse) _lostLinks?.Clear();
                Publish();
            }
        }
    }

    // Keep retries local to the failed transport. A sleeping mouse must not cause
    // extra Bluetooth scans or delay updates from the earbuds.
    internal sealed class Source(TimeProvider? clock = null)
    {
        public Device[] Rows { get; private set; } = [];
        public long Due { get; private set; }
        private int _failures;
        private Dictionary<string, DateTimeOffset>? _bluetoothDisconnects;
        private DateTimeOffset? _suspendedAt;
        private HashSet<string>? _resuming;
        private long? _firstResumeScan;

        public void Reset() { Due = 0; _failures = 0; }

        // Use the suspend notification, not the delayed resume scan: a valid
        // HFP sample may already be available before the desktop is unlocked.
        internal bool SuspendBluetooth()
        {
            _suspendedAt = (clock ?? TimeProvider.System).GetUtcNow();
            _firstResumeScan = null;
            _resuming = null;
            bool changed = false;
            for (int i = 0; i < Rows.Length; i++)
            {
                var d = Rows[i];
                if (d.Transport != Transport.Bluetooth || d.Connection == LinkState.Disconnected) continue;
                (_resuming ??= new(StringComparer.Ordinal)).Add(d.Id);
                if (d.Percent == null && d.Charging == null && d.ObservedAt == null && !d.Stale) continue;
                Rows[i] = WithoutReading(d);
                changed = true;
            }
            return changed;
        }

        private static Device WithoutReading(Device d) =>
            d with { Percent = null, Charging = null, ObservedAt = null, Stale = false };

        private List<Device> Unconfirmed() => Rows.Select(d => d.Connection == LinkState.Disconnected ? d :
            d with { Connection = LinkState.Unknown, Percent = null, Charging = null }).ToList();

        // An empty scan confirms disappearance. A failed scan (null) provides no new link evidence.
        public void Accept(List<Device>? samples, long now, HashSet<string>? lostLinks = null)
        {
            var unique = new Dictionary<string, Device>(StringComparer.Ordinal);
            foreach (Device sample in samples ?? Unconfirmed())
            {
                var d = FilterBluetoothSample(sample);
                if (!unique.TryGetValue(d.Id, out var other) || Rank(d) > Rank(other) ||
                    (Rank(d) == Rank(other) && d.ObservedAt.HasValue &&
                     (!other.ObservedAt.HasValue || d.ObservedAt > other.ObservedAt)))
                    unique[d.Id] = d;
            }

            bool retry = unique.Values.Any(d => d.Connection != LinkState.Disconnected && d.Percent == null);
            bool checkCharge = false;
            foreach (Device previous in Rows)
            {
                if (unique.TryGetValue(previous.Id, out var d))
                {
                    // The first report on a new path can still carry the last charging bit.
                    // Keep the measured level and check once, even without another USB event.
                    if (d.Transport != previous.Transport && d.Kind == DeviceKind.Mouse &&
                        d.Connection == LinkState.Connected && d.Charging.HasValue && d.Charging == previous.Charging)
                        checkCharge = true;
                    unique[d.Id] = d.WithPrevious(d.Transport == Transport.Receiver && lostLinks?.Contains(d.Id) == true
                        ? null : previous);
                }
                else unique.Add(previous.Id, previous with
                    { Connection = LinkState.Disconnected, Percent = null, Charging = null, ObservedAt = null, Stale = false });
            }
            Rows = unique.Values.OrderByDescending(d => d.Connection != LinkState.Disconnected).Take(128).ToArray();
            if (samples != null) RecordBluetoothDisconnects(unique.Count > Rows.Length);

            _failures = retry ? Math.Min(6, _failures + 1) : 0;
            int seconds = _failures switch
            {
                1 => 5, 2 => 15, 3 => 30, 4 => 60, 5 => 120, 6 => 300,
                _ => Rows.Any(d => d.Connection != LinkState.Disconnected) ? 60 : 300
            };
            if (retry && Rows.Any(d => d.Transport == Transport.Bluetooth &&
                d.Connection == LinkState.Connected && d.Percent == null))
                seconds = Math.Min(seconds, 30);
            Due = now + (checkCharge ? 5 : seconds) * 1000L;
            ScheduleResumeRetry(now);
        }

        // Windows can enumerate no endpoints while the radio wakes up. Count
        // elapsed time from the first scan so device notifications neither
        // exhaust the retries early nor extend them for a powered-off device.
        private void ScheduleResumeRetry(long now)
        {
            if (_resuming == null) return;
            foreach (var d in Rows)
                if (d.Connection == LinkState.Connected && d.Percent.HasValue) _resuming.Remove(d.Id);

            const int windowMs = 120_000;
            long elapsed = now - (_firstResumeScan ??= now);
            if (_resuming.Count == 0 || elapsed >= windowMs)
            {
                _resuming = null;
                return;
            }
            int delayMs = elapsed switch { < 2_000 => 2_000, < 7_000 => 5_000, _ => 10_000 };
            Due = Math.Min(Due, now + Math.Min(delayMs, windowMs - elapsed));
        }

        // Windows can report a connected HFP endpoint with a previous session's battery.
        // Filter before ranking and retry selection, even after a newer reading was accepted.
        private Device FilterBluetoothSample(Device d)
        {
            if (d.Transport != Transport.Bluetooth || !d.Percent.HasValue) return d;
            if (_suspendedAt is { } sleep && !(d.ObservedAt > sleep)) return WithoutReading(d);
            if (_bluetoothDisconnects?.TryGetValue(d.Id, out var cutoff) == true && !(d.ObservedAt > cutoff))
                return WithoutReading(d);
            return d;
        }

        private void RecordBluetoothDisconnects(bool truncated)
        {
            DateTimeOffset? disconnectedAt = null;
            foreach (var d in Rows)
            {
                if (d.Transport != Transport.Bluetooth || d.Connection != LinkState.Disconnected) continue;
                _bluetoothDisconnects ??= new(StringComparer.Ordinal);
                _bluetoothDisconnects[d.Id] = disconnectedAt ??= (clock ?? TimeProvider.System).GetUtcNow();
            }

            if (!truncated || _bluetoothDisconnects == null) return;
            var retained = Rows.Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
            foreach (string id in _bluetoothDisconnects.Keys)
                if (!retained.Contains(id)) _bluetoothDisconnects.Remove(id);
        }

        private static int Rank(Device d) => d.Connection switch
        {
            LinkState.Disconnected => 0,
            LinkState.Unknown => 1,
            _ when d.Percent == null => 2,
            _ when d.Stale => 3,
            _ => 4
        };
    }
}
