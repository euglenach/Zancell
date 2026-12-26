using SkiaSharp;
using Zancell.Core;
using Zancell.Core.Localization;
using Zancell.Settings.Ui;
using Zancell.Windows;
using static Zancell.Windows.Native;

namespace Zancell.Settings;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--verify-release", var version]) return AppBuild.Version == version ? 0 : 2;
            if (args is ["--verify"])
            {
                using var surface = new Frame(740, 550);
                using var view = new SettingsView(Sample("ja"));
                view.Draw(surface.Canvas, 740, 550, 96, Palette.Create(false, false), false);
                surface.Flush();
                SmokeCheck.Verify(true);
                return 0;
            }
            if (args is ["--render", var path, var culture, var mode, var dpi, var width, var height])
                return Render(path, culture, mode, uint.Parse(dpi), int.Parse(width), int.Parse(height));
            if (args is ["--test-pipe", var id] && Guid.TryParseExact(id, "N", out _))
                return PipeCheck(id).GetAwaiter().GetResult();

            bool demo = args.Contains("--demo");
            bool benchmark = args.Contains("--benchmark");
            string pipeName = LocalPipe.Name(demo) + (benchmark ? WindowMetrics.PipeSuffix : "");
            using var single = new Mutex(true, "Local\\Zancell.Settings." + pipeName, out bool created);
            if (!created)
            {
                if (benchmark) return 3;
                var existing = FindWindowW(demo ? "Zancell.Preview.Settings" : "Zancell.Settings", null);
                if (existing != 0) { ShowWindow(existing, 9); SetForegroundWindow(existing); }
                return 0;
            }
            using var stop = new CancellationTokenSource();
            SettingsModel model = new();
            using var window = new SettingsWindow(model, demo, benchmark);
            var client = new SettingsClient(model, window, pipeName);
            var link = Task.Run(() => client.RunAsync(stop.Token));
            window.Show();
            int result = window.Run();
            stop.Cancel();
            try { link.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
            return result;
        }
        catch (Exception e)
        {
            Diagnostics.Fault(e);
            if (args.Length == 0)
            {
                var text = new LocalizationService();
                MessageBoxW(0, text[nameof(Strings.Unexpected)], text[nameof(Strings.AppName)], 0x10);
            }
            return 1;
        }
    }

    private static SettingsModel Sample(string language)
    {
        var model = new SettingsModel();
        model.Receive(new(MessageType.Snapshot)
        {
            Settings = new AppSettings { Language = language }, Language = language, Demo = true,
            Devices = [new("a", "", DeviceKind.Headphones, Transport.Bluetooth, LinkState.Connected, 30),
                new("b", "", DeviceKind.Mouse, Transport.Receiver, LinkState.Connected, 93)]
        });
        return model;
    }

    private static int Render(string path, string language, string mode, uint dpi, int w, int h)
    {
        bool light = mode == "light";
        using var frame = new Frame(Px(w, dpi), Px(h, dpi));
        using var view = new SettingsView(Sample(language)) { TaskbarLight = light };
        view.Draw(frame.Canvas, frame.Bitmap.Width, frame.Bitmap.Height, dpi, Palette.Create(light, false), light);
        frame.Save(path);
        return 0;
    }

    private static async Task<int> PipeCheck(string id)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = limit.Token;
        long revision = -1;
        foreach (string choice in new[] { "ja", "en", "system" })
        {
            using var pipe = LocalPipe.Client(LocalPipe.Name(true) + "." + id);
            await pipe.ConnectAsync(2500, token);
            if (!LocalPipe.IsLocalServer(pipe)) return 2;
            await Protocol.WriteAsync(pipe, Message.Hello, token);
            var snap = await Protocol.ReadAsync(pipe, token);
            if (snap.Type != MessageType.Snapshot || !snap.Demo || snap.Settings == null ||
                (revision >= 0 && revision != snap.Revision)) return 3;
            if (revision == -1)
            {
                // Reject stale and malformed changes without advancing the saved revision.
                foreach (Problem expected in new[] { Problem.Conflict, Problem.Invalid })
                {
                    await Protocol.WriteAsync(pipe, new(MessageType.UpdateSettings)
                    {
                        RequestId = 2, Revision = expected == Problem.Conflict ? snap.Revision + 1 : snap.Revision,
                        Settings = snap.Settings with { Language = expected == Problem.Invalid ? "xx" : "en" }
                    }, token);
                    var rejected = await Protocol.ReadAsync(pipe, token);
                    if (rejected.Type != MessageType.Error || rejected.Error != expected || rejected.RequestId != 2 ||
                        rejected.Revision != snap.Revision || rejected.Settings?.SameValues(snap.Settings) != true)
                        return 5;
                }
            }
            await Protocol.WriteAsync(pipe, new(MessageType.UpdateSettings)
            {
                RequestId = 1, Revision = snap.Revision, Settings = snap.Settings with { Language = choice }
            }, token);
            Message response;
            do response = await Protocol.ReadAsync(pipe, token); while (response.Type == MessageType.DevicesChanged);
            if (response.Type != MessageType.SettingsChanged || response.Settings?.Language != choice ||
                response.Revision != snap.Revision + 1 || (choice != "system" && response.Language != choice)) return 4;
            revision = response.Revision;
        }
        return 0;
    }
}
