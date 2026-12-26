using System.Text.Json;
using Zancell.Agent;
using Zancell.Core;
using Zancell.Windows;

namespace Zancell.Tests;

public sealed class DomainTests
{
    private static readonly Device A = new("a", "同名", DeviceKind.Headphones, Transport.Bluetooth, LinkState.Connected, 0);
    private static readonly Device B = A with { Id = "b", Percent = 60 };

    [Fact]
    public void ZeroUnknownAndStaleAreDistinct()
    {
        var opt = new DeviceOptions(A.Id);
        Assert.True(new Indicator(A, opt).Low);
        Assert.True(new Indicator(A with { Percent = 20 }, opt).Low);
        Assert.False(new Indicator(A with { Percent = null }, opt).Low);
        Assert.False(new Indicator(A with { Stale = true }, opt).Low);
        Assert.Null(Device.Validate(-1));
        Assert.Null(Device.Validate(101));
        Assert.Equal<byte?>(0, Device.Validate(0));
        Assert.Equal<byte?>(100, Device.Validate(100));
    }

    [Fact]
    public void NeverResurrectBatteryFromAnotherConnection()
    {
        Device lost = A with { Percent = null };
        var last = lost.WithPrevious(A);
        Assert.True(last.Stale);
        Assert.Equal<byte?>(0, last.Percent);
        Assert.Null(lost.WithPrevious(B).Percent);
        var disconnected = (A with { Connection = LinkState.Disconnected }).WithPrevious(A);
        Assert.Null(disconnected.Percent);
        Assert.Null(lost.WithPrevious(disconnected).Percent);
        Assert.Empty(Indicator.Arrange([disconnected], new(), true));
    }

    [Fact]
    public void IdenticalNamesSortByStableIdentity()
    {
        var options = new AppSettings().Edit([A, B], new("b") { Name = "右", Color = Accent.Mint }, -1);
        var rows = Indicator.Arrange([A, B], options, true);
        Assert.Equal(["b", "a"], rows.Select(x => x.Device.Id));
        Assert.Equal("右", rows[0].Label);
        Assert.Equal(A.Name, rows[1].Label);
        var hidden = options.Edit([A, B], rows[0].Options with { Show = false });
        Assert.Equal("a", Assert.Single(Indicator.Arrange([B, A], hidden, true)).Device.Id);
    }

    [Fact]
    public void RejectInvalidInput()
    {
        Assert.False(new AppSettings { Devices = [new("a"), new("a")] }.IsValid());
        Assert.False(new AppSettings { Devices = [new("a") { Threshold = 101 }] }.IsValid());
        Assert.False(new AppSettings { Language = "unknown" }.IsValid());
        Assert.False(new AppSettings { Theme = (Theme)100 }.IsValid());
        Assert.False(new AppSettings { Devices = [new("a") { Name = "x\ny" }] }.IsValid());
    }

    [Theory]
    [InlineData(96)]
    [InlineData(144)]
    [InlineData(192)]
    public void TabStripOnlyUsesUnoccupiedBounds(int dpi)
    {
        var area = new TaskbarArea(1, new Rect(0, 0, 1920, 100), (uint)dpi,
            [new(0, 0, 800, 100), new(1600, 0, 1720, 100)], 1720);
        int width = Native.Px(130, (uint)dpi);
        var place = area.Place(width, Native.Px(26, (uint)dpi));
        Assert.True(place.HasValue && place.Value.X > 800 && place.Value.X + width < 1600);
        Assert.Null(area.Place(800, 10));
        Assert.Null(area.Place(100, 102));
        Assert.Null((area with { Occupied = [] }).Place(10, 10));
    }

    [Fact]
    public void FileMigrationBackupAndConflict()
    {
        using var files = new TempFiles();
        File.WriteAllText(files.Path, """{"schemaVersion":0,"devices":[{"id":"test","name":"日本語"}]}""");
        var store = new SettingsStore(files.Path);
        store.Load();
        Assert.Equal("system", store.Current.Language);
        Assert.Equal("日本語", store.Current.Devices[0].Name);
        Assert.Equal(Problem.None, store.Commit(store.Current with { Language = "ja" }, 0));
        Assert.Equal(Problem.Conflict, store.Commit(new(), 0));
        Assert.Equal(Problem.Invalid, store.Commit(new() { Language = "fr" }, 1));
        var reloaded = new SettingsStore(files.Path);
        reloaded.Load();
        Assert.Equal("ja", reloaded.Current.Language);
        Assert.True(File.Exists(files.Path + ".bak"));
        Assert.Contains("日本語", File.ReadAllText(files.Path));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("""{"schemaVersion":999}""")]
    [InlineData("""{"devices":null}""")]
    public void NeverOverwriteUnreadableFiles(string content)
    {
        using var files = new TempFiles();
        File.WriteAllText(files.Path, content);
        var store = new SettingsStore(files.Path);
        store.Load();
        Assert.True(store.ReadOnly);
        Assert.Equal(Problem.ReadOnly, store.Commit(new(), 0));
        Assert.Equal(content, File.ReadAllText(files.Path));
    }

    [Fact]
    public void FailedWritesDoNotAdvanceSettings()
    {
        using var files = new TempFiles();
        File.WriteAllText(files.Path, "occupied");
        var failures = new List<int>();
        var store = new SettingsStore(System.IO.Path.Combine(files.Path, "settings.json"), failures.Add);
        Assert.Equal(Problem.SaveFailed, store.Commit(new() { Language = "ja" }, 0));
        Assert.True(Assert.Single(failures) < 0);
        Assert.Equal(0, store.Revision);
        Assert.Equal("system", store.Current.Language);
    }

    [Fact]
    public void InterruptedTemporaryFileDoesNotReplaceTheLastCommit()
    {
        using var files = new TempFiles();
        var store = new SettingsStore(files.Path);
        Assert.Equal(Problem.None, store.Commit(new() { Language = "ja" }, 0));
        string temporary = files.Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, """{"schemaVersion":1,"language":"e""");
            var restored = new SettingsStore(files.Path);
            restored.Load();
            Assert.False(restored.ReadOnly);
            Assert.Equal("ja", restored.Current.Language);
            Assert.Equal(Problem.None, restored.Commit(restored.Current with { Theme = Theme.Dark }, 0));
            var latest = new SettingsStore(files.Path);
            latest.Load();
            Assert.Equal(Theme.Dark, latest.Current.Theme);
            Assert.Equal("ja", latest.Current.Language);
        }
        finally { File.Delete(temporary); }
    }

    [Theory]
    [InlineData("{", "ja")]
    [InlineData("""{"schemaVersion":99}""", "system")]
    public void OnlyDamagedFilesFallBackToThePreviousRevisionWithoutChangingTheOriginal(string content, string expected)
    {
        using var files = new TempFiles();
        var store = new SettingsStore(files.Path);
        Assert.Equal(Problem.None, store.Commit(new() { Language = "ja" }, 0));
        Assert.Equal(Problem.None, store.Commit(new() { Language = "en" }, 1));
        var backup = File.ReadAllText(files.Path + ".bak");
        File.WriteAllText(files.Path, content);
        var restored = new SettingsStore(files.Path);
        restored.Load();
        Assert.True(restored.ReadOnly);
        Assert.Equal(expected, restored.Current.Language);
        Assert.Equal(Problem.ReadOnly, restored.Commit(new(), 0));
        Assert.Equal(backup, File.ReadAllText(files.Path + ".bak"));
        Assert.Equal(content, File.ReadAllText(files.Path));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(0)]
    public void AReaderOfThePreviousBackupCannotCauseAPartialCommit(int releaseAfter)
    {
        using var files = new TempFiles();
        string backup = files.Path + ".bak";
        var failures = new List<int>();
        FileStream? reader = null;
        var store = new SettingsStore(files.Path, error =>
        {
            failures.Add(error);
            if (failures.Count == releaseAfter) reader?.Dispose();
        });
        Assert.Equal(Problem.None, store.Commit(new(), 0));
        Assert.Equal(Problem.None, store.Commit(new() { Language = "ja" }, 1));
        var saved = File.ReadAllBytes(files.Path);
        var older = File.ReadAllBytes(backup);
        using (reader = File.Open(backup, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = store.Commit(new() { Language = "en" }, 2);
            Assert.All(failures, error => Assert.Equal(unchecked((int)0x80070497), error));
            Assert.Equal(releaseAfter == 0 ? 5 : releaseAfter, failures.Count);
            if (releaseAfter == 0)
            {
                Assert.Equal(Problem.SaveFailed, result);
                Assert.Equal(2, store.Revision);
                Assert.Equal("ja", store.Current.Language);
                Assert.Equal(saved, File.ReadAllBytes(files.Path));
                Assert.Equal(older, File.ReadAllBytes(backup));
            }
            else
            {
                Assert.Equal(Problem.None, result);
                Assert.Equal(3, store.Revision);
                Assert.Equal("en", store.Current.Language);
                Assert.Equal(saved, File.ReadAllBytes(backup));
            }
        }
        Assert.Empty(Directory.EnumerateFiles(System.IO.Path.GetDirectoryName(files.Path)!, "*.tmp"));
    }

    private sealed class TempFiles : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(Directory.CreateTempSubdirectory("zc-").FullName, "settings.json");
        public void Dispose()
        {
            File.Delete(Path);
            File.Delete(Path + ".bak");
            Directory.Delete(System.IO.Path.GetDirectoryName(Path)!);
        }
    }

    [Fact]
    public async Task IpcPreservesRawValues()
    {
        using var buffer = new MemoryStream();
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var cable = new Device("mouse", "マウス", DeviceKind.Mouse, Transport.Wired, LinkState.Connected, 33, true);
        var msg = new Message(MessageType.Snapshot) { Devices = [A, B with { Percent = null }, cable], Settings = new() };
        await Protocol.WriteAsync(buffer, msg, cancel.Token);
        buffer.Position = 0;
        Message actual = await Protocol.ReadAsync(buffer, cancel.Token);
        Assert.Equal(msg.Devices, actual.Devices);
        Assert.False(JsonSerializer.IsReflectionEnabledByDefault);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(Protocol.MaxBytes + 1)]
    public async Task InvalidLengthsFailBeforeReadingPayload(int length)
    {
        using var buffer = new MemoryStream(BitConverter.GetBytes(length));
        await Assert.ThrowsAsync<InvalidDataException>(() => Protocol.ReadAsync(buffer, CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task TruncatedPayloadFails()
    {
        using var buffer = new MemoryStream([8, 0, 0, 0, 1, 2]);
        await Assert.ThrowsAsync<EndOfStreamException>(() => Protocol.ReadAsync(buffer, CancellationToken.None).AsTask());
    }
}
