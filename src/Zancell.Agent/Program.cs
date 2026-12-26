using System.Diagnostics;
using Velopack;
using Zancell.Agent.Devices;
using Zancell.Core;
using Zancell.Core.Localization;
using Zancell.Windows;
using static Zancell.Windows.Native;

namespace Zancell.Agent;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        VelopackApp.Build().SetAutoApplyOnStartup(false).Run();
        bool diagnostic = args.Contains("--pipe-host") || args.Contains("--probe") ||
            args.Contains("--probe-receiver") || args.Contains("--verify") || args.Contains("--measure") ||
            args.Contains("--benchmark") || args.Contains("--verify-release");
        try
        {
            if (args is ["--probe", var file]) return Probe(file).GetAwaiter().GetResult();
            if (args is ["--probe-receiver", var log, var seconds] && int.TryParse(seconds, out int duration)
                && duration is >= 2 and <= 600) return ProbeReceiver(log, duration).GetAwaiter().GetResult();
            if (args.Contains("--probe-receiver")) return 2;
            if (args is ["--pipe-host", var id] && Guid.TryParseExact(id, "N", out _))
                return CheckHost(id).GetAwaiter().GetResult();
            if (args is ["--verify"]) { SmokeCheck.Verify(false); return 0; }
            if (args is ["--verify-release", var version, var package, var publicKey])
                return version == AppBuild.Version && package == ReleaseSource.Package &&
                    publicKey == ReleaseSource.PublicKey ? 0 : 2;
            return Run(args);
        }
        catch (Exception e)
        {
            Diagnostics.Fault(e);
            if (!diagnostic)
            {
                var text = new LocalizationService();
                MessageBoxW(0, text[nameof(Strings.Unexpected)], text[nameof(Strings.AppName)], 0x10);
            }
            return 1;
        }
    }

    internal static string Peer(string app)
    {
        string fileName = "Zancell." + app + ".exe";
        string adjacent = Path.Combine(AppContext.BaseDirectory, fileName);
        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported || File.Exists(adjacent)) return adjacent;
        var runtime = new DirectoryInfo(AppContext.BaseDirectory);
        var framework = runtime.Parent;
        var config = framework?.Parent;
        var src = config?.Parent?.Parent?.Parent;
        return src is { Name: "src" } ? Path.Combine(src.FullName, "Zancell." + app, "bin",
            config!.Name, framework!.Name, runtime.Name, fileName) : adjacent;
    }

    private static async Task<int> CheckHost(string id)
    {
        var dir = Directory.CreateTempSubdirectory("Zancell-");
        string path = Path.Combine(dir.FullName, "settings.json");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        try
        {
            var store = new SettingsStore(path);
            var state = new AgentState(store, true);
            state.Changed += () => { if (store.Revision == 3) stop.CancelAfter(500); };
            try { await state.ListenAsync(LocalPipe.Name(true) + "." + id, stop.Token); }
            catch (OperationCanceledException) { }
            var read = new SettingsStore(path);
            read.Load();
            return store.Revision == 3 && !read.ReadOnly && read.Current.Language == "system" ? 0 : 1;
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".bak");
            dir.Delete();
        }
    }

    private static int Run(string[] args)
    {
        bool demo = args.Contains("--demo");
        bool settings = args.Contains("--settings");
        int index = Array.IndexOf(args, "--measure");
        string? log = index >= 0 && index + 2 < args.Length ? args[index + 1] : null;
        int seconds = log != null ? Math.Clamp(int.Parse(args[index + 2]), 2, 1800) : 0;
        var mode = args.Contains("--child") ? TaskbarMode.Child :
            args.Contains("--overlay") ? TaskbarMode.Overlay : TaskbarMode.Auto;

        bool benchmark = args.Contains("--benchmark");
        if (benchmark && log == null) return 2;
        string pipe = LocalPipe.Name(demo) + (benchmark ? WindowMetrics.PipeSuffix : "");
        using var single = new Mutex(true, @"Global\Zancell.Agent." + LocalPipe.UserId + (benchmark ? WindowMetrics.PipeSuffix : demo ? ".demo" : ""), out bool created);
        if (!created)
        {
            nint existing = FindWindowW(demo ? "Zancell.Demo" : "Zancell.Agent", null);
            if (existing != 0 && log == null) PostMessageW(existing, App + 5);
            return log == null ? 0 : 3;
        }
        using var stop = new CancellationTokenSource();
        var timer = Stopwatch.StartNew();
        var trace = log == null ? null : new List<string>();
        void Record(string s)
        {
            if (trace == null) return;
            lock (trace) trace.Add($"{timer.ElapsedMilliseconds}ms {s}");
        }
        string folder = log == null ? Diagnostics.DataFolder : Path.GetDirectoryName(Path.GetFullPath(log))!;
        var store = new SettingsStore(Path.Combine(folder, log != null ? "measure.settings.json" :
            demo ? "demo.settings.json" : "settings.json"),
            log == null ? null : error => Record($"Save attempt failed 0x{error:X8}"));
        var initial = UpdateStatus.Idle;
        Func<CancellationToken, Task<UpdateOffer?>>? check = null;
#if ZANCELL_UPDATE_TEST
        if (demo && benchmark && log != null && ReleaseSource.PublicKey is { } key)
        {
            check = token => new ReleaseManager(new ReleaseSource(key, new UpdateFixture(folder))).CheckAsync(token, args);
#else
        if (!demo && log == null && ReleaseSource.PublicKey is { } key &&
            Velopack.Locators.VelopackLocator.Current.AppId == ReleaseSource.Package)
        {
            check = token => new ReleaseManager(new ReleaseSource(key)).CheckAsync(token);
#endif
            initial = new UpdateJournal(store.FilePath).Recover(AppBuild.Version, () =>
                FileVersionInfo.GetVersionInfo(Peer("Settings")).ProductVersion?.Split('+')[0] ?? "");
        }
        store.Load();
        var state = new AgentState(store, demo);
        state.ConfigureUpdates(check, initial);
#if ZANCELL_UPDATE_TEST
        if (check != null) state.Restarting += new UpdateFixture(folder).PauseForInterruption;
#endif
        var monitor = new DeviceMonitor();
        if (demo)
        {
            state.Update([new("demo-a", "", DeviceKind.Headphones, Transport.Bluetooth,
                LinkState.Connected, 30), new("demo-b", "", DeviceKind.Mouse,
                Transport.Receiver, LinkState.Connected, 93)]);
        }
        using var window = new AgentWindow(state, monitor, demo, mode, trace != null ? Record : null, benchmark);
        var listen = Task.Run(() => state.ListenAsync(pipe, stop.Token));
        var devices = demo ? Task.CompletedTask : Task.Run(() => monitor.RunAsync(state.Update, stop.Token));
        if (initial.Phase is UpdatePhase.Failed or UpdatePhase.Installed) PostMessageW(window.Handle, App + 6);
        else if (settings) PostMessageW(window.Handle, App + 5);
        if (log != null)
        {
            Record($"Agent ready, screen={GetSystemMetrics(0)}x{GetSystemMetrics(1)}, monitors={GetSystemMetrics(80)}");
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(seconds), stop.Token);
                window.Post(() =>
                {
                    using var process = Process.GetCurrentProcess();
                    Record($"checks={window.GeometryChecks} paints={window.PaintCount} shown={window.HasDisplay} skia={GetModuleHandleW("libSkiaSharp.dll") != 0} " +
                        $"cpuMs={process.TotalProcessorTime.TotalMilliseconds:F1} private={process.PrivateMemorySize64} " +
                        $"ws={process.WorkingSet64} handles={process.HandleCount}");
                    PostMessageW(window.Handle, Close);
                });
            });
        }
        int result = window.Run();
        stop.Cancel();
        try { Task.WaitAll([listen, devices], 2500); }
        catch (AggregateException e) { e.Handle(error => error is OperationCanceledException); }
        if (log != null)
        {
            Record("Exit");
            lock (trace!) File.WriteAllLines(log, trace);
        }
        return result;
    }

    private static async Task<int> ProbeReceiver(string path, int seconds)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        using var output = new StreamWriter(path, append: false) { AutoFlush = true };
        var clock = Stopwatch.StartNew();
        var gate = new Lock();
        void Trace(string text)
        {
            lock (gate) output.WriteLine($"{DateTime.UtcNow:HH:mm:ss.fff} {clock.ElapsedMilliseconds}ms {text}");
        }
        void Report(Device[] devices)
        {
            foreach (var row in devices)
                if (row.Transport is Transport.Receiver or Transport.Wired)
                    Trace($"{row.Transport} {row.Connection} percent={row.Percent} stale={row.Stale} charging={row.Charging}");
        }
        try { await new DeviceMonitor().RunAsync(Report, stop.Token, Trace); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Trace("End");
        return 0;
    }

    private static async Task<int> Probe(string path)
    {
        List<string> details = [];
        var devices = BluetoothAudio.Scan();
        using var mouse = new Lightspeed();
        devices.AddRange(await mouse.ScanAsync(CancellationToken.None, details.Add));
        foreach (var d in devices)
            details.Add($"{d.Name} / {d.Transport}: {d.Connection}, {d.Percent}%, charging={d.Charging}, last={d.ObservedAt:O}, stale={d.Stale}");
        var area = await Task.Run(TaskbarArea.Read);
        if (area is TaskbarArea a)
        {
            var rows = Indicator.Arrange(devices.ToArray(), new(), true);
            if (rows.Length > 0)
            {
                using var strip = new IndicatorStrip(rows, new LocalizationService(), a.Dpi, false);
                var point = a.Place(strip.Image.Width, strip.Image.Height);
                details.Add($"UIA {a.Occupied.Length}, DPI {a.Dpi}, available={point != null}, width={strip.Image.Width}, origin={point?.X},{point?.Y}");
            }
        }
        else details.Add("No safe position");
        File.WriteAllLines(path, details);
        return 0;
    }
}
