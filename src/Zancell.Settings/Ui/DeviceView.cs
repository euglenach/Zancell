using SkiaSharp;
using Zancell.Core;
using Zancell.Core.Localization;
using Zancell.Windows;

namespace Zancell.Settings.Ui;

internal sealed partial class SettingsView
{
    private IndicatorStrip? _strip;
    private Indicator[] _previewRows = [];
    private uint _previewDpi;
    private bool _previewLight;
    private string? _previewLanguage;

    private void Details(float x, float width)
    {
        float left = x + 26, right = x + width - 26, available = right - left;
        float start = 0;
        if (_list == 0)
        {
            Button("back", R(left, 10, 34, 30), T[nameof(Strings.Back)], () =>
            {
                _details = false;
                RequestFrame?.Invoke();
            }, Glyph.Left);
            start = 36;
        }
        if (_active is not { } active)
        {
            _p.Icon(Glyph.Devices, x + width / 2, _bottom / 2 - 38, 40, C.Muted);
            _p.Text(model.Online ? T[nameof(Strings.EmptyHint)] : T[nameof(Strings.Connecting)],
                left, _bottom / 2 + 14, available, C.Muted, 14, false, SKTextAlign.Center);
            return;
        }

        var d = active.Device;
        string level = T.Percent(d.Percent);
        float levelWidth = _p.Measure(level, 40, true) + 4;
        float gap = d.Charging == true ? 36 : 14;
        _p.Text(Label(active), left, start + 37, available - levelWidth - gap, C.Ink, 20, true);
        _p.Dot(left + 4, start + 66, 3.8f, d.Connection == LinkState.Connected ? C.Positive : C.Muted);
        _p.Text(Pair(Link(active), T.Status(active)), left + 16, start + 65, available - levelWidth - gap - 16,
            d.Stale || active.Low ? C.Warning : C.Muted, 13);
        _p.Text(level, right - levelWidth, start + 48, levelWidth, LevelColor(active), 40, true, SKTextAlign.Right);
        if (d.Charging == true) _p.Icon(Glyph.Charge, right - levelWidth - 10, start + 48, 18, C.Positive);
        if (d.Stale && d.ObservedAt.HasValue)
        {
            _p.Text(T.Format(nameof(Strings.LastSeen), d.ObservedAt.Value.ToLocalTime()), left,
                start + 89, available, C.Muted, 12);
            start += 24;
        }
        Preview(left, start + 96, available);
        float top = start + 191;
        const int rowHeight = 65;
        _scrollMax = Math.Max(0, (int)(top + 6 * rowHeight + 20 - _bottom));
        _scroll = Math.Clamp(_scroll, 0, _scrollMax);
        _p.Clip(R(x + 1, top, width - 2, Math.Max(0, _bottom - top)));
        int firstControl = Controls.Count;
        void Row(string key, int index, Action<float> draw, string? hint = null)
        {
            float y = top + index * rowHeight + rowHeight / 2f - _scroll;
            if (y + rowHeight / 2 < top || y - rowHeight / 2 >= _bottom) return;
            if (index > 0) _p.Line(left, y - rowHeight / 2, right, y - rowHeight / 2, C.Edge);
            _p.Text(T[key], left, y - (hint == null ? 0 : 9), available - 208, C.Ink, 14, true);
            if (hint != null) _p.Text(hint, left, y + 12, available - 125, C.Muted, 12);
            draw(y);
        }
        var opt = active.Options;
        void Edit(DeviceOptions changed, int move = 0) => model.Edit(Draft.Edit(model.Devices, changed, move));
        void Change(Accent color) => Edit(opt with { Color = color });
        bool enabled = model.CanEdit;
        Row(nameof(Strings.Visible), 0, y =>
        {
            var box = R(right - 44, y - 12, 44, 24);
            _p.Box(box, opt.Show ? C.Accent : C.Muted, 12);
            _p.Dot(right - (opt.Show ? 12 : 32), y, 8.5f, opt.Show ? C.Background : C.Surface);
            if (enabled) Add("show", box, Pair(T[nameof(Strings.Visible)], T[opt.Show ? nameof(Strings.On) : nameof(Strings.Off)]),
                () => Edit(opt with { Show = !opt.Show }));
        }, T[nameof(Strings.DisplayHint)]);
        Row(nameof(Strings.DeviceName), 1, y =>
        {
            var field = R(right - 232, y - 18, 190, 36);
            _p.Box(field, C.Field, 7);
            _p.Box(field, Focus == "name" ? C.Accent : C.Edge, 7, 1);
            if (enabled && field.Top >= top && field.Bottom <= _bottom)
            {
                EditingId = d.Id;
                Add("name", R(field.Left + 10, y - 12, field.Width - 20, 24), T[nameof(Strings.DeviceName)], () => { }, true);
            }
            else _p.Text(Label(active), field.Left + 10, y, field.Width - 20, C.Muted);
            Button("reset-name", R(right - 34, y - 17, 34, 34), Pair(T[nameof(Strings.DeviceName)], T[nameof(Strings.Reset)]),
                () => Edit(opt with { Name = null }), Glyph.Undo, enabled && opt.Name != null);
        });
        Row(nameof(Strings.Icon), 2, y =>
        {
            DeviceKind[] choices = [DeviceKind.Headphones, DeviceKind.Mouse, DeviceKind.Keyboard, DeviceKind.Other];
            for (int n = 0; n < choices.Length; n++)
            {
                var kind = choices[n];
                Button("icon-" + n, R(right - 196 + n * 40, y - 17, 34, 34), T.Kind(kind),
                    () => Edit(opt with { Icon = kind }), Icon(kind), enabled, active.Icon == kind);
            }
            Button("reset-icon", R(right - 34, y - 17, 34, 34), Pair(T[nameof(Strings.Icon)], T[nameof(Strings.Reset)]),
                () => Edit(opt with { Icon = null }), Glyph.Undo, enabled && opt.Icon.HasValue);
        });
        Row(nameof(Strings.Color), 3, y =>
        {
            string[] names = [nameof(Strings.SystemColor), nameof(Strings.Blue), nameof(Strings.Mint),
                nameof(Strings.Amber), nameof(Strings.Pink), nameof(Strings.Purple)];
            for (int n = 0; n < names.Length; n++)
            {
                var color = (Accent)n;
                var box = R(right - (names.Length - n) * 34, y - 16, 32, 32);
                string key = "color-" + n;
                _p.Dot(box.MidX, y, Hover == key ? 12 : 10, Palette.Swatch(color, IsLight));
                if (opt.Color == color)
                {
                    _p.Dot(box.MidX, y, 14, C.Muted, 1.5f);
                    _p.Icon(Glyph.Check, box.MidX, y, 14, C.Surface);
                }
                if (enabled) Add(key, box, opt.Color == color ? Pair(T[names[n]], T[nameof(Strings.Selected)])
                    : T[names[n]], () => Change(color));
            }
        });
        Row(nameof(Strings.Threshold), 4, y =>
        {
            Button("lower", R(right - 142, y - 16, 32, 32), T[nameof(Strings.Decrease)],
                () => Edit(opt with { Threshold = opt.Threshold - 1 }), Glyph.Minus, enabled && opt.Threshold > 0);
            _p.Text(T.Percent(opt.Threshold), right - 110, y, 78, C.Ink, 14, true, SKTextAlign.Center);
            Button("higher", R(right - 32, y - 16, 32, 32), T[nameof(Strings.Increase)],
                () => Edit(opt with { Threshold = opt.Threshold + 1 }), Glyph.Plus, enabled && opt.Threshold < 100);
        }, T[nameof(Strings.LowHint)]);
        Row(nameof(Strings.Order), 5, y =>
        {
            Button("left", R(right - 80, y - 17, 36, 34), T[nameof(Strings.MoveLeft)],
                () => Edit(opt, -1), Glyph.Left, enabled && active != _items[0]);
            Button("right", R(right - 36, y - 17, 36, 34), T[nameof(Strings.MoveRight)],
                () => Edit(opt, 1), Glyph.Right, enabled && active != _items[^1]);
        });
        _p.Restore();
        for (int i = Controls.Count - 1; i >= firstControl; i--)
        {
            var box = Controls[i].Bounds;
            box.Top = Math.Max(box.Top, top);
            box.Bottom = Math.Min(box.Bottom, _bottom);
            if (box.Height < 5) Controls.RemoveAt(i);
            else Controls[i] = Controls[i] with { Bounds = box };
        }
        Scrollbar(right + 17, top, _bottom - top - 10, _scroll, _scrollMax);
    }

    private void Preview(float x, float y, float width)
    {
        bool light = TaskbarLight;
        var rows = Indicator.Arrange(model.Devices, Draft, true).Take(12).ToArray();
        if (!_previewRows.AsSpan().SequenceEqual(rows) || _previewLight != light || _previewDpi != _dpi ||
            _previewLanguage != T.Language)
        {
            _previewRows = rows;
            _previewLight = light;
            _previewLanguage = T.Language;
            _previewDpi = _dpi;
            _strip?.Dispose();
            _strip = rows.Length > 0 ? new(rows, T, _dpi, light) : null;
        }
        _p.Box(x, y, width, 76, C.Background, 10);
        _p.Box(x, y, width, 76, C.Edge, 10, 1);
        _p.Text(T[nameof(Strings.Preview)], x + 16, y + 26, width * .50f, C.Ink, 13, true);
        _p.Text(T[model.InTray || _strip == null ? nameof(Strings.Tray) : nameof(Strings.Taskbar)],
            x + 16, y + 49, width * .4f, C.Muted, 12);
        if (_strip == null)
        {
            _p.Text(T[nameof(Strings.Hidden)], x + width * .55f, y + 38, width * .45f - 18,
                C.Muted, 13, false, SKTextAlign.Right);
            return;
        }
        float imageWidth = _strip.Image.Width * 96f / _dpi;
        float imageHeight = _strip.Image.Height * 96f / _dpi;
        float space = width * .48f - 18, end = x + width - 18;
        bool clipped = imageWidth > space;
        if (clipped)
        {
            space -= 60; end -= 30;
            int max = Math.Max(0, (int)Math.Ceiling(imageWidth - space));
            _previewScroll = Math.Clamp(_previewScroll, 0, max);
            Button("preview-prev", R(end - space - 30, y + 24, 26, 28), T[nameof(Strings.Prev)], () =>
                { _previewScroll -= 70; RequestFrame?.Invoke(); }, Glyph.Left, _previewScroll > 0);
            Button("preview-next", R(end + 4, y + 24, 26, 28), T[nameof(Strings.Next)], () =>
                { _previewScroll += 70; RequestFrame?.Invoke(); }, Glyph.Right, _previewScroll < max);
        }
        if (light != IsLight)
        {
            float chipWidth = Math.Min(space, imageWidth) + 16;
            _p.Box(end - chipWidth + 8, y + 16, chipWidth, 44, light ? new SKColor(0xf3, 0xf4, 0xf6) :
                new SKColor(0x15, 0x16, 0x19), 8);
        }
        _p.Clip(R(end - space, y, space, 76));
        _p.Preview(_strip.Image, R(clipped ? end - space - _previewScroll : end - imageWidth,
            y + (76 - imageHeight) / 2, imageWidth, imageHeight));
        _p.Restore();
    }

    public void Dispose() { _strip?.Dispose(); _p.Dispose(); }
}
