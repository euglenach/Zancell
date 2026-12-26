using SkiaSharp;
using Zancell.Core;
using Zancell.Core.Localization;
using Zancell.Windows;

namespace Zancell.Settings.Ui;

internal sealed record Control(string Key, SKRect Bounds, string Title, Action Invoke, bool Edit = false,
    bool? Checked = null);

internal sealed partial class SettingsView(SettingsModel model) : IDisposable
{
    private enum Tab { Devices, Appearance, General, Updates }
    // Keep automation IDs stable when a page is removed or reordered.
    private static readonly (Tab Page, Glyph Icon, string Id, string Label)[] Navigation =
    [
        (Tab.Devices, Glyph.Devices, "nav-0", nameof(Strings.Devices)),
        (Tab.Appearance, Glyph.Appearance, "nav-1", nameof(Strings.Appearance)),
        (Tab.General, Glyph.General, "nav-3", nameof(Strings.General))
    ];
    private Tab _page;
    private bool _details, _revealSelection;
    private int _scroll, _listScroll, _previewScroll, _scrollMax, _listMax;
    private uint _dpi;
    private float _sidebar, _list, _bottom;
    private Indicator[] _items = [];
    private Indicator? _active;
    private readonly Painter _p = new();
    private LocalizationService T => model.Text;
    private Palette C => _p.Colors;
    private AppSettings Draft => model.Draft;
    public List<Control> Controls { get; } = [];
    public string? Hover { get; set; }
    public string? Focus { get; set; }
    public string? Pressed { get; set; }
    public string? EditingId { get; private set; }
    public bool IsLight { get; private set; }
    public bool TaskbarLight { get; set; }
    public Action? RequestFrame;

    private static SKRect R(float x, float y, float w, float h) => SKRect.Create(x, y, w, h);
    private static Glyph Icon(DeviceKind kind) => kind switch
    {
        DeviceKind.Headphones => Glyph.Headphones, DeviceKind.Mouse => Glyph.Mouse,
        DeviceKind.Keyboard => Glyph.Keyboard, _ => Glyph.Other
    };
    private string Pair(string a, string b) => T.Format(nameof(Strings.DeviceStatus), a, b);
    private string Link(Indicator item) => T[item.Device.Transport switch
    {
        Transport.Bluetooth => nameof(Strings.Bluetooth),
        Transport.Wired => nameof(Strings.Wired),
        _ => nameof(Strings.Receiver)
    }];
    private string Label(Indicator item) => item.Options.Name ?? (model.Demo ? T.Kind(item.Device.Kind) : item.Device.Name);
    private SKColor LevelColor(Indicator item) => item.Device.Stale ? C.Muted :
        item.Low ? C.Warning : item.Options.Color == Accent.Auto ? C.Ink : Palette.Swatch(item.Options.Color, IsLight);
    private SKColor Feedback(string id, SKColor normal) => id == Pressed ? C.Edge : id == Hover ? C.Hover : normal;

    private void Add(string id, SKRect box, string name, Action action, bool edit = false, bool? isChecked = null)
    {
        Controls.Add(new(id, box, name, action, edit, isChecked));
        if (Focus == id) _p.Box(box, C.Accent, 7, 1.6f);
    }

    private void Toggle(string key, SKRect target, string title, bool on, Action change, float inset = 0)
    {
        float right = target.Right - inset;
        var track = on ? C.Accent : C.Muted;
        _p.Box(right - 44, target.MidY - 12, 44, 24, model.CanEdit ? track : track.WithAlpha(120), 12);
        _p.Dot(right - (on ? 12 : 32), target.MidY, 8.5f, on ? C.Background : C.Surface);
        if (model.CanEdit)
            Add(key, target, Pair(title, T[on ? nameof(Strings.On) : nameof(Strings.Off)]), change, isChecked: on);
    }

    private void Button(string key, SKRect box, string title, Action action, Glyph? glyph = null,
        bool enabled = true, bool selected = false, bool primary = false)
    {
        bool accent = selected || primary;
        _p.Box(box, Feedback(key, accent ? C.Selected : C.Field), 7);
        SKColor color = !enabled ? C.Muted.WithAlpha(120) : accent ? C.Accent : C.Ink;
        if (glyph.HasValue) _p.Icon(glyph.Value, box.MidX, box.MidY, 18, color);
        else _p.Text(title, box.Left + 4, box.MidY, box.Width - 8, color, 13, accent, SKTextAlign.Center);
        if (accent) _p.Box(box, C.Accent, 7, 1.4f);
        if (enabled) Add(key, box, selected ? Pair(title, T[nameof(Strings.Selected)]) : title, action);
    }

    public void Draw(SKCanvas canvas, int width, int height, uint dpi, Palette palette, bool light)
    {
        _dpi = dpi;
        if (_page != Tab.Updates)
        {
            _paragraph = null;
            UpdateDescription = null;
        }
        IsLight = light;
        _p.Begin(canvas, width, height, dpi / 96f, palette);
        Controls.Clear();
        _items = Indicator.Arrange(model.Devices, Draft, false);
        _active = Array.Find(_items, x => x.Device.Id == model.SelectedId) ?? _items.FirstOrDefault();
        model.SelectedId = _active?.Device.Id;
        EditingId = null;
        _sidebar = _p.Width < 880 ? 66 : 184;
        _list = _p.Width - _sidebar >= 696 ? Math.Clamp((_p.Width - _sidebar) * .325f, 236, 302) : 0;
        bool notice = !model.Online || model.Error != Problem.None;
        _bottom = _p.Height - (notice ? 64 : 0);
        Sidebar();
        if (_page == Tab.Devices)
        {
            if (_list > 0 || !_details) DeviceList(_sidebar, _list > 0 ? _list : _p.Width - _sidebar);
            if (_list > 0 || _details) Details(_sidebar + _list, _p.Width - _sidebar - _list);
        }
        else if (_page == Tab.Updates) Updates();
        else Preferences();
        if (notice) Notice();
    }

    private void Sidebar()
    {
        _p.Box(0, 0, _sidebar, _p.Height, C.Background);
        _p.Line(_sidebar, 0, _sidebar, _p.Height, C.Edge);
        _p.Box(17, 21, 32, 32, C.Accent, 10);
        _p.Text(T[nameof(Strings.AppName)][..1], 17, 36, 32, C.Background, 21, true, SKTextAlign.Center);
        bool compact = _sidebar < 100;
        if (!compact) _p.Text(T[nameof(Strings.AppName)], 60, 36, _sidebar - 68, C.Ink, 19, true);

        for (int i = 0; i < Navigation.Length; i++)
        {
            var (tab, icon, key, labelKey) = Navigation[i];
            bool current = _page == tab || (_page == Tab.Updates && tab == Tab.General);
            var b = R(10, 83 + 46 * i, _sidebar - 20, 40);
            var fg = current ? C.Accent : C.Muted;
            _p.Box(b, Feedback(key, current ? C.Selected : C.Background), 8);
            if (current) _p.Box(b.Left, b.MidY - 8, 3, 16, C.Accent, 1.5f);
            _p.Icon(icon, 33, b.MidY, 19, fg);
            string label = T[labelKey];
            if (!compact) _p.Text(label, 53, b.MidY, _sidebar - 68, current ? C.Ink : C.Muted, 14, current);
            Add(key, b, current ? Pair(label, T[nameof(Strings.Selected)]) : label, () =>
            {
                _page = tab;
                if (tab == Tab.Devices) _details = false;
                _scroll = 0;
                RequestFrame?.Invoke();
            });
        }

        if (compact) return;
        _p.Line(18, _p.Height - 65, _sidebar - 18, _p.Height - 65, C.Edge);
        _p.Dot(25, _p.Height - 33, 4, model.Online ? C.Positive : C.Warning);
        var status = !model.Online ? T[nameof(Strings.Connecting)] :
            model.Demo ? T[nameof(Strings.PreviewMode)] :
            T.Format(nameof(Strings.DeviceCount), _items.Count(x => x.Device.Connection == LinkState.Connected));
        _p.Text(status, 38, _p.Height - 33, _sidebar - 48, C.Muted, 12, true);
    }

    public void OpenDevice(string id)
    {
        model.SelectedId = id;
        _page = Tab.Devices;
        _details = _revealSelection = true;
        _scroll = 0;
        RequestFrame?.Invoke();
    }

    private void DeviceList(float x, float w)
    {
        _p.Line(x + w, 0, x + w, _bottom, C.Edge);
        _p.Text(T[nameof(Strings.Devices)], x + 22, 36, w - 75, C.Ink, 20, true);
        _p.Box(x + w - 49, 24, 26, 24, C.Field, 7);
        _p.Text(_items.Length.ToString(), x + w - 49, 36, 26, C.Muted, 12, true, SKTextAlign.Center);
        if (_items.Length == 0 && model.Online)
            _p.Text(T[_list == 0 ? nameof(Strings.EmptyHint) : nameof(Strings.Empty)], x + 20, 108, w - 40, C.Muted);
        const int listTop = 76, rowStep = 74;
        _listMax = Math.Max(0, (int)(_items.Length * rowStep + listTop + 12 - _bottom));
        if (_revealSelection && _active != null)
        {
            int top = Array.IndexOf(_items, _active) * rowStep;
            int visible = Math.Max(rowStep, (int)_bottom - listTop);
            _listScroll = Math.Clamp(_listScroll, top + rowStep - visible, top);
            _revealSelection = false;
        }
        _listScroll = Math.Clamp(_listScroll, 0, _listMax);
        _p.Clip(R(x, 72, w, Math.Max(0, _bottom - 72)));
        for (int i = 0; i < _items.Length; i++)
        {
            var item = _items[i];
            string key = "select-" + item.Device.Id;
            bool current = _active == item;
            var rect = R(x + 10, listTop + i * rowStep - _listScroll, w - 20, rowStep - 8);
            if (rect.Bottom < 72 || rect.Top > _bottom) continue;
            _p.Box(rect, Feedback(key, current ? C.Selected : C.Surface), 9);
            float cy = rect.MidY;
            _p.Box(x + 22, cy - 17, 34, 34, current ? C.Surface : C.Field, 9);
            _p.Icon(Icon(item.Icon), x + 39, cy, 20, current ? C.Accent : C.Muted);
            string pct = T.Percent(item.Device.Percent);
            float end = x + w - 22, valueWidth = _p.Measure(pct, 14, true) + 2;
            _p.Text(Label(item), x + 66, cy - 10, w - 94 - valueWidth, C.Ink, 14, true);
            string state = !item.Options.Show ? T[nameof(Strings.Hidden)] :
                item.Device.Connection == LinkState.Connected && !item.Device.Stale ? Link(item) : T.Status(item);
            _p.Text(state, x + 66, cy + 12, w - 94, C.Muted, 12);
            _p.Text(pct, end - valueWidth, cy - 10, valueWidth, LevelColor(item), 14, true, SKTextAlign.Right);
            rect.Top = Math.Max(72, rect.Top);
            rect.Bottom = Math.Min(_bottom, rect.Bottom);
            if (rect.Height > 5)
                Add(key, rect, Pair(Label(item), Pair(T.Status(item), pct)), () => OpenDevice(item.Device.Id));
        }
        _p.Restore();
        Scrollbar(x + w - 6, listTop, _bottom - listTop - 8, _listScroll, _listMax);
    }

    private void Scrollbar(float x, float top, float height, int offset, int max)
    {
        if (max <= 0 || height < 32) return;
        float length = height * height / (max + height);
        _p.Box(x, top + (height - length) * offset / max, 3, length, C.Muted, 2);
    }

    public bool Scroll(float x, int pixels)
    {
        if (_page == Tab.Updates)
        {
            int old = _scroll;
            _scroll = Math.Clamp(_scroll + pixels, 0, _scrollMax);
            return old != _scroll;
        }
        if (_page != Tab.Devices) return false;
        if (x >= _sidebar && (x < _sidebar + _list || (_list == 0 && !_details)))
        {
            int old = _listScroll;
            _listScroll = Math.Clamp(_listScroll + pixels, 0, _listMax);
            return old != _listScroll;
        }
        int before = _scroll;
        _scroll = Math.Clamp(_scroll + pixels, 0, _scrollMax);
        return before != _scroll;
    }

    private void Notice()
    {
        var y = _p.Height - 60;
        _p.Box(_sidebar + 10, y, _p.Width - _sidebar - 20, 52, C.Field, 8);
        _p.Icon(Glyph.Warning, _sidebar + 30, y + 26, 18, C.Warning);
        float width = _p.Width - _sidebar - (model.CanRetry ? 270 : 72);
        _p.Text(model.Notice, _sidebar + 48, y + 26, width, C.Ink, 13);
        if (!model.CanRetry) return;
        Button("retry", R(_p.Width - 210, y + 9, 70, 34), T[nameof(Strings.Retry)], model.Retry);
        Button("discard", R(_p.Width - 136, y + 9, 118, 34), T[nameof(Strings.Discard)], model.Discard);
    }
}
