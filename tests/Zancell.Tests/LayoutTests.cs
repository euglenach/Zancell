using System.Globalization;
using Zancell.Agent;
using Zancell.Core;
using Zancell.Settings;
using Zancell.Settings.Ui;
using Zancell.Windows;

namespace Zancell.Tests;

public sealed class LayoutTests
{
    public static TheoryData<string, bool, uint> Modes
    {
        get
        {
            var modes = new TheoryData<string, bool, uint>();
            foreach (string language in new[] { "en", "ja" })
            foreach (bool light in new[] { true, false })
            foreach (uint dpi in new uint[] { 96, 144, 192 })
                modes.Add(language, light, dpi);
            return modes;
        }
    }

    private static readonly Device[] Examples =
    [
        new("a", "ワイヤレス・ヘッドホン Wireless Headphones 0123456789", DeviceKind.Headphones,
            Transport.Bluetooth, LinkState.Connected, 0),
        new("b", "Mouse", DeviceKind.Mouse, Transport.Wired, LinkState.Connected, 100, true),
        new("c", "Mouse", DeviceKind.Mouse, Transport.Receiver, LinkState.Unknown, 20, null, DateTimeOffset.UnixEpoch, true),
        new("d", "Keyboard", DeviceKind.Keyboard, Transport.Bluetooth, LinkState.Disconnected),
        new("e", "イヤホン", DeviceKind.Headphones, Transport.Bluetooth, LinkState.Connected, null)
    ];

    [Theory]
    [InlineData("en")]
    [InlineData("ja")]
    public void SwitchingToCableKeepsTheSelectedMouseAndUpdatesItsChargingStatus(string language)
    {
        var model = new SettingsModel();
        using var view = new SettingsView(model);
        model.DeviceRequested = view.OpenDevice;
        var charging = Examples[1] with { Percent = 33 };
        var wireless = charging with { Transport = Transport.Receiver, Charging = false };
        model.Receive(new(MessageType.Snapshot)
        {
            Settings = new() { Language = language }, Language = language,
            Devices = [wireless], DeviceId = wireless.Id
        });
        using var frame = new Frame(1040, 694);
        string Render()
        {
            view.Draw(frame.Canvas, 1040, 694, 96, Palette.Create(false, false), false);
            frame.Flush();
            Assert.Equal(wireless.Id, view.EditingId);
            return Assert.Single(view.Controls, c => c.Key == "select-" + wireless.Id).Title;
        }

        string before = Render();
        model.Receive(new(MessageType.DevicesChanged) { Devices = [charging] });
        string during = Render();
        Assert.Contains(model.Text[nameof(Core.Localization.Strings.Charging)], during);
        Assert.Contains(model.Text.Percent(33), during);
        Assert.NotEqual(before, during);
        model.Receive(new(MessageType.DevicesChanged) { Devices = [wireless] });
        Assert.Equal(before, Render());
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void TaskbarSelectionOpensDetailsAndRevealsTheRowWhenTheListIsVisible(string language, bool light, uint dpi)
    {
        var model = new SettingsModel();
        using var view = new SettingsView(model);
        model.DeviceRequested = view.OpenDevice;
        var devices = Enumerable.Range(0, 12).Select(i => Examples[1] with { Id = $"mouse-{i}" }).ToArray();
        model.Receive(new(MessageType.Snapshot)
        {
            Settings = new() { Language = language }, Language = language, Devices = devices, DeviceId = "mouse-11"
        });

        void Render(int width)
        {
            using var frame = new Frame(Native.Px(width, dpi), Native.Px(430, dpi));
            view.Draw(frame.Canvas, frame.Bitmap.Width, frame.Bitmap.Height, dpi, Palette.Create(light, false), light);
            frame.Flush();
        }

        Render(570);
        Assert.Equal("mouse-11", view.EditingId);
        Assert.Single(view.Controls, c => c.Key == "back").Invoke();
        Render(570);
        Assert.Equal(66f, Assert.Single(view.Controls, c => c.Key == "select-mouse-11").Bounds.Height);
        Assert.Single(view.Controls, c => c.Key == "nav-3").Invoke();
        Render(1040);
        Assert.Null(view.EditingId);
        model.Receive(new(MessageType.OpenDevice) { DeviceId = "mouse-0" });
        Render(1040);
        Assert.Equal("mouse-0", view.EditingId);
        Assert.Equal(66f, Assert.Single(view.Controls, c => c.Key == "select-mouse-0").Bounds.Height);
        Assert.True(view.Scroll(1000, 500));
        model.Receive(new(MessageType.OpenDevice) { DeviceId = "mouse-11" });
        Render(1040);
        Assert.Equal("mouse-11", view.EditingId);
        Assert.Equal(66f, Assert.Single(view.Controls, c => c.Key == "select-mouse-11").Bounds.Height);
        Assert.False(model.Waiting);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void SettingsControlsStayInBoundsAndDoNotOverlap(string language, bool light, uint dpi)
    {
        var model = new SettingsModel();
        var snapshot = new Message(MessageType.Snapshot)
        {
            Settings = new() { Language = language }, Language = language, Devices = Examples
        };
        model.Receive(snapshot);
        using var view = new SettingsView(model) { TaskbarLight = !light };
        var colors = Palette.Create(light, false);

        foreach ((int w, int h) in new[] { (1040, 652), (880, 570), (570, 430) })
        {
            using var frame = new Frame(Native.Px(w, dpi), Native.Px(h, dpi));
            void Render()
            {
                view.Draw(frame.Canvas, frame.Bitmap.Width, frame.Bitmap.Height, dpi, colors, light);
                frame.Flush();
                Assert.NotEmpty(view.Controls);
                var seen = new HashSet<string>();
                for (int i = 0; i < view.Controls.Count; ++i)
                {
                    var c = view.Controls[i];
                    var b = c.Bounds;
                    Assert.True(seen.Add(c.Key), c.Key);
                    Assert.False(string.IsNullOrWhiteSpace(c.Title));
                    Assert.True(b.Left >= 0 && b.Top >= 0 && b.Width > 0 && b.Height > 0 &&
                        b.Right <= w && b.Bottom <= h, $"{c.Key} in {w}x{h}: {b}");
                    for (int j = 0; j < i; ++j)
                        Assert.False(b.IntersectsWith(view.Controls[j].Bounds),
                            $"{c.Key} overlaps {view.Controls[j].Key} at {w}x{h}");
                }
            }
            void Choose(string key)
            {
                Assert.Single(view.Controls, x => x.Key == key).Invoke();
                Render();
            }
            Render();
            Choose("nav-0");
            Choose("select-a");
            Assert.True(Assert.Single(view.Controls, c => c.Key == "show").Checked);
            view.Scroll(w - 1, 1000);
            Render();
            Assert.Contains(view.Controls, c => c.Key == "right");
            Choose("nav-1");
            Choose("nav-3");
            Assert.Equal(["nav-3", "nav-0", "nav-1"],
                view.Controls.Where(c => c.Key.StartsWith("nav-", StringComparison.Ordinal)).Select(c => c.Key));
            Assert.True(Assert.Single(view.Controls, c => c.Key == "show-taskbar").Checked);
            Assert.Contains(view.Controls, c => c.Key == "lang-0");
            Assert.Equal(model.Text[nameof(Core.Localization.Strings.CheckNow)],
                Assert.Single(view.Controls, c => c.Key == "updates").Title);
            model.Receive(snapshot with { Devices = [], InTray = true });
            Render();
            Assert.True(Assert.Single(view.Controls, c => c.Key == "show-taskbar").Checked);
            model.Disconnected();
            Render();
            Assert.DoesNotContain(view.Controls, c => c.Key == "show-taskbar");
            Assert.DoesNotContain(view.Controls, c => c.Key.StartsWith("lang-", StringComparison.Ordinal));
            model.Receive(snapshot with { ReadOnly = true });
            Render();
            Assert.DoesNotContain(view.Controls, c => c.Key == "show-taskbar");
            model.Receive(snapshot);
            Render();
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void TaskbarTogglePreservesDeviceChoicesAndIgnoresTemporaryRetreat(string language, bool light, uint dpi)
    {
        var sent = new List<Message>();
        var model = new SettingsModel { Send = sent.Add };
        var off = new AppSettings
        {
            Language = language, Theme = Theme.Dark, Placement = Placement.Tray,
            Devices = [new("a") { Show = false }, new("b") { Color = Accent.Mint }]
        };
        var on = off with { Placement = Placement.Automatic };
        model.Receive(new(MessageType.Snapshot)
        {
            Settings = off, Language = language, Devices = Examples, InTray = true
        });
        using var view = new SettingsView(model);
        using var frame = new Frame(Native.Px(570, dpi), Native.Px(430, dpi));
        void Render()
        {
            view.Draw(frame.Canvas, frame.Bitmap.Width, frame.Bitmap.Height, dpi, Palette.Create(light, false), light);
            frame.Flush();
        }
        Control Find(string key) => Assert.Single(view.Controls, c => c.Key == key);
        Render();
        Find("nav-3").Invoke();
        Render();
        Assert.False(Find("show-taskbar").Checked);
        Find("show-taskbar").Invoke();
        var first = Assert.Single(sent);
        Assert.Equal(MessageType.UpdateSettings, first.Type);
        Assert.True(on.SameValues(first.Settings!));
        model.Receive(first with { Type = MessageType.SettingsChanged, Revision = 1, Language = language });
        model.Receive(new(MessageType.DevicesChanged) { InTray = true });
        Render();
        Assert.True(Find("show-taskbar").Checked);

        Find("show-taskbar").Invoke();
        Assert.True(off.SameValues(sent[1].Settings!));
        model.Receive(sent[1] with
        {
            Type = MessageType.Error, Error = Problem.SaveFailed, Settings = on, Language = language, InTray = true
        });
        Render();
        Assert.True(Find("show-taskbar").Checked);
        Assert.True(Find("updates").Bounds.Bottom < Find("retry").Bounds.Top);
        Find("retry").Invoke();
        Assert.True(off.SameValues(sent[2].Settings!));
        model.Receive(sent[2] with { Type = MessageType.SettingsChanged, Revision = 2, Language = language, InTray = true });
        Render();
        Assert.False(Find("show-taskbar").Checked);
        Assert.DoesNotContain(view.Controls, c => c.Key == "retry");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AppIconFramesWorkForBothWindowsAndSkia(bool light)
    {
        foreach (int size in new[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 })
        {
            using var icon = new AppIcon(light, size);
            Assert.NotEqual(0, icon.Handle);
            using var bitmap = SkiaSharp.SKBitmap.Decode(AppIcon.ReadPng(light, size));
            Assert.Equal(size, bitmap.Width);
            Assert.Equal(size, bitmap.Height);
            Assert.Equal(0, bitmap.GetPixel(0, 0).Alpha);
        }
        Assert.Equal(AppIcon.ReadPng(light, 32), AppIcon.ReadPng(light, 28));
        Assert.NotEqual(AppIcon.ReadPng(!light, 16), AppIcon.ReadPng(light, 16));
    }

    [Fact]
    public void ResizingSettingsDoesNotEraseOwnerDrawnButtonsBeforePainting()
    {
        var model = new SettingsModel();
        model.Receive(new(MessageType.Snapshot)
        {
            Settings = new() { Theme = Theme.Dark }, Language = "en", Devices = Examples
        });
        using var window = new SettingsWindow(model, demo: true, benchmark: true);
        window.Show();
        uint dpi = Native.GetDpiForWindow(window.Handle);
        nint button = Native.FindWindowExW(window.Handle, 0, "BUTTON", model.Text[nameof(Core.Localization.Strings.General)]);
        Assert.NotEqual(0, button);
        Assert.NotEqual(0, Native.GetClientRect(button, out var wide));
        Assert.NotEqual(0, Native.SetWindowPos(window.Handle, 0, WindowMetrics.OffscreenX, 100,
            Native.Px(720, dpi), Native.Px(540, dpi), Native.NoFocus | Native.NoZOrder));
        // Simulate the synchronous paint in the sizing loop, before posted messages run.
        Native.SendMessageW(window.Handle, 0x0f);
        Assert.NotEqual(0, Native.GetClientRect(button, out var bounds));
        Assert.True(bounds.Width < wide.Width);
        using var pixels = new Dib(bounds.Width, bounds.Height);
        const uint previous = 0xff123456;
        pixels.Buffer.Fill(previous);

        // Windows can erase a child in a separate pass before WM_DRAWITEM during a resize.
        Native.SendMessageW(button, 0x14, (nuint)pixels.Dc); // WM_ERASEBKGND
        Native.GdiFlush();
        Assert.False(pixels.Buffer.ContainsAnyExcept(previous));
        Native.SendMessageW(button, 0x318, (nuint)pixels.Dc, 4); // WM_PRINTCLIENT, PRF_CLIENT
        Native.GdiFlush();
        Assert.False(pixels.Buffer.Contains(previous));
        Assert.True(pixels.Buffer.ContainsAnyExcept(pixels.Buffer[0]));
    }

    [Fact]
    public void SwitchingLanguagesRepeatedlyRestoresIdenticalPixelsAndSelection()
    {
        var model = new SettingsModel { SelectedId = "c" };
        using var view = new SettingsView(model);
        using var frame = new Frame(1040, 650);
        var palette = Palette.Create(false, false);
        var options = new DeviceOptions("c") { Name = "同名のマウス C" };
        uint[]? english = null, japanese = null;
        for (int i = 0; i <= 100; ++i)
        {
            string lang = i % 2 == 0 ? "en" : "ja";
            model.Receive(new(MessageType.Snapshot)
            {
                Settings = new() { Language = lang, Devices = [options] },
                Revision = i, Devices = Examples, Language = lang
            });
            view.Draw(frame.Canvas, 1040, 650, 96, palette, false);
            frame.Flush();
            Assert.Equal("c", model.SelectedId);
            Assert.Contains(view.Controls, c => c.Key == "select-c" && c.Title.Contains(options.Name));
            var actual = frame.Bitmap.Buffer;
            if (i == 0) english = actual.ToArray();
            else if (i == 1)
            {
                japanese = actual.ToArray();
                Assert.False(actual.SequenceEqual(english));
            }
            else Assert.True(actual.SequenceEqual(lang == "ja" ? japanese : english));
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ja")]
    public void MovingBetweenScalesRechecksTheExactSpaceNeededForTwoDevices(string language)
    {
        var text = new Core.Localization.LocalizationService(CultureInfo.GetCultureInfo(language));
        var rows = Indicator.Arrange(Examples[..2], new(), true);
        // Recreate only the geometry. Do not modify the desktop or its DPI.
        (uint Dpi, int Left, int Top, int Width)[] bars =
            [(96, 0, 1032, 1920), (144, -2560, 1368, 2560), (192, 0, -96, 3840), (96, 0, 1032, 1920)];
        Point? initial = null;
        foreach (var (dpi, x, y, width) in bars)
        {
            using var strip = new IndicatorStrip(rows, text, dpi, false);
            int w = strip.Image.Width, h = strip.Image.Height, margin = Native.Px(6, dpi);
            var bounds = new Rect(x, y, x + width, y + Native.Px(48, dpi));
            int tray = bounds.Right - Native.Px(200, dpi);
            int edge = tray - w - 2 * margin;
            var area = new TaskbarArea(1, bounds, dpi, [new(x, y, edge, bounds.Bottom)], tray);
            var origin = area.Place(w, h);
            Assert.True(origin.HasValue);
            Assert.Equal(edge + margin, origin.Value.X);
            Assert.Equal(y + (bounds.Height - h) / 2, origin.Value.Y);
            Assert.Equal(tray - margin, origin.Value.X + strip.HitAreas[^1].Right);
            Assert.Null((area with { TrayLeft = tray - 1 }).Place(w, h));
            if (dpi == 96)
            {
                if (initial.HasValue) Assert.Equal(initial, origin);
                else initial = origin;
            }
        }
    }

    [Theory]
    [InlineData("Auto", true)]
    [InlineData("Child", true)]
    [InlineData("Overlay", false)]
    public void TaskbarClickMustStartAndEndOnTheSameDeviceEvenAcrossRepaints(string mode, bool child)
    {
        var bar = Native.CreateWindowExW(Native.ToolWindow | Native.NoActivate, "STATIC", null, Native.Popup,
            WindowMetrics.OffscreenX, 0, 1600, 160, 0, 0, Native.Instance, 0);
        Assert.NotEqual(0, bar);
        try
        {
            Native.ShowWindow(bar, 4);
            Assert.NotEqual(0, Native.GetWindowRect(bar, out var b));
            var area = new TaskbarArea(bar, b, Native.GetDpiForWindow(bar),
                [new(b.Left, b.Top, b.Left + 100, b.Bottom)], b.Right - 100);
            var text = new Core.Localization.LocalizationService();
            var rows = Indicator.Arrange(Examples[..2], new(), true);
            List<string> opened = [];
            int menus = 0;
            using var window = new IndicatorWindow(Enum.Parse<TaskbarMode>(mode), _ => menus++, opened.Add);
            Assert.True(window.Present(area, rows, text, false));
            Assert.Equal(child, window.ChildMode);
            Assert.Equal(child ? bar : 0, Native.GetParent(window.Handle));
            nint icon = (Native.Px(13, area.Dpi) << 16) | Native.Px(8, area.Dpi);
            nint number = (Native.Px(13, area.Dpi) << 16) | Native.Px(26, area.Dpi);
            int paints = window.PaintCount;
            Native.SendMessageW(window.Handle, 0x200, 0, icon);
            Native.SendMessageW(window.Handle, 0x200, 0, number);
            Assert.Equal(paints + 1, window.PaintCount);
            Native.SendMessageW(window.Handle, 0x2a3);
            Native.SendMessageW(window.Handle, 0x2a3);
            Assert.Equal(paints + 2, window.PaintCount);
            Assert.Empty(opened);
            Native.SendMessageW(window.Handle, 0x201, 1, icon);
            Assert.True(window.Present(area, [rows[1], rows[0]], text, false));
            Native.SendMessageW(window.Handle, 0x202, 0, number);
            Assert.Empty(opened);
            Native.SendMessageW(window.Handle, 0x201, 1, icon);
            Native.SendMessageW(window.Handle, 0x202, 0, number);
            Assert.Equal(rows[1].Device.Id, Assert.Single(opened));
            Assert.Equal(0, menus);
            // Windows only exposes the cursor on the input desktop.
            if (Native.GetCursorPos(out _) != 0)
            {
                Native.SendMessageW(window.Handle, 0x205, 0, number);
                Assert.Equal(1, menus);
                Assert.Single(opened);
            }
        }
        finally { Native.DestroyWindow(bar); }
    }

    [Fact]
    public void ScreenSizedShellFlyoutDoesNotCountAsAFullScreenApplication()
    {
        // Use hidden windows owned by the test process. No active desktop changes.
        static nint Window(uint style) => Native.CreateWindowExW(style | Native.NoActivate, "STATIC", null, Native.Popup,
            0, 0, Native.GetSystemMetrics(0), Native.GetSystemMetrics(1), 0, 0, Native.Instance, 0);
        nint bar = Window(Native.ToolWindow), menu = Window(Native.ToolWindow), app = Window(0);
        try
        {
            Assert.NotEqual(0, bar);
            Assert.NotEqual(0, menu);
            Assert.NotEqual(0, app);
            using var events = new ShellEvents();
            events.Start(bar, bar, false);
            Assert.False(ShellEvents.IsFullScreen(bar));
            Assert.False(ShellEvents.IsFullScreen(menu));
            Assert.True(ShellEvents.IsFullScreen(app));
        }
        finally
        {
            Native.DestroyWindow(app);
            Native.DestroyWindow(menu);
            Native.DestroyWindow(bar);
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void HoverOnlyShadesOneDeviceAndRestoresExactPixels(string language, bool light, uint dpi)
    {
        var text = new Core.Localization.LocalizationService(CultureInfo.GetCultureInfo(language));
        var rows = Indicator.Arrange(Examples, new(), true);
        using var strip = new IndicatorStrip(rows, text, dpi, light);
        var normal = strip.Image.Buffer.ToArray();
        int width = strip.Image.Width;
        for (int i = 0; i < rows.Length; i++)
        {
            var cell = strip.HitAreas[i];
            int y = cell.Height / 2;
            Assert.Equal(i, strip.HitTest(cell.Left, y));
            Assert.Equal(i, strip.HitTest(cell.Right - 1, y));
            Assert.Equal(-1, strip.HitTest(cell.Right, y));
            Assert.True(strip.SetHover(i));
            Assert.False(strip.SetHover(i));
            var pixels = strip.Image.Buffer;
            uint gray = pixels[y * width + cell.Left + 1];
            Assert.InRange(gray >> 24, 2u, 254u);
            Assert.Equal(gray & 255, gray >> 8 & 255);
            Assert.Equal(gray & 255, gray >> 16 & 255);
            Assert.Equal(normal[cell.Left], pixels[cell.Left]); // Rounded corner
            for (int p = 0; p < pixels.Length; p++)
            {
                if (!cell.Contains(p % width, p / width) || normal[p] >> 24 == 255)
                    Assert.Equal(normal[p], pixels[p]);
            }
        }
        Assert.True(strip.SetHover(-1));
        Assert.True(strip.Image.Buffer.SequenceEqual(normal));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void VisibleGroupsHavePixelsAndTheirGapsAreTransparent(string language, bool light, uint dpi)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(language == "ja" ? "de-DE" : "ja-JP");
        var text = new Core.Localization.LocalizationService(CultureInfo.GetCultureInfo(language));
        var rows = Indicator.Arrange(Examples, new(), true);
        Assert.Equal(4, rows.Length);
        using var strip = new IndicatorStrip(rows, text, dpi, light);
        var dib = strip.Image;
        Assert.Equal(Native.Px(26, dpi), dib.Height);
        int edge = 0;
        foreach (var hit in strip.HitAreas)
        {
            Assert.True(hit.Left >= edge && hit.Right <= dib.Width && hit.Width > 0);
            int ink = 0;
            for (int y = 0; y < dib.Height; ++y)
            {
                var line = dib.Buffer.Slice(y * dib.Width, dib.Width);
                for (int x = edge; x < hit.Left; ++x) Assert.Equal(0u, line[x]);
                for (int x = hit.Left; x < hit.Right; ++x)
                {
                    uint alpha = line[x] >> 24;
                    Assert.True(alpha > 0);
                    if (alpha > 100) ink++;
                }
            }
            Assert.True(ink > 10);
            edge = hit.Right;
        }
        Assert.Equal(dib.Width, edge);
    }
}
