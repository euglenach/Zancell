using Zancell.Agent.Devices;
using Zancell.Core;

namespace Zancell.Tests;

public sealed class MonitorTests
{
    private static readonly Device Mouse = new("mouse", "M", DeviceKind.Mouse, Transport.Receiver,
        LinkState.Connected, 40, false, DateTimeOffset.UnixEpoch);
    private static readonly Device Buds = new("headset", "H", DeviceKind.Headphones, Transport.Bluetooth,
        LinkState.Connected, 10);
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch.AddDays(1);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void MultiplePathsMergeOnlyByStableIdAndPreferTheMostRecentValidReading()
    {
        var source = new DeviceMonitor.Source();
        var newer = Mouse with { Percent = 39, ObservedAt = DateTimeOffset.UnixEpoch.AddMinutes(1) };
        var stale = Mouse with { Stale = true, ObservedAt = DateTimeOffset.UnixEpoch.AddMinutes(2) };
        source.Accept([newer, Mouse, stale, Mouse with { Id = "second" }], 1000);
        Assert.Equal(2, source.Rows.Length);
        Assert.Equal(newer, Assert.Single(source.Rows, d => d.Id == Mouse.Id));
        Assert.Equal(61000, source.Due);
    }

    [Fact]
    public void RetryBackoffPreservesFreshnessAndStopsCarryingValuesAcrossConnections()
    {
        var source = new DeviceMonitor.Source();
        source.Accept([Mouse], 0);
        long time = source.Due;
        foreach (int delay in new[] { 5, 15, 30, 60, 120, 300, 300 })
        {
            source.Accept(null, time);
            var previous = Assert.Single(source.Rows);
            Assert.True(previous.Stale);
            Assert.Equal<byte?>(40, previous.Percent);
            Assert.Null(previous.Charging);
            Assert.Equal(Mouse.ObservedAt, previous.ObservedAt);
            Assert.Equal(time + delay * 1000, source.Due);
            time = source.Due;
        }
        source.Accept([], time);
        Assert.Equal(LinkState.Disconnected, Assert.Single(source.Rows).Connection);
        source.Accept(null, time);
        Assert.Equal(LinkState.Disconnected, Assert.Single(source.Rows).Connection);
        source.Accept([Mouse with { Percent = null }], time);
        Assert.Null(Assert.Single(source.Rows).Percent);
        source.Accept([Mouse with { Percent = 0 }], time);
        Assert.Equal<byte?>(0, Assert.Single(source.Rows).Percent);
        Assert.Equal(time + 60000, source.Due);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(50)]
    [InlineData(0)]
    public void BluetoothReconnectWaitsForANewSampleEvenWhenTheLevelIsUnchanged(int level)
    {
        var clock = new Clock();
        var source = new DeviceMonitor.Source(clock);
        var before = Buds with { Percent = 50, ObservedAt = clock.Now.AddSeconds(-2) };
        var other = before with { Id = "second", Percent = 80 };
        source.Accept([before, other], 0);
        source.Accept([before with { Connection = LinkState.Disconnected }, other], 2000);
        Assert.Null(source.Rows.Single(d => d.Id == before.Id).ObservedAt);

        source.Reset();
        clock.Now = clock.Now.AddSeconds(40);
        source.Accept([before with { Charging = true }, other], 42000);
        var pending = source.Rows.Single(d => d.Id == before.Id);
        Assert.Equal(before with { Percent = null, ObservedAt = null }, pending);
        Assert.Equal(other, source.Rows.Single(d => d.Id == other.Id));
        Assert.Equal(47000, source.Due);

        var fresh = before with { Percent = (byte)level, ObservedAt = clock.Now.AddSeconds(1) };
        clock.Now = clock.Now.AddSeconds(5);
        source.Accept([before, fresh, other], source.Due);
        Assert.Equal(fresh, source.Rows.Single(d => d.Id == before.Id));
        Assert.Equal(107000, source.Due);
    }

    [Fact]
    public void MissingBluetoothDeviceDoesNotRecoverOldReadingsAcrossRetries()
    {
        var clock = new Clock();
        var source = new DeviceMonitor.Source(clock);
        var before = Buds with { ObservedAt = clock.Now.AddMinutes(-2) };
        source.Accept([before], 0);
        source.Accept([], 1000);
        source.Accept([], 2000);
        source.Accept([before with { Percent = null, ObservedAt = null }], 3000);
        Assert.Equal(8000, source.Due);
        source.Accept(null, source.Due);
        Assert.Equal(23000, source.Due);
        source.Accept([before with { Connection = LinkState.Unknown, Stale = true }], source.Due);
        Assert.Null(Assert.Single(source.Rows).Percent);
        Assert.Equal(53000, source.Due);

        source.Reset();
        source.Accept([before with { ObservedAt = null, Stale = true }], 54000);
        Assert.Null(Assert.Single(source.Rows).Percent);
        Assert.Equal(59000, source.Due);
        source.Accept([before with { ObservedAt = before.ObservedAt?.AddSeconds(-1) }], source.Due);
        Assert.Null(Assert.Single(source.Rows).Percent);
        Assert.Equal(74000, source.Due);
    }

    [Fact]
    public void AnotherDisconnectWhileWaitingInvalidatesSamplesFromTheShortConnection()
    {
        var clock = new Clock();
        var source = new DeviceMonitor.Source(clock);
        var offline = Buds with { Connection = LinkState.Disconnected, Percent = null };
        source.Accept([offline], 0);
        source.Accept([Buds with { ObservedAt = clock.Now }], 1000);
        Assert.Null(Assert.Single(source.Rows).Percent);

        var delayed = Buds with { ObservedAt = clock.Now.AddSeconds(2) };
        clock.Now = clock.Now.AddSeconds(3);
        source.Accept([offline], 3000);
        source.Accept([delayed], 4000);
        Assert.Null(Assert.Single(source.Rows).Percent);
        Assert.Equal(9000, source.Due);

        var fresh = Buds with { ObservedAt = clock.Now.AddSeconds(1) };
        source.Accept([fresh], source.Due);
        Assert.Equal(fresh, Assert.Single(source.Rows));
        source.Accept([delayed], source.Due);
        Assert.Equal(fresh with { Stale = true }, Assert.Single(source.Rows));
    }

    [Fact]
    public void RepeatedConfirmedDisconnectsExcludeLaterCachedReadingsEvenIfTheBriefConnectionWasMissed()
    {
        var clock = new Clock();
        var source = new DeviceMonitor.Source(clock);
        var offline = Buds with { Connection = LinkState.Disconnected, Percent = null };
        source.Accept([offline], 0);
        var cached = Buds with { ObservedAt = clock.Now.AddSeconds(1) };
        clock.Now = clock.Now.AddSeconds(2);
        source.Accept([offline], 2000);
        source.Accept([cached], 3000);
        Assert.Null(Assert.Single(source.Rows).Percent);
        Assert.Equal(8000, source.Due);
    }

    [Fact]
    public void AnEnumerationErrorCannotMoveTheLastConfirmedBluetoothDisconnect()
    {
        var clock = new Clock();
        var source = new DeviceMonitor.Source(clock);
        source.Accept([Buds with { Connection = LinkState.Disconnected, Percent = null }], 0);
        var fresh = Buds with { ObservedAt = clock.Now.AddSeconds(1) };
        clock.Now = clock.Now.AddSeconds(2);
        source.Accept(null, 2000);
        source.Accept([fresh], 3000);
        Assert.Equal(fresh, Assert.Single(source.Rows));
    }

    [Fact]
    public void AContinuouslyConnectedBluetoothDeviceCanReuseItsSampleAfterAnError()
    {
        var source = new DeviceMonitor.Source();
        var reading = Buds with { ObservedAt = DateTimeOffset.UnixEpoch };
        source.Accept([reading], 0);
        source.Accept(null, 1000);
        Assert.True(Assert.Single(source.Rows).Stale);
        source.Reset();
        source.Accept([reading], 2000);
        Assert.Equal(reading, Assert.Single(source.Rows));
        Assert.Equal(62000, source.Due);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(0)]
    public void SleepRejectsOldAndUndatedSamplesUntilThereIsANewMeasurement(int level)
    {
        var clock = new Clock();
        var source = new DeviceMonitor.Source(clock);
        var cached = Buds with { Percent = 90, ObservedAt = clock.Now.AddMinutes(-3), Charging = true };
        source.Accept([cached], 0);
        Assert.True(source.SuspendBluetooth());
        var waiting = cached with { Percent = null, Charging = null, ObservedAt = null };
        Assert.Equal(waiting, Assert.Single(source.Rows));

        var sleep = clock.Now;
        clock.Now = sleep.AddMinutes(1);
        source.Reset();
        source.Accept(null, 60000);
        Assert.Equal(waiting with { Connection = LinkState.Unknown }, Assert.Single(source.Rows));
        source.Accept([cached, cached with { ObservedAt = null }, cached with { ObservedAt = sleep }], source.Due);
        Assert.Equal(waiting, Assert.Single(source.Rows));

        // A report may precede the resume messages or another device change.
        var fresh = Buds with { Percent = (byte)level, ObservedAt = sleep.AddSeconds(40) };
        source.Reset();
        source.Accept([cached, fresh, cached], 65000);
        Assert.Equal(fresh, Assert.Single(source.Rows));
        Assert.Equal(125000, source.Due);
        source.Accept([cached], source.Due);
        Assert.Equal(fresh with { Stale = true }, Assert.Single(source.Rows));
        Assert.True(source.SuspendBluetooth());
        source.Accept([fresh], source.Due);
        Assert.Equal(waiting, Assert.Single(source.Rows));
    }

    [Fact]
    public void ResumeChecksMissingDevicesBrieflyAndLimitsTheWaitForConnectedBluetooth()
    {
        var clock = new Clock();
        var source = new DeviceMonitor.Source(clock);
        var old = Buds with { ObservedAt = clock.Now.AddMinutes(-1) };
        var other = old with { Id = "other" };
        source.Accept([old, other], 0);
        source.SuspendBluetooth();
        source.Reset();
        clock.Now = clock.Now.AddMinutes(1);
        var first = old with { ObservedAt = clock.Now };
        source.Accept([first], 60000);
        Assert.Equal(62000, source.Due);
        Assert.Equal(LinkState.Disconnected, source.Rows.Single(d => d.Id == other.Id).Connection);
        foreach (int seconds in new[] { 5, 10, 10, 10 })
        {
            long now = source.Due;
            source.Accept([first, other], now);
            Assert.Equal(now + seconds * 1000, source.Due);
            Assert.Equal(first, source.Rows.Single(d => d.Id == old.Id));
            Assert.Null(source.Rows.Single(d => d.Id == other.Id).Percent);
        }
        // A connected headset may retain the same pre-sleep HFP property
        // for minutes. Slow down after recovery, but don't wait five minutes.
        source.Accept([first, other], 180000);
        Assert.Equal(210000, source.Due);
        source.Accept([first, other], source.Due);
        Assert.Equal(240000, source.Due);
        var next = source.Due;
        var second = other with { ObservedAt = clock.Now.AddSeconds(1) };
        source.Accept([first, second], next);
        Assert.Equal(next + 60000, source.Due);
        Assert.Equal([first, second], source.Rows);
    }

    [Fact]
    public void LateBluetoothReconnectIsDetectedWithoutAnotherDeviceChange()
    {
        var clock = new Clock();
        var source = new DeviceMonitor.Source(clock);
        var cached = Buds with { ObservedAt = clock.Now.AddMinutes(-3) };
        var sleep = clock.Now;
        source.Accept([cached], 0);
        source.SuspendBluetooth();
        const long resume = 3_600_000;

        void Scan(long time, List<Device> samples)
        {
            clock.Now = sleep.AddMilliseconds(time);
            source.Accept(samples, time);
        }

        // Adapter startup can cause several notifications before the
        // headset reconnects. Do not exhaust the retry window on that burst.
        foreach (int offset in new[] { 0, 400, 800, 1200, 3600 })
        {
            source.Reset();
            Scan(resume + offset, []);
        }
        const long reconnected = resume + 80_000;
        while (source.Due < reconnected)
        {
            long next = source.Due;
            Scan(next, []);
            Assert.InRange(source.Due - next, 1, 10_000);
        }
        Assert.InRange(source.Due - reconnected, 0, 10_000);
        // A reading after suspend but before the last confirmed disconnect
        // still belongs to an earlier connection.
        var delayed = cached with { ObservedAt = clock.Now.AddSeconds(-1) };
        Scan(source.Due, [cached, delayed]);
        Assert.Null(Assert.Single(source.Rows).Percent);
        var fresh = cached with { ObservedAt = clock.Now.AddSeconds(1) };
        var check = source.Due;
        Scan(check, [fresh]);
        Assert.Equal(fresh, Assert.Single(source.Rows));
        Assert.Equal(check + 60_000, source.Due);
    }

    [Fact]
    public void ResumeDoesNotPollDisconnectedDevicesIndefinitely()
    {
        var source = new DeviceMonitor.Source();
        source.Accept([Buds], 0);
        source.SuspendBluetooth();
        source.Reset();
        foreach (int seconds in new[] { 2, 5, 10 })
        {
            long now = source.Due;
            source.Accept([], now);
            Assert.Equal(now + seconds * 1000, source.Due);
        }
        source.Reset();
        source.Accept([], 119000);
        Assert.Equal(120000, source.Due);
        source.Accept([], source.Due);
        Assert.Equal(420000, source.Due);
        source.Accept([], source.Due);
        Assert.Equal(720000, source.Due);
        Assert.False(source.SuspendBluetooth());
        source.Accept([], source.Due);
        Assert.Equal(1020000, source.Due);
    }

    [Fact]
    public async Task AQuickWirelessReconnectResetsOnlyThatMouseWithoutRescanningBluetooth()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var other = Mouse with { Id = "other", Percent = 21 };
        int audioScans = 0, mouseScans = 0;
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<Device[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var monitor = new DeviceMonitor(rows =>
        {
            if (rows.Length != 3) return;
            if (!first.TrySetResult()) second.TrySetResult(rows);
        });
        var run = monitor.RunAsync(() => { audioScans++; return [Buds]; }, _ =>
        {
            if (++mouseScans == 1) return Task.FromResult<List<Device>>([Mouse, other]);
            return Task.FromResult<List<Device>>([
                Mouse with { Connection = LinkState.Unknown, Percent = null, Charging = null, ObservedAt = null },
                other with { Connection = LinkState.Unknown, Percent = null, Charging = null, ObservedAt = null }
            ]);
        }, limit.Token);
        try
        {
            await first.Task.WaitAsync(limit.Token);
            monitor.ReceiverChanged(Mouse.Id, LinkState.Disconnected);
            monitor.ReceiverChanged(Mouse.Id, LinkState.Connected);
            var rows = await second.Task.WaitAsync(limit.Token);
            Assert.Null(Assert.Single(rows, d => d.Id == Mouse.Id).Percent);
            var unchanged = Assert.Single(rows, d => d.Id == other.Id);
            Assert.True(unchanged.Stale);
            Assert.Equal(other.Percent, unchanged.Percent);
            Assert.Equal(1, audioScans);
            Assert.Equal(2, mouseScans);
        }
        finally
        {
            await limit.CancelAsync();
            try { await run; } catch (OperationCanceledException) { }
        }
    }

    [Fact]
    public async Task SuspensionInvalidatesBluetoothEvenIfReconnectedBeforeTheFirstScan()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var cached = Buds with { Percent = 90, ObservedAt = DateTimeOffset.UtcNow.AddMinutes(-3) };
        var waiting = cached with { Percent = null, ObservedAt = null };
        int scans = 0;
        var afterResume = new TaskCompletionSource<Device[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        Device[] snapshot = [];
        var monitor = new DeviceMonitor(rows =>
        {
            Volatile.Write(ref snapshot, rows);
            if (scans > 1) afterResume.TrySetResult(rows);
        });
        var run = monitor.RunAsync(() => { scans++; return [cached]; },
            _ => Task.FromResult<List<Device>>([Mouse]), limit.Token);
        try
        {
            Assert.Equal([cached, Mouse], Volatile.Read(ref snapshot));
            monitor.Refresh(suspended: true);
            var beforeScan = Volatile.Read(ref snapshot);
            // Both power messages can arrive before the monitor wakes from its debounce.
            monitor.Refresh(suspended: false);
            var resumed = await afterResume.Task.WaitAsync(limit.Token);
            Assert.Equal([waiting, Mouse], resumed);
            Assert.Equal([waiting, Mouse], beforeScan);
        }
        finally
        {
            await limit.CancelAsync();
            try { await run; } catch (OperationCanceledException) { }
        }
    }

    [Fact]
    public async Task SuspendDiscardsPendingResultsAndResumeRefreshesBothTransports()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        Device? fresh = null;
        int scans = 0;
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = new TaskCompletionSource<List<Device>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var data = new TaskCompletionSource<Device[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstReading = new TaskCompletionSource<Device[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var monitor = new DeviceMonitor(rows =>
        {
            firstReading.TrySetResult(rows);
            if (rows.Any(d => d.Id == Mouse.Id)) data.TrySetResult(rows);
        });
        var run = monitor.RunAsync(() => [fresh ?? Buds], ct =>
        {
            if (Interlocked.Increment(ref scans) > 1) return Task.FromResult<List<Device>>([Mouse]);
            first.SetResult();
            return delayed.Task.WaitAsync(ct);
        }, limit.Token);
        try
        {
            await first.Task.WaitAsync(limit.Token);
            Assert.Equal([Buds], await firstReading.Task.WaitAsync(limit.Token));
            Assert.False(delayed.Task.IsCompleted);
            monitor.Refresh(suspended: true);
            delayed.SetResult([Mouse with { Percent = 91 }]);
            monitor.Refresh();
            await Task.Delay(500, limit.Token);
            Assert.False(data.Task.IsCompleted);
            Assert.Equal(1, scans);
            fresh = Buds with { ObservedAt = DateTimeOffset.UtcNow };
            monitor.Refresh(suspended: false);
            var snapshot = await data.Task.WaitAsync(limit.Token);
            Assert.Equal([fresh, Mouse], snapshot);
            Assert.Equal(2, scans);
        }
        finally
        {
            await limit.CancelAsync();
            try { await run; } catch (OperationCanceledException) { }
        }
    }

    [Theory]
    [InlineData(0, 0, 0, false)]
    [InlineData(40, 1, 40, true)]
    [InlineData(95, 2, 95, true)]
    [InlineData(100, 3, 100, false)]
    [InlineData(60, 99, 60, null)]
    [InlineData(101, 0, null, null)]
    public async Task ReceiverAcceptsOnlyLongMatchingReplies(int percent, int charge, int? expected, bool? charging)
    {
        using var receiver = new Reports((byte)percent, (byte)charge);
        var absent = Mouse with { Connection = LinkState.Unknown, Percent = null, Charging = null, ObservedAt = null };
        Device result = await Lightspeed.ReadBatteryAsync(receiver, absent, CancellationToken.None);
        Assert.Equal(expected, result.Percent);
        Assert.Equal(charging, result.Charging);
        Assert.Equal(expected.HasValue ? LinkState.Connected : LinkState.Unknown, result.Connection);
        Assert.Equal(3, receiver.Requests);
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(33, 1, true)]
    [InlineData(42, 2, true)]
    [InlineData(100, 3, false)]
    [InlineData(75, 99, null)]
    public async Task WiredMouseUsesTheCordedAddressAndOnlyReportedChargingState(int level, int state, bool? charging)
    {
        using var reports = new Reports((byte)level, (byte)state, 0xff);
        var cable = Mouse with { Transport = Transport.Wired, Percent = null, Charging = null, ObservedAt = null };
        var result = await Lightspeed.ReadBatteryAsync(reports, cable, CancellationToken.None);
        Assert.Equal(3, reports.Requests);
        Assert.Equal(Transport.Wired, result.Transport);
        Assert.Equal(Mouse.Id, result.Id);
        Assert.Equal((byte)level, result.Percent);
        Assert.Equal(charging, result.Charging);
        Assert.NotNull(result.ObservedAt);
    }

    [Fact]
    public void CableChangesKeepOneConfiguredMouseAndNeverCarryReadingsBetweenTransports()
    {
        var source = new DeviceMonitor.Source();
        var options = new DeviceOptions(Mouse.Id) { Name = "マウス", Color = Accent.Mint, Threshold = 12 };
        var settings = new AppSettings { Devices = [options] };
        var cable = Mouse with { Transport = Transport.Wired, Percent = null, Charging = null, ObservedAt = null };
        source.Accept([Mouse], 0);
        source.Accept([cable], 1000);
        Assert.Equal(cable, Assert.Single(source.Rows));
        Assert.Equal(6000, source.Due);

        var charging = cable with { Percent = 42, Charging = true, ObservedAt = DateTimeOffset.UnixEpoch };
        source.Accept([charging], 1100, [Mouse.Id]);
        var row = Assert.Single(Indicator.Arrange(source.Rows, settings, true));
        Assert.Equal(options, row.Options);
        Assert.Equal(charging, row.Device);
        Assert.False(Indicator.SameReadings([Mouse], [Mouse with { Transport = Transport.Wired }]));
        source.Accept([Mouse with { Connection = LinkState.Unknown, Percent = null, Charging = null, ObservedAt = null }], 2000);
        var waiting = Assert.Single(source.Rows);
        Assert.Null(waiting.Percent);
        Assert.Null(waiting.Charging);
        Assert.Null(waiting.ObservedAt);
        source.Accept([Mouse], 3000);
        Assert.Equal(Mouse, Assert.Single(source.Rows));
        Assert.Equal(options, Assert.Single(Indicator.Arrange(source.Rows, settings, true)).Options);
    }

    [Theory]
    [InlineData(Transport.Wired, false)]
    [InlineData(Transport.Receiver, true)]
    public void FirstChargeReportOnANewPathIsRecheckedOnceIfUnchanged(Transport target, bool oldCharge)
    {
        var source = new DeviceMonitor.Source();
        var before = Mouse with
        {
            Transport = target == Transport.Wired ? Transport.Receiver : Transport.Wired,
            Charging = oldCharge, Percent = 33
        };
        var switched = before with { Transport = target, Percent = 34 };
        source.Accept([before], 0);
        source.Accept([switched], 1000);
        Assert.Equal(switched, Assert.Single(source.Rows));
        Assert.Equal(6000, source.Due);
        source.Accept([switched], source.Due);
        Assert.Equal(66000, source.Due);
        Assert.Equal(switched, Assert.Single(source.Rows));

        source.Accept([before with { Charging = !oldCharge }], 7000);
        Assert.Equal(67000, source.Due);
    }

    // Feed noise belonging to another slot and another transaction before each reply.
    private sealed class Reports(byte percent, byte charge, byte target = 1) : MemoryStream
    {
        private readonly Queue<byte[]> _packets = new();
        public int Requests { get; private set; }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var packet = buffer.ToArray();
            Assert.Equal(20, packet.Length);
            Assert.Equal(0x11, packet[0]);
            Assert.Equal(target, packet[1]);
            switch (++Requests)
            {
                case 1:
                    Assert.Equal(0, packet[2]);
                    Assert.Equal(0x10, packet[4]);
                    Assert.Equal(0x04, packet[5]);
                    packet[4] = 8;
                    break;
                case 2:
                    Assert.Equal(8, packet[2]);
                    Assert.Equal(0, packet[3] >> 4);
                    packet[5] = 2;
                    break;
                case 3:
                    Assert.Equal(8, packet[2]);
                    Assert.Equal(1, packet[3] >> 4);
                    packet[4] = percent;
                    packet[6] = charge;
                    break;
                default: throw new InvalidOperationException();
            }
            var foreign = packet.ToArray();
            foreign[4] = 77;
            foreign[1] = target == 1 ? (byte)0xff : (byte)1;
            _packets.Enqueue(foreign);
            var other = packet.ToArray();
            other[3] ^= 1;
            other[4] = 66;
            _packets.Enqueue(other);
            _packets.Enqueue(packet);
            return ValueTask.CompletedTask;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var packet = _packets.Dequeue();
            packet.CopyTo(buffer);
            return ValueTask.FromResult(packet.Length);
        }
    }
}
