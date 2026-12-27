using System.ComponentModel;
using System.Diagnostics;
using Zancell.Agent.Devices;
using Zancell.Core;
using Zancell.Core.Localization;
using Zancell.Windows;
using static Zancell.Windows.Native;

namespace Zancell.Agent;

internal sealed class AgentWindow : Window, IDisposable
{
    private const nuint LayoutTimer = 1, Deadline = 2, TrayTimer = 3, QuitTimer = 4, OrderTimer = 5, SettleTimer = 6;
    private readonly AgentState _state;
    private readonly DeviceMonitor _monitor;
    private readonly bool _demo;
    private readonly WindowMetrics? _metrics;
    private long _revision;
    private int _testDelay;
    private nint _testBar;
    private readonly LocalizationService _text = new();
    private readonly IndicatorWindow _indicator;
    private readonly Tray _tray;
    private readonly ShellEvents _events = new();
    private readonly uint _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    private Indicator[] _all = [], _visible = [];
    private bool _auto, _light, _running, _dirty, _stopping, _suspended, _disposed;
    private int _generation, _retry, _orderChecks;
    public int GeometryChecks { get; private set; }
    public int PaintCount => _indicator.PaintCount;
    private TaskbarArea? _last;
    private Process? _settings;
    private readonly Action<string>? _trace;
    public bool HasDisplay => _indicator.Shown;

    public AgentWindow(AgentState state, DeviceMonitor monitor, bool demo, TaskbarMode mode, Action<string>? trace = null, bool benchmark = false)
    {
        _state = state;
        _monitor = monitor;
        _demo = demo;
        _trace = trace;
        if (benchmark) _metrics = new();
        Create(benchmark ? WindowMetrics.AgentClass : demo ? "Zancell.Demo" : "Zancell.Agent",
            _text[nameof(Strings.AppName)], Popup, ToolWindow, 0, 0);
        if (benchmark) RecreateTestBar();
        _indicator = new(mode, point => ShowMenu(point, false), OpenSettings, _metrics);
        _tray = new(Handle, _text, benchmark);
        ObserveShell();
        _state.Changed += RefreshRequested;
        _state.Restarting += FinishUpdate;
        _state.ReopenUpdates += ShowUpdateFailure;
        Refresh(true);
    }

    // Exercise the actual child lifetime without attaching to Explorer in a benchmark.
    private void RecreateTestBar()
    {
        if (_testBar != 0) DestroyWindow(_testBar);
        const uint notify = 0x100; // SS_NOTIFY keeps the private bar hit-testable on its own thread.
        _testBar = CreateWindowExW(ToolWindow | NoActivate, "STATIC", null, Popup | notify,
            WindowMetrics.OffscreenX, 0, 1920, Px(48, GetDpiForWindow(Handle)), 0, 0, Instance, 0);
        if (_testBar == 0) throw new Win32Exception();
        ShowWindow(_testBar, 4);
    }

    private void RefreshRequested() => Post(() => Refresh(false));

    private void Refresh(bool reset)
    {
        var (settings, devices, revision) = _state.Read();
        _revision = revision;
        bool languageChanged = _text.Apply(settings.Language);
        bool light = Appearance.Light(Theme.System, true);
        _all = Indicator.Arrange(devices, settings, false);
        var rows = Indicator.Arrange(devices, settings, true);
        if (!_tray.Refresh(_all, light, reset)) SetTimer(Handle, TrayTimer, 3000, 0);
        _auto = settings.Placement != Placement.Tray && rows.Length > 0;
        bool paint = reset || languageChanged || light != _light || !_visible.AsSpan().SequenceEqual(rows);
        _light = light;
        _visible = rows;
        if (!_auto || _suspended) { Retreat(); return; }
        if (paint && _last is TaskbarArea current) Present(current);
        if (_last is null) Schedule(50);
    }

    private void Schedule(uint delay)
    {
        if (!_auto || _suspended || _disposed) return;
        _dirty = true;
        if (!_running) SetTimer(Handle, LayoutTimer, delay, 0);
    }

    private void ObserveShell()
    {
        _events.Start(Handle, _testBar, !_indicator.ChildMode);
        CheckShellStartup();
    }

    // Explorer can finish reordering windows after it announces the taskbar.
    private void CheckShellStartup()
    {
        KillTimer(Handle, OrderTimer);
        KillTimer(Handle, SettleTimer);
        if (_metrics != null || _indicator.ChildMode) return;
        _orderChecks = 3;
        SetTimer(Handle, OrderTimer, 1000, 0);
    }

    private void CheckOrder()
    {
        if (!_auto || _suspended || _indicator.ChildMode || _last is not TaskbarArea area) return;
        if (IsWindow(area.Bar) == 0) BarLost(area.Bar);
        else if (!_running && (!_indicator.Shown || _indicator.CoveredByBar(area.Bar)))
        {
            KillTimer(Handle, LayoutTimer);
            Measure();
        }
    }

    private void OrderChanged()
    {
        if (!_auto || _suspended || _indicator.ChildMode || _last == null) return;
        CheckOrder();
        // The shell may still be raising the taskbar or dismissing a popup.
        // A burst of events shares one final check and leaves no idle timer.
        SetTimer(Handle, SettleTimer, 150, 0);
    }

    private void BarLost(nint bar)
    {
        if (_events.Bar != bar) return;
        _trace?.Invoke("Taskbar lost");
        _generation++;
        _retry = 0;
        Retreat();
        _indicator.Dispose();
        // TaskbarCreated normally rebuilds the hooks. Retry in case that
        // broadcast was missed while the shell was coming back up.
        if (_metrics == null) Schedule(5000);
    }

    private void Measure()
    {
        if (_running || !_auto || _suspended) return;
        if (_metrics == null && ShellEvents.IsFullScreen(GetForegroundWindow())) { Retreat(); return; }
        _running = true;
        GeometryChecks++;
        _dirty = false;
        int version = _generation;
        nint testBar = _testBar;
        SetTimer(Handle, Deadline, 1500, 0);
        // One MTA query at a time. Timeouts hide the overlay without blocking the message loop.
        _ = Task.Run(() =>
        {
            TaskbarArea? measured = null;
            try
            {
                if (_metrics == null) measured = TaskbarArea.Read();
                else
                {
                    // Benchmark against a private off-screen bar, using normal placement and presentation.
                    int delay = Interlocked.Exchange(ref _testDelay, 0);
                    if (delay > 0) Thread.Sleep(delay);
                    if (GetWindowRect(testBar, out var bar) != 0)
                        measured = new(testBar, bar, GetDpiForWindow(testBar),
                            [new(bar.Left, bar.Top, bar.Left + 400, bar.Bottom)], bar.Right - 200);
                }
            }
            catch (Exception e) { Diagnostics.Fault(e); }
            Post(() =>
            {
                _running = false;
                KillTimer(Handle, Deadline);
                if (version == _generation && !_suspended && _auto)
                {
                    if (measured is TaskbarArea area)
                    {
                        _retry = 0;
                        if (area.Bar != _events.Bar) ObserveShell();
                        if (_last is TaskbarArea old && old.Bar == area.Bar && old.Dpi == area.Dpi &&
                            _indicator.Shown && GetWindowRect(_indicator.Handle, out var current) != 0 &&
                            area.Place(current.Width, current.Height) is Point target &&
                            target.X == current.Left && target.Y == current.Top)
                        {
                            _last = area;
                            if (!_indicator.RestoreOrder(area.Bar)) Retreat();
                        }
                        else Present(area);
                    }
                    else
                    {
                        Retreat();
                        if (++_retry <= 3) Schedule((uint)_retry * 1000);
                    }
                }
                if (_dirty) Schedule(200);
            });
        });
    }

    private void Present(TaskbarArea area)
    {
        try
        {
            bool child = _indicator.ChildMode;
            if (_indicator.Present(area, _visible, _text, _light))
            {
                if (child != _indicator.ChildMode) ObserveShell();
                _last = area;
                _metrics?.Present(_revision);
                _state.ReportPlacement(false);
                if (_trace != null)
                {
                    GetWindowRect(_indicator.Handle, out var r);
                    _trace($"visible {r.Left},{r.Top} {r.Width}x{r.Height} dpi={area.Dpi} child={_indicator.ChildMode} paints={_indicator.PaintCount}");
                }
                return;
            }
        }
        catch (Win32Exception e) { Diagnostics.Fault(e); }
        Retreat();
    }

    private void Retreat()
    {
        _last = null;
        _indicator.Hide();
        _state.ReportPlacement(true);
    }

    private void Rebuild(bool shell)
    {
        _generation++;
        _retry = 0;
        Retreat();
        if (shell)
        {
            if (_metrics != null) RecreateTestBar();
            _indicator.Dispose();
            ObserveShell();
        }
        Refresh(shell);
        Schedule(250);
    }

    private void FinishUpdate() => Post(() => DestroyWindow(Handle));
    private void ShowUpdateFailure() => Post(() => OpenSettings(null, true));

    private void OpenSettings(string? deviceId = null) => OpenSettings(deviceId, false);

    private void OpenSettings(string? deviceId, bool updates)
    {
        if (_stopping || _state.Preparing) return;
        if (_metrics != null) _metrics.Input = Stopwatch.GetTimestamp();
        if (updates) _state.RequestUpdates();
        else _state.RequestDevice(deviceId);
        string cls = _metrics != null ? WindowMetrics.SettingsClass : _demo ? "Zancell.Preview.Settings" : "Zancell.Settings";
        var existing = FindWindowW(cls, null);
        if (existing != 0)
        {
            if (_metrics != null) return;
            if (IsIconic(existing) != 0) ShowWindow(existing, 9);
            SetForegroundWindow(existing);
            return;
        }
        if (_settings is { HasExited: false }) return;
        _settings?.Dispose();
        string exe = Program.Peer("Settings");
        try
        {
            _settings = System.Diagnostics.Process.Start(new ProcessStartInfo(exe)
                { UseShellExecute = false, Arguments = (_demo ? "--demo " : "") + (_metrics != null ? "--benchmark" : "") });
            if (_settings != null && _metrics == null) AllowSetForegroundWindow((uint)_settings.Id);
        }
        catch (Win32Exception)
        {
            _settings = null;
            _state.RequestDevice(null);
            MessageBoxW(Handle, _text[nameof(Strings.Unexpected)], _text[nameof(Strings.AppName)], 0x10);
        }
    }

    private void ShowMenu(Point point, bool list)
    {
        switch (_tray.Show(point, list ? _all : null))
        {
            case Tray.Settings: OpenSettings(); break;
            case Tray.Exit: PostMessageW(Handle, Close); break;
            case Tray.Updates: OpenSettings(null, true); break;
        }
    }

    protected override nint Process(uint message, nuint w, nint l)
    {
        if (_metrics != null && message == WindowMetrics.Query)
        {
            _metrics.Layouts = GeometryChecks;
            return w switch
            {
                7 => HasDisplay ? 1 : 0,
                11 => _testBar,
                12 => _visible.Length,
                _ => _metrics.Read(w)
            };
        }
        if (_metrics != null && message == App + 33)
        {
            // Inject a single late layout result in the isolated benchmark only.
            _testDelay = 1900;
            Schedule(10);
            return 0;
        }
        if (_metrics != null && _demo && message == App + 34)
        {
            // Inject only changes to the fixed fixture. No HID or device settings are touched.
            var rows = _state.Read().Devices;
            _state.Update(rows.Select(d => d.Transport != Transport.Receiver ? d : d with
            {
                Connection = w == 0 ? LinkState.Disconnected : LinkState.Connected,
                Percent = w == 0 ? null : (byte)93
            }).ToArray());
            return 0;
        }
        if (_metrics != null && message == App + 35)
        {
            // Reproduce a gap between shell destruction and its replacement.
            if (_testBar != 0) DestroyWindow(_testBar);
            _testBar = 0;
            return 0;
        }
        if (message == _taskbarCreated)
        {
            _trace?.Invoke("TaskbarCreated");
            Rebuild(true);
            return 0;
        }
        switch (message)
        {
            case Tray.Callback:
                if (l is 0x205 or 0x202 && GetCursorPos(out Point point) != 0) ShowMenu(point, l == 0x202);
                return 0;
            case 0x113: // WM_TIMER: all timers are one-shot
                KillTimer(Handle, w);
                switch (w)
                {
                    case LayoutTimer: Measure(); break;
                    case Deadline: _trace?.Invoke("Layout deadline"); _generation++; Retreat(); _dirty = true; break;
                    case TrayTimer: Refresh(true); break;
                    case SettleTimer: CheckOrder(); break;
                    case OrderTimer:
                        CheckOrder();
                        if (--_orderChecks > 0) SetTimer(Handle, OrderTimer, _orderChecks == 2 ? 3000u : 8000u, 0);
                        break;
                    case QuitTimer:
                        if (_settings is not { HasExited: false }) DestroyWindow(Handle);
                        else _stopping = false;
                        break;
                }
                return 0;
            case ShellEvents.BarLost: BarLost(l); return 0;
            case ShellEvents.OrderChanged: OrderChanged(); return 0;
            case ShellEvents.Layout: Schedule(240); return 0;
            case DpiChanged:
            case 0x7e: // WM_DISPLAYCHANGE
            case 0x1a: // WM_SETTINGCHANGE
            case 0x31a:
                if (message == 0x7e) _trace?.Invoke($"Display changed, monitors={GetSystemMetrics(80)}");
                Rebuild(false);
                return 0;
            case 0x219: if (!_demo) _monitor.Refresh(); return 0; // WM_DEVICECHANGE
            case 0x218: // WM_POWERBROADCAST
                if (w is 4 or 7 or 18) _trace?.Invoke($"Power {w}");
                if (w == 4) { _suspended = true; _monitor.Refresh(suspended: true); _generation++; Retreat(); }
                if (w is 7 or 18) { _suspended = false; _monitor.Refresh(suspended: false); Rebuild(false); CheckShellStartup(); }
                return 1;
            case App + 5: OpenSettings(); return 0;
            case App + 6: OpenSettings(null, true); return 0;
            case Close:
                if (_stopping || _state.Preparing) return 0;
                _stopping = true;
                if (_settings is { HasExited: false } current)
                {
                    current.EnableRaisingEvents = true;
                    current.Exited += (_, _) => Post(() => { if (_stopping) DestroyWindow(Handle); });
                    if (!_state.RequestClose()) current.CloseMainWindow();
                    SetTimer(Handle, QuitTimer, 5000, 0);
                }
                else if (_state.RequestClose()) SetTimer(Handle, QuitTimer, 800, 0);
                else DestroyWindow(Handle);
                return 0;
            case Destroy:
                Dispose();
                PostQuitMessage(0);
                return 0;
        }
        return DefWindowProcW(Handle, message, w, l);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _state.Changed -= RefreshRequested;
        _state.Restarting -= FinishUpdate;
        _state.ReopenUpdates -= ShowUpdateFailure;
        _indicator.Dispose();
        if (_testBar != 0) DestroyWindow(_testBar);
        _events.Dispose();
        _tray.Dispose();
        _settings?.Dispose();
    }
}
