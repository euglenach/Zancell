using System.Runtime.InteropServices;
using Zancell.Core;
using Zancell.Core.Localization;
using Zancell.Windows;
using static Zancell.Windows.Native;

namespace Zancell.Agent;

internal sealed unsafe partial class Tray(nint owner, LocalizationService text, bool benchmark) : IDisposable
{
    public const uint Callback = App + 1;
    public const uint Updates = 1, Settings = 2, Exit = 3;
    private bool _registered;
    private IconData _icon;
    private AppIcon? _image;

    public bool Refresh(Indicator[] rows, bool light, bool reset = false)
    {
        if (reset) _registered = false;
        int size = Math.Clamp(GetSystemMetrics(49), 16, 64); // SM_CXSMICON
        if (_image == null || _image.Light != light || _image.Size != size)
        {
            var next = new AppIcon(light, size);
            _image?.Dispose();
            _image = next;
        }
        _icon.Size = (uint)sizeof(IconData);
        _icon.Window = owner;
        _icon.Id = 1;
        _icon.Flags = 7;
        _icon.CallbackMessage = Callback;
        _icon.Icon = _image.Handle;
        string tip = string.Join(Environment.NewLine, rows.Where(r => r.Device.Connection != LinkState.Disconnected)
            .Select(Line).Prepend(text[nameof(Strings.AppName)]));
        int count = Math.Min(127, tip.Length);
        if (count != 0 && char.IsHighSurrogate(tip[count - 1])) count--;
        fixed (char* buffer = _icon.Tip)
        {
            tip.AsSpan(0, count).CopyTo(new Span<char>(buffer, count));
            buffer[count] = '\0';
        }
        if (benchmark) return true; // Never register a second icon in the user's shell.
        if (_registered && Shell_NotifyIconW(1, ref _icon) != 0) return true;
        _registered = Shell_NotifyIconW(0, ref _icon) != 0 || Shell_NotifyIconW(1, ref _icon) != 0;
        return _registered;
    }

    private string Line(Indicator row)
    {
        string state = row.Device.Connection == LinkState.Disconnected || row.Device.Percent == null
            ? text.Status(row) : text.Percent(row.Device.Percent);
        if (row.Device.Percent.HasValue && (row.Device.Stale || row.Low || row.Device.Charging == true))
            state = text.Format(nameof(Strings.DeviceStatus), state, text.Status(row));
        if (row.Device.Stale && row.Device.ObservedAt is DateTimeOffset time)
            state = text.Format(nameof(Strings.DeviceStatus), state, text.Format(nameof(Strings.LastSeen), time.ToLocalTime()));
        return text.Format(nameof(Strings.Reading), text.Label(row), state);
    }

    public uint Show(Point position, Indicator[]? list)
    {
        nint menu = CreatePopupMenu();
        if (menu == 0) return 0;
        try
        {
            if (list != null)
            {
                foreach (var row in list)
                    AppendMenuW(menu, 0, Settings, Line(row).Replace("&", "&&"));
                if (list.Length == 0) AppendMenuW(menu, 1, 0, text[nameof(Strings.Empty)]);
                AppendMenuW(menu, 0x800, 0, null);
            }
            AppendMenuW(menu, 0, Updates, text[nameof(Strings.CheckUpdates)]);
            AppendMenuW(menu, 0, Settings, text[nameof(Strings.Settings)]);
            AppendMenuW(menu, 0, Exit, text[nameof(Strings.Exit)]);
            SetForegroundWindow(owner);
            uint id = TrackPopupMenuEx(menu, 0x102, position.X, position.Y, owner, 0);
            PostMessageW(owner, 0);
            return id;
        }
        finally { DestroyMenu(menu); }
    }

    public void Dispose()
    {
        if (_registered) Shell_NotifyIconW(2, ref _icon);
        _image?.Dispose();
        _image = null;
        _registered = false;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, CallbackMessage;
        public nint Icon;
        public fixed char Tip[128];
        public uint State, StateMask;
        public fixed char Info[256];
        public uint Version;
        public fixed char Title[64];
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [LibraryImport("shell32.dll")] private static partial int Shell_NotifyIconW(uint operation, ref IconData data);
}
