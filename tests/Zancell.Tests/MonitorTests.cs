using Zancell.Agent.Devices;
using Zancell.Core;

namespace Zancell.Tests;

public sealed class MonitorTests
{
    private static readonly Device Mouse = new("mouse", "M", DeviceKind.Mouse, Transport.Receiver,
        LinkState.Connected, 40, false, DateTimeOffset.UnixEpoch);
    private static readonly Device Buds = new("headset", "H", DeviceKind.Headphones, Transport.Bluetooth,
        LinkState.Connected, 10);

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
            source.Accept(source.Unconfirmed(), time);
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
        source.Accept(source.Unconfirmed(), time);
        Assert.Equal(LinkState.Disconnected, Assert.Single(source.Rows).Connection);
        source.Accept([Mouse with { Percent = null }], time);
        Assert.Null(Assert.Single(source.Rows).Percent);
        source.Accept([Mouse with { Percent = 0 }], time);
        Assert.Equal<byte?>(0, Assert.Single(source.Rows).Percent);
        Assert.Equal(time + 60000, source.Due);
    }

    [Fact]
    public async Task AQuickWirelessReconnectResetsOnlyThatMouseWithoutRescanningBluetooth()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var monitor = new DeviceMonitor();
        var other = Mouse with { Id = "other", Percent = 21 };
        int audioScans = 0, mouseScans = 0;
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<Device[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = monitor.RunAsync(rows =>
        {
            if (rows.Length != 3) return;
            if (!first.TrySetResult()) second.TrySetResult(rows);
        }, () => { audioScans++; return [Buds]; }, _ =>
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
    public async Task SuspendDiscardsPendingResultsAndResumeRefreshesBothTransports()
    {
        var monitor = new DeviceMonitor();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        int scans = 0;
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = new TaskCompletionSource<List<Device>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var data = new TaskCompletionSource<Device[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstReading = new TaskCompletionSource<Device[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = monitor.RunAsync(rows =>
        {
            firstReading.TrySetResult(rows);
            if (rows.Any(d => d.Id == Mouse.Id)) data.TrySetResult(rows);
        }, () => [Buds], ct =>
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
            monitor.Refresh(suspended: false);
            var snapshot = await data.Task.WaitAsync(limit.Token);
            Assert.Equal([Buds, Mouse], snapshot);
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

    // Feed noise belonging to another slot and another transaction before each reply.
    private sealed class Reports(byte percent, byte charge) : MemoryStream
    {
        private readonly Queue<byte[]> _packets = new();
        public int Requests { get; private set; }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var packet = buffer.ToArray();
            Assert.Equal(20, packet.Length);
            Assert.Equal(0x11, packet[0]);
            Assert.Equal(1, packet[1]);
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
            foreign[1] = 2;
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
