using Zancell.Core;
using Zancell.Settings;

namespace Zancell.Tests;

public sealed class StateTests
{
    private static Message Initial(long version, string language) => new(MessageType.Snapshot)
    {
        Revision = version,
        Settings = new() { Language = language },
        Language = language
    };

    [Fact]
    public void DeviceRequestsLeavePendingEditsIntactAndIgnoreUnknownIds()
    {
        List<string> opened = [];
        List<Message> sent = [];
        var model = new SettingsModel { DeviceRequested = opened.Add, Send = sent.Add };
        var a = new Device("a", "Mouse", DeviceKind.Mouse, Transport.Receiver, LinkState.Connected, 100);
        model.Receive(Initial(7, "ja") with { Devices = [a, a with { Id = "b" }], DeviceId = "b" });
        model.Edit(model.Draft with { Theme = Theme.Dark });
        model.Receive(new(MessageType.OpenDevice) { DeviceId = "a" });
        model.Receive(new(MessageType.OpenDevice) { DeviceId = "unknown" });
        model.Receive(new(MessageType.OpenDevice));
        Assert.Equal(["b", "a"], opened);
        Assert.True(model.Waiting);
        Assert.Equal(7, model.Revision);
        Assert.Equal(Theme.Dark, model.Draft.Theme);
        model.Receive(Assert.Single(sent) with { Type = MessageType.SettingsChanged, Revision = 8 });
        Assert.False(model.Waiting);
        Assert.Equal(8, model.Revision);
    }

    [Fact]
    public void ConsecutiveEditsKeepTheLastValueUntilItIsAcknowledged()
    {
        List<Message> sent = [];
        SettingsModel model = new() { Send = sent.Add };
        model.Receive(Initial(100, "en"));
        model.Edit(model.Draft with { Language = "ja" });
        model.Edit(model.Draft with { Theme = Theme.Dark });
        model.Edit(model.Draft with { Theme = Theme.Light });
        var first = Assert.Single(sent);
        Assert.Equal(100, first.Revision);
        model.Receive(first with { Type = MessageType.SettingsChanged, Revision = 101, Language = "ja" });
        Assert.Equal(2, sent.Count);
        Assert.Equal(Theme.Light, model.Draft.Theme);
        Assert.Equal(101, sent[1].Revision);
        Assert.Equal("ja", model.Text.Language);
        model.Receive(sent[1] with { Type = MessageType.SettingsChanged, Revision = 102, Language = "ja" });
        Assert.False(model.Waiting);
    }

    [Fact]
    public void FailedLanguageSaveRestoresBothChoiceAndResolvedLanguage()
    {
        List<Message> sent = [];
        SettingsModel model = new() { Send = sent.Add };
        model.Receive(Initial(1, "en"));
        model.Edit(model.Draft with { Language = "ja" });
        model.Receive(Initial(1, "en") with { Type = MessageType.Error, Error = Problem.SaveFailed, RequestId = 1 });
        Assert.Equal("en", model.Draft.Language);
        Assert.Equal("en", model.Text.Language);
        Assert.True(model.CanRetry);
        model.Retry();
        Assert.Equal("ja", sent[1].Settings!.Language);
        Assert.Equal(1, sent[1].Revision);
    }

    [Fact]
    public void AnUnknownCommitResultIsReconciledWithoutReplay()
    {
        List<Message> sent = [];
        SettingsModel model = new() { Send = sent.Add };
        model.Receive(Initial(0, "ja"));
        model.Edit(model.Draft with { Language = "en" });
        model.Disconnected();
        model.Edit(model.Draft with { Theme = Theme.Dark });
        Assert.False(model.CanEdit);
        model.Receive(Initial(1, "en"));
        Assert.Single(sent);
        Assert.True(model.CanEdit);
        Assert.False(model.Waiting);
        Assert.Equal("en", model.Text.Language);
    }

    [Fact]
    public void ARepeatedSnapshotOrUnchangedSaveDoesNotInvalidateTheView()
    {
        int changes = 0;
        List<Message> sent = [];
        var model = new SettingsModel { Changed = () => changes++, Send = sent.Add };
        model.Receive(Initial(2, "ja"));
        model.Receive(Initial(2, "ja"));
        Assert.Equal(1, changes);
        model.Edit(model.Draft with { Theme = Theme.Light });
        Assert.Equal(2, changes);
        model.Receive(Assert.Single(sent) with
            { Type = MessageType.SettingsChanged, Revision = 3, Language = "ja", Settings = new() { Language = "ja", Theme = Theme.Light } });
        Assert.Equal(2, changes);
        Assert.False(model.Waiting);
    }

    [Theory]
    [InlineData("en", "ja", "ja")]
    [InlineData("system", "ja", "ja")]
    public void ChoiceAndTranslationsAreInvalidatedTogetherAfterAcknowledgement(
        string selected, string target, string resolved)
    {
        List<Message> sent = [];
        int changes = 0;
        var model = new SettingsModel { Changed = () => changes++, Send = sent.Add };
        model.Receive(Initial(3, selected) with { Language = selected == "system" ? resolved : selected });
        model.Edit(model.Draft with { Language = target });
        Assert.Equal(selected, model.LanguageChoice);
        Assert.Equal(1, changes);
        model.Receive(Assert.Single(sent) with
            { Type = MessageType.SettingsChanged, Revision = 4, Language = resolved });
        Assert.Equal(target, model.LanguageChoice);
        Assert.Equal(resolved, model.Text.Language);
        Assert.Equal(2, changes);
        Assert.False(model.Waiting);
        model.Edit(model.Draft with { Language = target });
        Assert.Single(sent);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void AConfirmationTimestampAloneDoesNotRedrawSettingsButIsKeptForStaleReadings()
    {
        int frames = 0;
        var model = new SettingsModel { Changed = () => frames++ };
        var sample = new Device("m", "M", DeviceKind.Mouse, Transport.Receiver, LinkState.Connected, 39,
            false, DateTimeOffset.UnixEpoch);
        var current = sample with { ObservedAt = sample.ObservedAt!.Value.AddMinutes(1) };
        model.Receive(Initial(0, "ja") with { Devices = [sample] });
        var message = new Message(MessageType.DevicesChanged) { Devices = [current] };
        model.Receive(message);
        Assert.Equal(1, frames);
        Assert.Equal(current.ObservedAt, Assert.Single(model.Devices).ObservedAt);
        model.Receive(message with { InTray = true });
        Assert.Equal(2, frames);
        model.Receive(message with { InTray = true, Devices = [current with { Stale = true }] });
        Assert.Equal(3, frames);
    }

    [Fact]
    public void AConfirmationTimestampAloneDoesNotRepaintTheTaskbar()
    {
        Device a = new("a", "sample", DeviceKind.Mouse, Transport.Receiver, LinkState.Connected, 40,
            false, DateTimeOffset.UnixEpoch);
        Device b = a with { ObservedAt = a.ObservedAt?.AddMinutes(1) };
        Assert.True(Indicator.SameReadings([a], [b]));
        Assert.False(Indicator.SameReadings([a], [b with { Percent = 39 }]));
        Assert.False(Indicator.SameReadings([a], [b with { Charging = true }]));
        Assert.False(Indicator.SameReadings([a with { Stale = true }], [b with { Stale = true }]));
    }
}
