using System.IO.Pipes;
using Zancell.Agent;
using Zancell.Core;
using Zancell.Settings;
using Zancell.Settings.Ui;
using Zancell.Windows;

namespace Zancell.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("Zancell-update-");
    private string Pathname => Path.Combine(_directory.FullName, "settings.json");

    public void Dispose()
    {
        foreach (var file in _directory.EnumerateFiles()) file.Delete();
        _directory.Delete();
    }

    private static readonly Dictionary<string, string> Notes = new() { ["en"] = "Changes", ["ja"] = "変更内容" };
    private static Message Snapshot(string language = "en") => new(MessageType.Snapshot)
    {
        Language = language, Revision = 7, Settings = new() { Language = language }
    };

    [Fact]
    public void ApplyRequiresAnOfferAndAnAcknowledgedRevision()
    {
        List<Message> sent = [];
        var model = new SettingsModel { Send = sent.Add };
        model.Receive(Snapshot());
        model.ChooseUpdate(true);
        Assert.Empty(sent);
        model.CheckForUpdates();
        model.CheckForUpdates();
        Assert.Equal(MessageType.CheckForUpdates, Assert.Single(sent).Type);
        var reply = new Message(MessageType.UpdateStateChanged)
            { Update = new(UpdatePhase.Available, "2.0.0", Notes: Notes) };
        model.Receive(reply);
        model.Edit(model.Draft with { Theme = Theme.Dark });
        model.ChooseUpdate(true);
        Assert.Equal(2, sent.Count);
        model.Receive(sent[1] with { Type = MessageType.SettingsChanged, Revision = 8, Language = "en" });
        model.ChooseUpdate(true);
        model.ChooseUpdate(true);
        model.CheckForUpdates();
        Assert.Equal(3, sent.Count);
        Assert.Equal(MessageType.ApplyUpdate, sent[2].Type);
        Assert.Equal(8, sent[2].Revision);
        Assert.Equal("2.0.0", sent[2].TargetVersion);
        Assert.False(model.CanEdit);
        Assert.Null(sent[2].Update);
        model.Receive(new(MessageType.UpdateStateChanged) { Update = new(UpdatePhase.Failed, Failure: UpdateFailure.Connection) });
        Assert.True(model.CanEdit);
    }

    [Fact]
    public void UpdateResultDoesNotReplaceTheNextExplicitCheck()
    {
        List<Message> sent = [];
        var model = new SettingsModel { Send = sent.Add };
        using var view = new SettingsView(model);
        model.UpdatesRequested = () => view.OpenUpdates(true);
        model.Receive(Snapshot() with { ShowUpdates = true, Update = new(UpdatePhase.Installed, AppBuild.Version) });
        Assert.Empty(sent);
        view.OpenUpdates();
        Assert.Equal(MessageType.CheckForUpdates, Assert.Single(sent).Type);
    }

    [Fact]
    public void NotesFallbackUsesTheOriginalEnglishDocument()
    {
        var notes = new UpdateStatus(UpdatePhase.Available, "1.2.3", Notes: Notes);
        Assert.Equal("変更内容", notes.ReleaseNotes("ja"));
        Assert.Equal("Changes", notes.ReleaseNotes("fr"));
        Assert.Equal("Changes", (notes with { Notes = new() { ["en"] = "Changes", ["ja"] = "" } }).ReleaseNotes("ja"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PendingHandoffRecoversPreMigrationSettingsOrAcceptsTheNewVersion(bool rollback)
    {
        var settings = new AppSettings { Language = "ja", Devices = [new("a") { Color = Accent.Mint, Name = "設定" }] };
        var store = new SettingsStore(Pathname);
        Assert.Equal(Problem.None, store.Commit(settings, 0));
        var bytes = File.ReadAllBytes(Pathname);
        var journal = new UpdateJournal(Pathname);
        journal.Prepare(settings, "65000.0.1");
        if (rollback) File.WriteAllText(Pathname, "{\"schemaVersion\":123}");
        var actual = rollback ? AppBuild.Version : "65000.0.1";
        var result = journal.Recover(actual, () => actual);
        Assert.Equal(rollback ? UpdatePhase.Failed : UpdatePhase.Installed, result.Phase);
        Assert.Equal(rollback ? UpdateFailure.Apply : UpdateFailure.None, result.Failure);
        Assert.Equal(bytes, File.ReadAllBytes(Pathname));
        Assert.Equal(bytes, File.ReadAllBytes(Pathname + ".before-update"));
        Assert.Equal(UpdateStatus.Idle, journal.Recover(actual, () => actual));
        Assert.Equal(rollback, File.Exists(Pathname + ".after-update"));
    }

    [Fact]
    public void DamagedBackupOrMixedBinariesCannotSilentlyCompleteAnUpdate()
    {
        var journal = new UpdateJournal(Pathname);
        journal.Prepare(new(), "2.3.4");
        Assert.Equal(UpdateFailure.Recovery, journal.Recover("2.3.4", () => "2.3.3").Failure);
        File.WriteAllText(Pathname + ".before-update", "{}");
        var recovered = journal.Recover(AppBuild.Version, () => AppBuild.Version);
        Assert.Equal(UpdateFailure.Recovery, recovered.Failure);
        var store = new SettingsStore(Pathname);
        store.Load();
        new AgentState(store, false).ConfigureUpdates(null, recovered);
        Assert.Equal(Problem.ReadOnly, store.Commit(new(), 0));
        Assert.True(File.Exists(Pathname + ".update.json"));
        Assert.False(File.Exists(Pathname));
    }

    [Theory]
    [MemberData(nameof(LayoutTests.Modes), MemberType = typeof(LayoutTests))]
    public void LocalizedUpdateActionsFitTheNarrowWindow(string language, bool light, uint dpi)
    {
        List<Message> sent = [];
        var model = new SettingsModel { Send = sent.Add };
        model.Receive(Snapshot(language));
        using var view = new SettingsView(model);
        using var frame = new Frame(Native.Px(570, dpi), Native.Px(430, dpi));
        void Render(UpdateStatus next)
        {
            model.Receive(new(MessageType.UpdateStateChanged) { Update = next });
            view.Draw(frame.Canvas, frame.Bitmap.Width, frame.Bitmap.Height, dpi, Palette.Create(light, false), light);
            frame.Flush();
            foreach (var c in view.Controls)
            {
                Assert.InRange(c.Bounds.Right, 1, 570);
                Assert.InRange(c.Bounds.Bottom, 1, 430);
                Assert.DoesNotContain(view.Controls, other => other != c && c.Bounds.IntersectsWith(other.Bounds));
            }
        }
        view.OpenUpdates();
        Render(new(UpdatePhase.Checking));
        var notes = string.Concat(Enumerable.Repeat("A 長い変更点のテスト 🎧 e\u0301   ", 25));
        Render(new(UpdatePhase.Available, "2.0.0", Notes: new() { ["en"] = notes }));
        Assert.Contains(notes, view.UpdateDescription);
        Assert.True(view.Scroll(333, 120));
        Assert.Contains(view.Controls, c => c.Key == "update-install");
        Assert.Single(view.Controls, c => c.Key == "update-later").Invoke();
        Assert.Equal(MessageType.DeferUpdate, sent[^1].Type);
        Assert.DoesNotContain(sent, m => m.Type == MessageType.ApplyUpdate);
        view.OpenUpdates();
        Render(new(UpdatePhase.Downloading, "2.0.0", 70));
        Assert.DoesNotContain(view.Controls, c => c.Key == "update-install");
        Render(new(UpdatePhase.Preparing, "2.0.0"));
        foreach (UpdateFailure failure in Enum.GetValues<UpdateFailure>().Skip(1))
        {
            Render(new(UpdatePhase.Failed, Failure: failure));
            Assert.Equal(failure != UpdateFailure.Recovery, view.Controls.Any(c => c.Key == "update-retry"));
        }
        Render(new(UpdatePhase.Current));
    }

    [Fact]
    public async Task DevelopmentBuildAcceptsMatchingClientButDoesNotContactAnUpdateServer()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var name = LocalPipe.Name(true) + "." + Guid.NewGuid().ToString("N");
        var state = new AgentState(new SettingsStore(Pathname), true);
        var server = state.ListenAsync(name, stop.Token);
        try
        {
            using var client = LocalPipe.Client(name);
            await client.ConnectAsync(3000, stop.Token);
            await Protocol.WriteAsync(client, Message.Hello, stop.Token);
            var snapshot = await Protocol.ReadAsync(client, stop.Token);
            Assert.True(snapshot.Demo);
            Assert.Null(snapshot.Update);
            await Protocol.WriteAsync(client, new(MessageType.CheckForUpdates), stop.Token);
            Assert.Equal(UpdatePhase.Unavailable, (await Protocol.ReadAsync(client, stop.Token)).Update?.Phase);
        }
        finally
        {
            await stop.CancelAsync();
            try { await server; } catch (OperationCanceledException) { }
        }
    }

    [Fact]
    public async Task WrongBuildCannotConnectEvenWithMatchingProtocol()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var name = LocalPipe.Name(true) + "." + Guid.NewGuid().ToString("N");
        var state = new AgentState(new SettingsStore(Pathname), false);
        var server = state.ListenAsync(name, stop.Token);
        try
        {
            using var client = LocalPipe.Client(name);
            await client.ConnectAsync(3000, stop.Token);
            await Protocol.WriteAsync(client, Message.Hello with { AppVersion = "other" }, stop.Token);
            Assert.Equal(Problem.Incompatible, (await Protocol.ReadAsync(client, stop.Token)).Error);
        }
        finally
        {
            await stop.CancelAsync();
            try { await server; } catch (OperationCanceledException) { }
        }
    }

    [Fact]
    public async Task AgentIgnoresStaleConsentAndStopsIfSettingsRefusesToExit()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        var token = stop.Token;
        var name = LocalPipe.Name(true) + "." + Guid.NewGuid().ToString("N");
        var state = new AgentState(new SettingsStore(Pathname), false);
        int downloads = 0, applies = 0;
        var checkedRelease = new TaskCompletionSource<UpdateOffer?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int checks = 0;
        state.ConfigureUpdates(_ => { Interlocked.Increment(ref checks); return checkedRelease.Task; }, UpdateStatus.Idle);
        state.RequestUpdates();
        var server = state.ListenAsync(name, token);
        using NamedPipeClientStream client = LocalPipe.Client(name);
        async Task Send(MessageType type, string? version = null) =>
            await Protocol.WriteAsync(client, new(type) { TargetVersion = version }, token);
        async Task<UpdateStatus> Read()
        {
            var response = await Protocol.ReadAsync(client, token);
            Assert.Equal(MessageType.UpdateStateChanged, response.Type);
            return Assert.IsType<UpdateStatus>(response.Update);
        }
        try
        {
            await client.ConnectAsync(3000, token);
            await Protocol.WriteAsync(client, Message.Hello, token);
            Assert.True((await Protocol.ReadAsync(client, token)).ShowUpdates);
            await Send(MessageType.CheckForUpdates);
            await Send(MessageType.CheckForUpdates);
            Assert.Equal(UpdatePhase.Checking, (await Read()).Phase);
            await Send(MessageType.GetSnapshot);
            Assert.Equal(MessageType.Snapshot, (await Protocol.ReadAsync(client, token)).Type);
            checkedRelease.SetResult(new("1.2.3", Notes, (_, _) =>
            {
                Interlocked.Increment(ref downloads);
                return Task.FromResult<Action>(() => Interlocked.Increment(ref applies));
            }));
            Assert.Equal(UpdatePhase.Available, (await Read()).Phase);
            Assert.Equal(1, checks);
            await Send(MessageType.ApplyUpdate, "1.2.4");
            Assert.Equal(UpdatePhase.Available, (await Read()).Phase);
            await Send(MessageType.DeferUpdate, "1.2.3");
            Assert.Equal(UpdatePhase.Idle, (await Read()).Phase);
            await Send(MessageType.ApplyUpdate, "1.2.3");
            Assert.Equal(UpdatePhase.Idle, (await Read()).Phase);
            Assert.Equal(0, downloads);
            await Send(MessageType.CheckForUpdates);
            Assert.Equal(UpdatePhase.Checking, (await Read()).Phase);
            Assert.Equal(UpdatePhase.Available, (await Read()).Phase);
            await Send(MessageType.ApplyUpdate, "1.2.3");
            Assert.Equal(UpdatePhase.Downloading, (await Read()).Phase);
            Assert.Equal(UpdatePhase.Preparing, (await Read()).Phase);
            Assert.Equal(MessageType.Exit, (await Protocol.ReadAsync(client, token)).Type);
            // Deliberately keep this Settings peer and its owning process alive.
            Assert.Equal(UpdateFailure.SettingsOpen, (await Read()).Failure);
            Assert.Equal(1, downloads);
            Assert.Equal(0, applies);
            Assert.False(state.Preparing);
            Assert.False(File.Exists(Pathname + ".update.json"));
        }
        finally
        {
            await stop.CancelAsync();
            try { await server; } catch (OperationCanceledException) { }
        }
    }
}
