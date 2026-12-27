using System.ComponentModel;
using System.Runtime.InteropServices;
using SkiaSharp;
using Zancell.Core;
using Zancell.Core.Localization;
using Zancell.Settings.Ui;
using Zancell.Windows;
using static Zancell.Windows.Native;

namespace Zancell.Settings;

internal sealed unsafe partial class SettingsWindow : Window, IDisposable
{
    private readonly SettingsModel _model;
    private readonly WindowMetrics? _metrics;
    private int _paintedFrame;
    private readonly SettingsView _view;
    private Frame? _frame;
    private Palette _palette = Palette.Create(false, false);
    private bool _light, _drawing, _framePending, _disposed, _ime, _changingText, _editDirty;
    private bool _needsTheme = true, _controlsPending;
    private Theme _theme;
    private uint _dpi;
    private nint _brush, _font;
    private AppIcon? _captionIcon, _taskbarIcon;
    private string? _title, _editId;
    private readonly Dictionary<nint, Control> _buttons = [];
    private readonly Dictionary<nint, ControlProvider> _providers = [];
    private int _nextId;
    private readonly Dictionary<string, nint> _handles = [];
    private const uint DrawFrame = App + 10;
    private const nuint CommitDelay = 1;

    internal SettingsWindow(SettingsModel model, bool demo, bool benchmark = false)
    {
        _model = model;
        _owner = this;
        _view = new(model);
        _view.RequestFrame = Refresh;
        model.UpdatesRequested = () =>
        {
            if (_editId != null && GetFocus() != 0) SetFocus(Handle);
            _view.OpenUpdates(showResult: true);
        };
        model.Changed = ModelChanged;
        model.DeviceRequested = id =>
        {
            if (_editId != id && GetFocus() != 0) SetFocus(Handle);
            _view.OpenDevice(id);
        };
        model.ExitRequested = () => PostMessageW(Handle, Close);
        _dpi = GetDpiForSystem();
        if (benchmark) _metrics = new();
        Create(benchmark ? WindowMetrics.SettingsClass : demo ? "Zancell.Preview.Settings" : "Zancell.Settings",
            model.Text[nameof(Strings.SettingsTitle)], 0x02cf0000, benchmark ? ToolWindow | NoActivate : 0,
            Math.Min(Px(1040, _dpi), GetSystemMetrics(0) - 40),
            Math.Min(Px(694, _dpi), GetSystemMetrics(1) - Px(86, _dpi)),
            x: benchmark ? WindowMetrics.OffscreenX : DefaultPosition, y: benchmark ? 100 : DefaultPosition);
        _dpi = GetDpiForWindow(Handle);
        Render();
    }

    public void Show()
    {
        if (_metrics != null)
        {
            SetWindowPos(Handle, 0, WindowMetrics.OffscreenX, 100, Px(1040, _dpi), Px(694, _dpi), Native.Show | NoFocus | NoZOrder);
            UpdateWindow(Handle);
            return;
        }
        ShowWindow(Handle, 5);
        if (IsWindowVisible(Handle) == 0) ShowWindow(Handle, 5);
        UpdateWindow(Handle);
        SetForegroundWindow(Handle);
    }

    public void SaveFrame(string path) => _frame?.Save(path);

    private void ModelChanged()
    {
        if (_model.ShouldClose && !_model.Waiting) PostMessageW(Handle, Close);
        else Refresh();
    }

    private void Refresh()
    {
        _controlsPending = true;
        RefreshFeedback();
    }

    private void RefreshFeedback()
    {
        if (_framePending || _disposed) return;
        _framePending = true;
        PostMessageW(Handle, DrawFrame);
    }

    private void RefreshTheme()
    {
        if (!_needsTheme && _theme == _model.Draft.Theme) return;
        _needsTheme = false;
        _theme = _model.Draft.Theme;
        _light = Appearance.Light(_theme);
        _view.TaskbarLight = Appearance.Light(Theme.System, taskbar: true);
        SetIcon(ref _captionIcon, _light, 16, 0);
        SetIcon(ref _taskbarIcon, _view.TaskbarLight, 32, 1);
        _palette = Palette.Create(_light, Appearance.HighContrast);
        if (_brush != 0) DeleteObject(_brush);
        _brush = CreateSolidBrush(ColorRef(_palette.Field));
        int dark = _light ? 0 : 1;
        DwmSetWindowAttribute(Handle, 20, in dark, 4);
        int caption = (int)ColorRef(_palette.Background), captionText = (int)ColorRef(_palette.Ink);
        DwmSetWindowAttribute(Handle, 35, in caption, 4);
        DwmSetWindowAttribute(Handle, 36, in captionText, 4);
    }

    private void SetIcon(ref AppIcon? icon, bool light, int dip, nuint kind)
    {
        int size = Px(dip, _dpi);
        if (icon?.Light == light && icon.Size == size) return;
        var next = new AppIcon(light, size);
        SendMessageW(Handle, 0x80, kind, next.Handle); // WM_SETICON
        icon?.Dispose();
        icon = next;
    }

    private static uint ColorRef(SKColor color) => (uint)(color.Red | color.Green << 8 | color.Blue << 16);
    private int Pixels(float dip) => (int)Math.Round(dip * _dpi / 96f);

    private void Render()
    {
        _framePending = _controlsPending = false;
        if (_drawing || _disposed || GetClientRect(Handle, out var client) == 0 ||
            client.Width <= 0 || client.Height <= 0) return;
        _drawing = true;
        try
        {
            RefreshTheme();
            string title = _model.Text[nameof(Strings.SettingsTitle)];
            if (_title != title) SetWindowTextW(Handle, _title = title);

            if (_frame?.Bitmap.Width != client.Width || _frame.Bitmap.Height != client.Height)
            {
                _frame?.Dispose();
                _frame = new Frame(client.Width, client.Height);
            }
            _view.Focus = _buttons.GetValueOrDefault(GetFocus())?.Key;
            _view.Draw(_frame.Canvas, client.Width, client.Height, _dpi, _palette, _light);
            _frame.Flush();
            SyncControls();
            if (_metrics != null) _metrics.Frames++;
            InvalidateRect(Handle, null, 0);
        }
        finally { _drawing = false; }
    }

    // Native buttons supply keyboard input and accessibility. Owner-draw copies the matching Skia region.
    private void SyncControls()
    {
        if (_editId != _view.EditingId && _editDirty && !_ime) CommitName();
        foreach (string old in _handles.Keys.Where(k => !_view.Controls.Exists(c => c.Key == k)).ToArray())
        {
            nint h = _handles[old];
            _handles.Remove(old);
            _buttons.Remove(h);
            DestroyWindow(h);
            if (old == "name") { _editId = null; _editDirty = _ime = false; }
        }

        foreach (var control in _view.Controls)
        {
            var b = control.Bounds;
            int x = Pixels(b.Left), y = Pixels(b.Top), width = Pixels(b.Right) - x, height = Pixels(b.Bottom) - y;
            bool create = !_handles.TryGetValue(control.Key, out nint h);
            if (create)
            {
                h = CreateWindowExW(0, control.Edit ? "EDIT" : "BUTTON", control.Edit ? "" : control.Title,
                    Child | Visible | 0x10000u | (control.Edit ? 0x80u : 0x400bu),
                    x, y, width, height, Handle, ++_nextId, Instance, 0);
                if (h == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
                _handles[control.Key] = h;
                _providers[h] = new ControlProvider(h, control.Key, control.Edit, control.Checked.HasValue);
                SetWindowSubclass(h, &ControlProc, 1, control.Edit ? 0u : 1u);
            }
            else
            {
                var prior = _buttons[h];
                if (prior.Bounds != b)
                {
                    // The parent and all buttons are invalidated together after layout.
                    // Don't copy or repaint a button using its previous Skia coordinates.
                    const uint noRedraw = 0x0008;
                    SetWindowPos(h, 0, x, y, width, height, NoZOrder | NoFocus | (control.Edit ? 0 : noRedraw));
                }
                if (!control.Edit && prior.Title != control.Title) SetWindowTextW(h, control.Title);
            }
            _buttons[h] = control;
            _providers[h].Label = control.Title;
            _providers[h].Help = control.Key is "update-back" or "update-later" or "update-install" or "update-retry"
                ? _view.UpdateDescription : null;
            if (control.Checked is bool value) _providers[h].Checked = value;
            if (control.Edit) SyncEdit(h, create);
            InvalidateRect(h, null, 0);
        }
    }

    private void SyncEdit(nint edit, bool create)
    {
        if (create)
        {
            SendMessageW(edit, 0xc5, 64); // EM_SETLIMITTEXT
        }
        if (create || _font == 0)
        {
            if (_font == 0) _font = CreateFontW(-Px(14, _dpi), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
            SendMessageW(edit, 0x30, (nuint)_font);
        }
        var id = _view.EditingId;
        if (id == null) return;
        var current = Array.Find(_model.Draft.Devices, d => d.Id == id);
        var device = Array.Find(_model.Devices, d => d.Id == id);
        string defaultName = device == null ? "" : _model.Demo ? _model.Text.Kind(device.Kind) : device.Name;
        string value = current?.Name ?? defaultName;
        if (create || _editId != id || (!_editDirty && GetFocus() != edit && !_ime && TextOf(edit) != value))
        {
            _editDirty = false;
            _changingText = true;
            _editId = id;
            SetWindowTextW(edit, value);
            _changingText = false;
        }
    }

    private static string TextOf(nint h)
    {
        char* buffer = stackalloc char[257];
        return new string(buffer, 0, GetWindowTextW(h, buffer, 257));
    }

    private void CommitName()
    {
        KillTimer(Handle, CommitDelay);
        if (!_editDirty || _changingText || _ime || !_model.CanEdit || _editId == null || !_handles.TryGetValue("name", out var h)) return;
        _editDirty = false;
        var d = Array.Find(_model.Devices, item => item.Id == _editId);
        if (d == null) return;
        var opt = Array.Find(_model.Draft.Devices, item => item.Id == _editId) ?? new DeviceOptions(_editId);
        string value = TextOf(h).Trim();
        string? name = value.Length == 0 || value == (_model.Demo ? _model.Text.Kind(d.Kind) : d.Name) ? null : value;
        if (opt.Name != name) _model.Edit(_model.Draft.Edit(_model.Devices, opt with { Name = name }));
    }

    protected override bool Intercept(ref MessageData data)
    {
        var current = _buttons.GetValueOrDefault(data.Window);
        if (data.Id == 0x200 && _view.Hover != current?.Key) // WM_MOUSEMOVE
        {
            _view.Hover = current?.Key;
            RefreshFeedback();
        }
        if (data.Id == 0x201 && current != null)
        {
            _view.Pressed = current.Key;
            RefreshFeedback();
        }
        if (data.Id == 0x202 && _view.Pressed != null) { _view.Pressed = null; RefreshFeedback(); }
        if (data.Id == 0x20a)
        {
            if (_metrics != null) _metrics.Input = System.Diagnostics.Stopwatch.GetTimestamp();
            Point p = new(Low(data.LParam), High(data.LParam));
            ScreenToClient(Handle, ref p);
            if (_view.Scroll(p.X * 96f / _dpi, -High((nint)data.WParam) / 2)) Refresh();
            return true;
        }
        if (data.Id == 0x2a3 && _view.Hover != null) { _view.Hover = null; RefreshFeedback(); }
        if (data.Id != 0x100 || _ime) return false;
        int vk = (int)data.WParam;
        if (vk == 9 || (current is { Edit: false } && vk is >= 37 and <= 40))
        {
            var nodes = _view.Controls;
            int index = nodes.FindIndex(c => c.Key == current?.Key);
            int step = vk == 9 ? (GetKeyState(16) < 0 ? -1 : 1) : vk is 37 or 38 ? -1 : 1;
            if (nodes.Count != 0)
            {
                int next = (index + step + nodes.Count) % nodes.Count;
                if (_handles.TryGetValue(nodes[next].Key, out var h)) SetFocus(h);
            }
            Refresh();
            return true;
        }
        if (vk is 33 or 34)
        {
            if (_view.Scroll(current?.Key.StartsWith("select-", StringComparison.Ordinal) == true ?
                (_view.Controls.First(c => c.Key == current.Key).Bounds.MidX) : float.MaxValue, vk == 33 ? -160 : 160))
                Refresh();
            return true;
        }
        if (vk == 13 && current != null)
        {
            if (current.Edit) { CommitName(); SetFocus(Handle); }
            else InvokeButton(data.Window);
            return true;
        }
        if (vk == 27)
        {
            if (current?.Edit == true) SetFocus(Handle);
            else PostMessageW(Handle, Close);
            return true;
        }
        return false;
    }

    private void InvokeButton(nint button)
    {
        // Rebind actions after model or navigation changes. Focus/press
        // feedback can share the frame with the resulting edit.
        if (_controlsPending) Render();
        if (_buttons.TryGetValue(button, out var target) && !target.Edit) target.Invoke();
    }

    protected override nint Process(uint message, nuint w, nint l)
    {
        if (message == WindowMetrics.Query && _metrics != null)
        {
            if (w == 3) return !_model.Online || _model.Waiting || _framePending || _paintedFrame != _metrics.Frames
                ? -1 : (nint)_model.Revision;
            return _metrics.Read(w);
        }
        switch (message)
        {
            case 0x24:
                ((Point*)l)[3] = new(Px(570, _dpi), Px(470, _dpi));
                return 0;
            case 5: // WM_SIZE
            case 0x1a:
            case 0x31a:
                if (message != 5) _needsTheme = true;
                Refresh(); return 0;
            case DpiChanged:
                _dpi = (uint)(w & 0xffff);
                _needsTheme = true;
                if (_font != 0) { DeleteObject(_font); _font = 0; }
                var bounds = *(Rect*)l;
                SetWindowPos(Handle, 0, bounds.Left, bounds.Top, bounds.Width, bounds.Height, NoZOrder | NoFocus);
                foreach (var h in _buttons.Keys.ToArray())
                    _buttons[h] = _buttons[h] with { Bounds = default };
                Refresh(); return 0;
            case DrawFrame:
                if (_framePending) Render();
                return 0;
            case 0x14: return 1;
            case 0xf: // WM_PAINT
                // During a sizing loop Windows can paint before the posted DrawFrame.
                if (_controlsPending && !_drawing) Render();
                var dc = BeginPaint(Handle, out var info);
                if (_frame != null)
                {
                    var area = info.Area;
                    BitBlt(dc, area.Left, area.Top, area.Width, area.Height, _frame.Bitmap.Dc, area.Left, area.Top, 0xcc0020);
                }
                EndPaint(Handle, in info);
                if (_metrics != null)
                {
                    _metrics.Paints++;
                    if (_paintedFrame != _metrics.Frames)
                    {
                        _paintedFrame = _metrics.Frames;
                        _metrics.Present(_model.Online && !_framePending ? _model.Revision : -1);
                    }
                }
                return 0;
            case 0x2b: // WM_DRAWITEM
                var draw = (DrawItem*)l;
                if (_frame != null && _buttons.TryGetValue(draw->Window, out var control))
                {
                    BitBlt(draw->Dc, 0, 0, draw->Area.Width, draw->Area.Height, _frame.Bitmap.Dc,
                        Pixels(control.Bounds.Left), Pixels(control.Bounds.Top), 0xcc0020);
                    return 1;
                }
                break;
            case 0x133: // WM_CTLCOLOREDIT
                SetTextColor((nint)w, ColorRef(_palette.Ink));
                SetBkColor((nint)w, ColorRef(_palette.Field));
                return _brush;
            case 0x111: // WM_COMMAND
                if (!_buttons.TryGetValue(l, out var source) || _drawing) return 0;
                int notification = High((nint)w);
                if (source.Edit)
                {
                    if (notification == 0x300 && !_changingText)
                    {
                        _editDirty = true;
                        if (!_ime) SetTimer(Handle, CommitDelay, 250, 0);
                    }
                    if (notification == 0x200) { CommitName(); RefreshFeedback(); }
                    if (notification == 0x100) RefreshFeedback();
                }
                else if (notification == 0)
                {
                    if (_metrics != null) _metrics.Input = System.Diagnostics.Stopwatch.GetTimestamp();
                    InvokeButton(l);
                }
                else if (notification is 6 or 7) RefreshFeedback();
                return 0;
            case 0x113 when w == CommitDelay: CommitName(); return 0;
            case Close:
                if (_model.CanRetry) return 0;
                if (_ime) SetFocus(Handle);
                CommitName();
                if (_model.Waiting) _model.WaitBeforeClosing();
                else DestroyWindow(Handle);
                return 0;
            case Destroy:
                PostQuitMessage(0);
                return 0;
        }
        return DefWindowProcW(Handle, message, w, l);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Handle != 0) DestroyWindow(Handle);
        _frame?.Dispose();
        _view.Dispose();
        _captionIcon?.Dispose();
        _taskbarIcon?.Dispose();
        if (_brush != 0) DeleteObject(_brush);
        if (_font != 0) DeleteObject(_font);
        foreach (var provider in _providers.Values) provider.Detach();
        _owner = null;
    }

    private static SettingsWindow? _owner;

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static nint ControlProc(nint window, uint msg, nuint w, nint l, nuint id, nuint ownerDrawn)
    {
        // BS_OWNERDRAW still erases with COLOR_BTNFACE before WM_DRAWITEM. The
        // Skia blit covers the entire button, including its rounded corners.
        if (msg == 0x14 && ownerDrawn != 0) return 1; // WM_ERASEBKGND
        if (_owner is { } owner)
        {
            if (msg == Destroy && owner._providers.Remove(window, out var removed))
                removed.Detach();
            if (msg == 0x3d && unchecked((int)l) == -25 && owner._providers.TryGetValue(window, out var provider))
                return provider.Return(w, l);
            if (msg == 0x10d) { owner._ime = true; KillTimer(owner.Handle, CommitDelay); }
            if (msg == 0x10e) { owner._ime = false; SetTimer(owner.Handle, CommitDelay, 1, 0); }
        }
        return DefSubclassProc(window, msg, w, l);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DrawItem
    {
        public uint Kind, Id, Item, Action, State;
        public nint Window, Dc;
        public Rect Area;
        public nuint Data;
    }

    [LibraryImport("dwmapi.dll")] private static partial int DwmSetWindowAttribute(nint h, uint attribute, in int value, int size);
    [LibraryImport("comctl32.dll")] private static partial int SetWindowSubclass(nint h,
        delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nuint, nuint, nint> callback, nuint id, nuint data);
    [LibraryImport("comctl32.dll")] private static partial nint DefSubclassProc(nint h, uint msg, nuint w, nint l);
}
