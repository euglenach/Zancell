using Zancell.Agent.Devices;
using Zancell.Core;

namespace Zancell.Tests;

public sealed class ReceiverTests
{
    private static readonly Device Empty = new("m", "test", DeviceKind.Mouse, Transport.Receiver, LinkState.Unknown);

    [Fact]
    public async Task PairingReadMatchesTheWiredSerialOnlyForTheCorrectReceiverAndSlot()
    {
        using var request = new MemoryStream();
        using var replies = new MemoryStream();
        byte[] valid = [0x11, 0xff, 0x83, 0xb5, 0x30, 0x01, 0xab, 0xcd, 0xef, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        for (int index = 0; index < 5; index++)
        {
            byte[] noise = valid.ToArray();
            noise[index] ^= 1;
            noise[5] = 0x55;
            replies.Write(noise);
        }
        replies.Write(valid);
        replies.Position = 0;
        uint? paired = await Lightspeed.ReadPairedUnitAsync(request, replies, CancellationToken.None);
        Assert.Equal(new byte[] { 0x10, 0xff, 0x83, 0xb5, 0x30, 0, 0 }, request.ToArray());
        Assert.True(Lightspeed.TryWiredUnit(@"USB\VID_046D&PID_C09A\01aBcDeF", out var unit));
        Assert.Equal(0x01abcdefu, unit);
        Assert.Equal(unit, paired);
        Assert.True(Lightspeed.TryWiredUnit(@"USB\VID_046D&PID_C09A\01ABCDF0", out var other));
        Assert.NotEqual(other, paired);
    }

    [Theory]
    [InlineData(@"USB\VID_046D&PID_C09A\00000000")]
    [InlineData(@"USB\VID_046D&PID_C09A\FFFFFFFF")]
    [InlineData(@"USB\VID_046D&PID_C09A\ZZZZZZZZ")]
    [InlineData(@"USB\VID_046D&PID_C09A\1234567")]
    [InlineData(@"USB\VID_046D&PID_C09A\123456789")]
    [InlineData(@"USB\VID_046D&PID_C09A&MI_02\12345678")]
    [InlineData(@"USB\VID_046D&PID_C543\12345678")]
    [InlineData(@"USB\VID_1234&PID_C09A\12345678")]
    public void OtherProductsAndInvalidSerialsDoNotMatchTheCable(string instance) =>
        Assert.False(Lightspeed.TryWiredUnit(instance, out _));

    [Theory]
    [InlineData(0, 20)]
    [InlineData(255, 20)]
    [InlineData(1, 9)]
    public async Task PairingRejectsUnknownOrIncompleteSerials(int value, int length)
    {
        using var request = new MemoryStream();
        byte[] data = new byte[length];
        new byte[] { 0x11, 0xff, 0x83, 0xb5, 0x30 }.CopyTo(data, 0);
        data.AsSpan(5, 4).Fill((byte)value);
        using var replies = new MemoryStream(data);
        Assert.Null(await Lightspeed.ReadPairedUnitAsync(request, replies, CancellationToken.None));
    }

    [Fact]
    public async Task PairingTimeoutIsBoundedAndCallerCancellationPropagates()
    {
        using var request = new MemoryStream();
        using var replies = new SilentReceiver();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.Null(await Lightspeed.ReadPairedUnitAsync(request, replies, limit.Token));
        await limit.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Lightspeed.ReadPairedUnitAsync(request, replies, limit.Token));
    }

    [Fact]
    public void LinkEventsAreDeduplicatedAndRestrictedToTheVerifiedMouse()
    {
        int count = 0;
        using var events = new ReceiverEvents(_ => count++);
        events.Receive([0x10, 1, 0x41]);
        events.Receive([0x10, 2, 0x41, 0x11, 0x62, 0, 0]);
        events.Receive([0x10, 1, 0x41, 0x11, 0x61, 0, 0]);
        events.Receive([0x10, 1, 0x41, 0x01, 0x62, 0, 0]);
        Assert.Equal(0, count);
        Assert.Equal(LinkState.Unknown, events.Link);
        events.Receive([0x10, 1, 0x41, 0x11, 0x62, 0, 0]);
        events.Receive([0x10, 1, 0x41, 0x11, 0x62, 0, 0]);
        Assert.Equal(1, count);
        Assert.Equal(LinkState.Disconnected, events.Link);
        events.Receive([0x10, 1, 0x41, 0x11, 0xa2, 0, 0]);
        Assert.Equal(2, count);
        Assert.Equal(LinkState.Connected, events.Link);
    }

    [Fact]
    public void OnlyFreshReadingsCanRecoverFromAMissedLinkUp()
    {
        using var events = new ReceiverEvents(null);
        using var pending = new CancellationTokenSource();
        int old = events.LinkVersion;
        events.Arm(8, 0x14, pending);
        events.Receive([0x10, 1, 0x41, 0x11, 0x62, 0, 0]);
        Assert.True(pending.IsCancellationRequested);
        events.Disarm();
        events.ConfirmReading(old);
        Assert.Equal(LinkState.Disconnected, events.Link);
        events.ConfirmReading(events.LinkVersion);
        Assert.Equal(LinkState.Connected, events.Link);
    }

    [Fact]
    public void ForeignOrLateErrorsCannotCancelAnUnrelatedRead()
    {
        using var events = new ReceiverEvents(null);
        using var pending = new CancellationTokenSource();
        events.Arm(8, 0x12, pending);
        events.Receive([0x10, 1, 0x8f, 8, 0x11, 9, 0]);
        events.Receive([0x10, 1, 0x8f, 1, 0x12, 9, 0]);
        events.Receive([0x10, 2, 0x8f, 8, 0x12, 9, 0]);
        events.Receive([0x11, 1, 0x8f, 8, 0x12, 9, 0]);
        events.Disarm();
        events.Receive([0x10, 1, 0x8f, 8, 0x12, 9, 0]);
        Assert.False(pending.IsCancellationRequested);
        Assert.Null(events.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MatchedShortErrorCompletesLongQueryWithoutWaitingForTheTimeout(bool offline)
    {
        using var events = new ReceiverEvents(null);
        if (offline) events.Receive([0x10, 1, 0x41, 0x11, 0x62, 0, 0]);
        using var stream = new RadioError(events);
        var result = await Lightspeed.ReadBatteryAsync(stream, Empty, CancellationToken.None, listener: events);
        Assert.True(stream.CancelledByShortError);
        Assert.Equal<byte?>(9, events.Error);
        Assert.Equal(offline ? LinkState.Disconnected : LinkState.Unknown, result.Connection);
        var previous = Empty with { Connection = LinkState.Connected, Percent = 39, Charging = true };
        var merged = result.WithPrevious(previous);
        Assert.Equal(!offline, merged.Stale);
        Assert.Equal<byte?>(offline ? null : (byte)39, merged.Percent);
        Assert.Null(merged.Charging);
    }

    [Fact]
    public async Task AnUnresponsiveReceiverTimesOutWithAnUnconfirmedPreviousValue()
    {
        using var silent = new SilentReceiver();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var result = await Lightspeed.ReadBatteryAsync(silent, Empty, limit.Token);
        Assert.Equal(LinkState.Unknown, result.Connection);
        Assert.Null(result.Percent);
        var previous = Empty with { Connection = LinkState.Connected, Percent = 39, Charging = true };
        var stale = result.WithPrevious(previous);
        Assert.Equal<byte?>(39, stale.Percent);
        Assert.True(stale.Stale);
        Assert.Null(stale.Charging);
    }

    private sealed class SilentReceiver : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }

    [Fact]
    public async Task ApplicationShutdownPropagatesCancellation()
    {
        using var stop = new CancellationTokenSource();
        using var events = new ReceiverEvents(null);
        using var stream = new MemoryStream();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Lightspeed.ReadBatteryAsync(stream, Empty, stop.Token, listener: events));
    }

    private sealed class RadioError(ReceiverEvents events) : MemoryStream
    {
        public bool CancelledByShortError { get; private set; }
        private byte _software;

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _software = buffer.Span[3];
            return ValueTask.CompletedTask;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            events.Receive([0x10, 1, 0x8f, 0, _software, 0x09, 0]);
            CancelledByShortError = cancellationToken.IsCancellationRequested;
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Expected operation cancellation");
        }
    }
}
