using System.Globalization;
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
        new("b", "Mouse", DeviceKind.Mouse, Transport.Receiver, LinkState.Connected, 100, true),
        new("c", "Mouse", DeviceKind.Mouse, Transport.Receiver, LinkState.Unknown, 20, null, DateTimeOffset.UnixEpoch, true),
        new("d", "Keyboard", DeviceKind.Keyboard, Transport.Bluetooth, LinkState.Disconnected),
        new("e", "イヤホン", DeviceKind.Headphones, Transport.Bluetooth, LinkState.Connected, null)
    ];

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
            Assert.Contains(view.Controls, c => c.Key == "show");
            view.Scroll(w - 1, 1000);
            Render();
            Assert.Contains(view.Controls, c => c.Key == "right");
            Choose("nav-1");
            Choose("nav-2");
            Choose("nav-3");
            Assert.Contains(view.Controls, c => c.Key == "lang-0");
            Assert.Equal(model.Text[nameof(Core.Localization.Strings.CheckNow)],
                Assert.Single(view.Controls, c => c.Key == "updates").Title);
            model.Disconnected();
            Render();
            Assert.DoesNotContain(view.Controls, c => c.Key.StartsWith("lang-", StringComparison.Ordinal));
            model.Receive(snapshot);
            Render();
        }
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
