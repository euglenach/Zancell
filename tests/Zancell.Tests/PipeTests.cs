using System.IO.Pipes;
using Zancell.Agent;
using Zancell.Agent.Devices;
using Zancell.Core;
using Zancell.Settings;
using Zancell.Windows;

namespace Zancell.Tests;

public sealed class PipeTests
{
    private static async Task ConnectAsync(NamedPipeClientStream pipe, CancellationToken token)
    {
        // ConnectAsync blocks a pool worker while the previous client disconnects. In these
        // in-process tests the Agent needs that same pool to reopen its single pipe instance.
        await Task.Factory.StartNew(() => pipe.Connect(3000), token,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.True(LocalPipe.IsLocalServer(pipe));
    }

    private static async Task<Message> ReadInitialSnapshotAsync(NamedPipeClientStream pipe, CancellationToken token)
    {
        await ConnectAsync(pipe, token);
        await Protocol.WriteAsync(pipe, Message.Hello, token);
        var snapshot = await Protocol.ReadAsync(pipe, token);
        Assert.Equal(MessageType.Snapshot, snapshot.Type);
        return snapshot;
    }

    [Fact]
    public async Task SleepClearsTheSettingsReadingAndOnlyBluetoothRetriesWithoutADeviceNotification()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = stop.Token;
        string name = LocalPipe.Name(true) + "." + Guid.NewGuid().ToString("N");
        var directory = Directory.CreateTempSubdirectory("Zancell-sleep-");
        var agent = new AgentState(new SettingsStore(Path.Combine(directory.FullName, "settings.json")), true);
        var model = new SettingsModel();
        var cached = new Device("a", "Audio", DeviceKind.Headphones, Transport.Bluetooth,
            LinkState.Connected, 90, null, DateTimeOffset.UtcNow.AddMinutes(-3));
        var mouse = new Device("m", "Mouse", DeviceKind.Mouse, Transport.Receiver, LinkState.Connected, 34);
        int audioScans = 0, mouseScans = 0;
        var monitor = new DeviceMonitor(agent.Update);
        var run = monitor.RunAsync(
            () => [++audioScans <= 2 ? cached : cached with { ObservedAt = DateTimeOffset.UtcNow }],
            _ => { mouseScans++; return Task.FromResult<List<Device>>([mouse]); }, token);
        var server = agent.ListenAsync(name, token);
        try
        {
            using var pipe = LocalPipe.Client(name);
            model.Receive(await ReadInitialSnapshotAsync(pipe, token));
            Assert.Equal([cached, mouse], model.Devices);

            monitor.Refresh(suspended: true);
            model.Receive(await Protocol.ReadAsync(pipe, token));
            Assert.Equal([cached with { Percent = null, ObservedAt = null }, mouse], model.Devices);
            var cells = Indicator.Arrange(model.Devices, model.Draft, true);
            Assert.Equal("—", model.Text.Percent(cells[0].Device.Percent));

            monitor.Refresh(suspended: false);
            // The cached scan must not trigger an update. The next change is
            // a fresh measurement of the same level, with no USB wake-up.
            model.Receive(await Protocol.ReadAsync(pipe, token));
            Assert.Equal(3, audioScans);
            Assert.Equal(2, mouseScans);
            Assert.Equal(cached.Percent, model.Devices[0].Percent);
            Assert.True(model.Devices[0].ObservedAt > cached.ObservedAt);
            Assert.False(model.Devices[0].Stale);
            Assert.Equal(mouse, model.Devices[1]);
            Assert.Empty(directory.EnumerateFiles());
        }
        finally
        {
            await stop.CancelAsync();
            try { await Task.WhenAll(server, run); } catch (OperationCanceledException) { }
            directory.Delete();
        }
    }

    [Fact]
    public async Task DeviceRequestsUseTheLastStartupClickThenNavigateWithoutReplayingOnReconnect()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var token = stop.Token;
        string name = LocalPipe.Name(true) + "." + Guid.NewGuid().ToString("N");
        var directory = Directory.CreateTempSubdirectory("Zancell-navigation-");
        var agent = new AgentState(new SettingsStore(Path.Combine(directory.FullName, "settings.json")), true);
        var a = new Device("a", "Mouse", DeviceKind.Mouse, Transport.Receiver, LinkState.Connected, 39);
        var b = a with { Id = "b" };
        agent.Update([a, b]);
        var server = agent.ListenAsync(name, token);

        try
        {
            agent.RequestDevice(a.Id);
            agent.RequestDevice(b.Id);
            using (var first = LocalPipe.Client(name))
            {
                var initial = await ReadInitialSnapshotAsync(first, token);
                Assert.Equal(b.Id, initial.DeviceId);
                agent.RequestDevice(a.Id);
                var request = await Protocol.ReadAsync(first, token);
                Assert.Equal(MessageType.OpenDevice, request.Type);
                Assert.Equal(a.Id, request.DeviceId);
                Assert.Null(request.Settings);
                Assert.Null(request.Devices);
            }
            using var second = LocalPipe.Client(name);
            var reopened = await ReadInitialSnapshotAsync(second, token);
            Assert.Null(reopened.DeviceId);
            Assert.Equal(0, reopened.Revision);
            Assert.Empty(directory.EnumerateFiles());
        }
        finally
        {
            await stop.CancelAsync();
            try { await server; } catch (OperationCanceledException) { }
            directory.Delete();
        }
    }

    [Fact]
    public async Task ReconnectAndRetryPreserveCommittedSettingsAfterAReplacementFailure()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var token = stop.Token;
        string name = LocalPipe.Name(true) + "." + Guid.NewGuid().ToString("N");
        var directory = Directory.CreateTempSubdirectory("Zancell-recovery-");
        string path = Path.Combine(directory.FullName, "settings.json");
        var store = new SettingsStore(path);
        var agent = new AgentState(store, true);
        var server = agent.ListenAsync(name, token);
        var mouse = new Device("sample", "mouse", DeviceKind.Mouse, Transport.Receiver, LinkState.Connected, 39);
        var model = new SettingsModel();
        var queue = new Queue<Message>();
        model.Send = queue.Enqueue;

        async Task Save(NamedPipeClientStream pipe)
        {
            await Protocol.WriteAsync(pipe, queue.Dequeue(), token);
            model.Receive(await Protocol.ReadAsync(pipe, token));
        }

        try
        {
            agent.Update([mouse]);
            using (var first = LocalPipe.Client(name))
            {
                model.Receive(await ReadInitialSnapshotAsync(first, token));
                model.Edit(model.Draft with
                    { Language = "en", Devices = [new(mouse.Id) { Name = "保護する名前" }] });
                await Save(first);
                Assert.Equal(1, model.Revision);
                var original = File.ReadAllBytes(path);
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    model.Edit(model.Draft with { Language = "ja" });
                    await Save(first);
                    Assert.Equal(Problem.SaveFailed, model.Error);
                    Assert.True(model.CanRetry);
                    Assert.Equal("en", model.LanguageChoice);
                    Assert.Equal(1, model.Revision);
                    Assert.Equal(original, File.ReadAllBytes(path));
                    Assert.Empty(directory.EnumerateFiles("*.tmp"));
                }
                agent.Update([mouse with { Connection = LinkState.Disconnected, Percent = null }]);
                model.Receive(await Protocol.ReadAsync(first, token));
                Assert.Equal(LinkState.Disconnected, Assert.Single(model.Devices).Connection);
                model.Retry();
                await Save(first);
                Assert.Equal(2, model.Revision);
                Assert.Equal("ja", model.LanguageChoice);
                Assert.Equal(original, File.ReadAllBytes(path + ".bak"));
            }
            model.Disconnected();
            agent.Update([mouse with { Percent = 38 }]);
            using (var second = LocalPipe.Client(name))
            {
                model.Receive(await ReadInitialSnapshotAsync(second, token));
                Assert.Equal(2, model.Revision);
                Assert.Equal("ja", model.Text.Language);
                Assert.Equal<byte?>(38, Assert.Single(model.Devices).Percent);
                Assert.Equal("保護する名前", Assert.Single(model.Draft.Devices).Name);
                Assert.Empty(queue);
            }
            var reloaded = new SettingsStore(path);
            reloaded.Load();
            Assert.True(reloaded.Current.SameValues(model.Draft));
        }
        finally
        {
            await stop.CancelAsync();
            try { await server; } catch (OperationCanceledException) { }
            File.Delete(path);
            File.Delete(path + ".bak");
            directory.Delete();
        }
    }

    [Fact]
    public async Task AgentSurvivesPartialFramesAndResynchronizesAfterLostAcknowledgement()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        CancellationToken token = stop.Token;
        string name = LocalPipe.Name(true) + "." + Guid.NewGuid().ToString("N");
        var directory = Directory.CreateTempSubdirectory("Zancell-tests-");
        string file = Path.Combine(directory.FullName, "settings.json");
        var store = new SettingsStore(file);
        var agent = new AgentState(store, true);
        var server = agent.ListenAsync(name, token);
        var original = new Device("sample", "イヤホン", DeviceKind.Headphones, Transport.Bluetooth, LinkState.Connected, 0);
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            using (var truncated = LocalPipe.Client(name))
            {
                await ConnectAsync(truncated, token);
                await truncated.WriteAsync(new byte[] { 9, 0, 0, 0, 1 }, token);
            }
            using (var wrongVersion = LocalPipe.Client(name))
            {
                await ConnectAsync(wrongVersion, token);
                await Protocol.WriteAsync(wrongVersion, new(MessageType.GetSnapshot)
                    { ProtocolVersion = Message.Version + 1 }, token);
                Assert.Equal(Problem.Incompatible, (await Protocol.ReadAsync(wrongVersion, token)).Error);
            }

            agent.Update([original]);
            using (var first = LocalPipe.Client(name))
            {
                var before = await ReadInitialSnapshotAsync(first, token);
                Assert.Equal(original, Assert.Single(before.Devices!));
                var changed = original with { Percent = null, Connection = LinkState.Disconnected };
                agent.Update([changed]);
                var devices = await Protocol.ReadAsync(first, token);
                Assert.Equal(MessageType.DevicesChanged, devices.Type);
                Assert.Equal(changed, Assert.Single(devices.Devices!));
                Assert.Null(devices.Settings);
                Assert.Equal(before.Revision, devices.Revision);

                agent.Changed += () => accepted.TrySetResult();
                await Protocol.WriteAsync(first, new(MessageType.UpdateSettings)
                {
                    Revision = before.Revision, RequestId = 1,
                    Settings = before.Settings! with { Language = "ja", Devices = [new(original.Id) { Name = "日本語 A" }] }
                }, token);
                await accepted.Task.WaitAsync(token);
                // Lose the acknowledgement by closing the client before it reads the response.
            }

            using (var second = LocalPipe.Client(name))
            {
                var latest = await ReadInitialSnapshotAsync(second, token);
                Assert.Equal(1, latest.Revision);
                Assert.Equal("ja", latest.Language);
                Assert.Equal("日本語 A", Assert.Single(latest.Settings!.Devices).Name);
                Assert.Equal(LinkState.Disconnected, Assert.Single(latest.Devices!).Connection);
                Assert.True(agent.RequestClose());
                Assert.Equal(MessageType.Exit, (await Protocol.ReadAsync(second, token)).Type);
            }
            var saved = new SettingsStore(file);
            saved.Load();
            Assert.Equal("ja", saved.Current.Language);
            Assert.False(saved.ReadOnly);
        }
        finally
        {
            await stop.CancelAsync();
            try { await server; }
            catch (OperationCanceledException) { }
            File.Delete(file);
            File.Delete(file + ".bak");
            directory.Delete();
        }
    }
}
