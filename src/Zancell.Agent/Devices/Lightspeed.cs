using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Zancell.Core;
using static Zancell.Agent.Devices.DeviceRegistry;

namespace Zancell.Agent.Devices;

// Only the verified HID++ vendor collections. No keyboard/mouse input or receiver configuration.
internal sealed partial class Lightspeed(Action<string, LinkState>? linkChanged = null) : IDisposable
{
    private const string Receiver = @"USB\VID_046D&PID_C543\";
    private const string Interface = @"HID\VID_046D&PID_C543&MI_02&COL02\";
    private const string Events = @"HID\VID_046D&PID_C543&MI_02&COL01\";
    internal const byte Slot = 1;
    private readonly Dictionary<Guid, ReceiverEvents> _listeners = [];

    public async Task<List<Device>> ScanAsync(CancellationToken token, Action<string>? trace = null)
    {
        List<Device> result = [];
        HashSet<Guid> present = [];
        string[]? interfaces = null;
        var usb = DeviceRegistry.Devices("USB");
        var wired = FindWired(usb);
        foreach (string instance in usb)
        {
            if (!instance.StartsWith(Receiver, StringComparison.OrdinalIgnoreCase) ||
                !TryNode(instance, out uint node)) continue;

            string? name = Name(node);
            var container = Read<Guid>(node, Container, 13);
            if (name == null || !name.Contains("PRO 2 LIGHTSPEED", StringComparison.OrdinalIgnoreCase) ||
                !container.HasValue || container == Guid.Empty || !present.Add(container.Value)) continue;

            var device = new Device(StableId("hid", container.Value.ToString("N") + Slot), name,
                DeviceKind.Mouse, Transport.Receiver, LinkState.Unknown);
            interfaces ??= DeviceRegistry.Devices("HID");
            var listener = Observe(interfaces, container.Value, device.Id, trace);
            Device? pendingCable = null;
            foreach (var path in Paths(interfaces, Interface, container.Value))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite,
                        FileShare.ReadWrite, 1, true);
                    if (!IsReport(stream.SafeFileHandle, 2, 20, trace)) continue;
                    if (wired is { Count: > 0 } &&
                        await PairedUnitAsync(interfaces, container.Value, stream, token, trace) is uint unit &&
                        wired.Remove(unit, out var cable))
                    {
                        // The receiver keeps the pairing while its radio is offline. Keep its
                        // existing settings ID and read the mouse directly over the cable.
                        pendingCable = await ReadWiredAsync(interfaces, cable.Container, device, token, trace);
                        if (pendingCable.Percent.HasValue)
                        {
                            device = pendingCable;
                            break;
                        }
                    }
                    device = await ReadBatteryAsync(stream, device, token, trace, listener);
                    break;
                }
                catch (Exception e) when (!token.IsCancellationRequested &&
                    e is IOException or UnauthorizedAccessException or OperationCanceledException or NotSupportedException)
                {
                    trace?.Invoke(e.GetType().Name);
                }
            }
            if (pendingCable != null && !device.Percent.HasValue) device = pendingCable;
            if (device.Connection == LinkState.Unknown && listener?.Link == LinkState.Disconnected)
                device = device with { Connection = LinkState.Disconnected };
            result.Add(device);
        }
        if (wired != null)
            foreach (var (unit, cable) in wired)
            {
                interfaces ??= DeviceRegistry.Devices("HID");
                var device = new Device(StableId("usb", $"046D:C09A:{unit:X8}"), cable.Name,
                    DeviceKind.Mouse, Transport.Wired, LinkState.Connected);
                result.Add(await ReadWiredAsync(interfaces, cable.Container, device, token, trace));
            }
        foreach (var pair in _listeners)
            if (!present.Contains(pair.Key))
            {
                pair.Value.Dispose();
                _listeners.Remove(pair.Key);
            }
        return result;
    }

    private static IEnumerable<string> Paths(string[] interfaces, string prefix, Guid container)
    {
        foreach (var hid in interfaces)
        {
            if (!hid.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !TryNode(hid, out uint node) ||
                Read<Guid>(node, Container, 13) != container) continue;
            foreach (string path in HidPaths(hid)) yield return path;
        }
    }

    private ReceiverEvents? Observe(string[] interfaces, Guid container, string id, Action<string>? trace)
    {
        if (_listeners.TryGetValue(container, out var previous))
        {
            if (!previous.Stopped) return previous;
            previous.Dispose();
            _listeners.Remove(container);
        }
        foreach (string path in Paths(interfaces, Events, container))
        {
            try
            {
                // A missing or inaccessible event collection must not disable battery queries.
                var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1, true);
                if (!IsReport(input.SafeFileHandle, 1, 7, trace)) { input.Dispose(); continue; }
                var listener = new ReceiverEvents(link => linkChanged?.Invoke(id, link));
                _listeners.Add(container, listener);
                listener.Start(input);
                return listener;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                trace?.Invoke($"Short reports unavailable: {e.GetType().Name}");
            }
        }
        return null;
    }

    public void Dispose()
    {
        foreach (var item in _listeners.Values) item.Dispose();
        _listeners.Clear();
    }

    private static unsafe bool IsReport(SafeFileHandle handle, int usage, int length, Action<string>? trace,
        int page = 0xff00)
    {
        if (HidD_GetPreparsedData(handle, out nint data) == 0) return false;
        try
        {
            ushort* caps = stackalloc ushort[32]; // HIDP_CAPS
            if (HidP_GetCaps(data, caps) != 0x110000) return false;
            trace?.Invoke($"HID {caps[1]:X4}/{caps[0]:X4}, input={caps[2]}, output={caps[3]}");
            return caps[1] == page && caps[0] == usage && caps[2] == length && caps[3] == length;
        }
        finally { HidD_FreePreparsedData(data); }
    }

    internal static async Task<Device> ReadBatteryAsync(Stream stream, Device device,
        CancellationToken cancel, Action<string>? trace = null, ReceiverEvents? listener = null)
    {
        int version = listener?.LinkVersion ?? 0;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        request.CancelAfter(1500);
        byte target = device.Transport == Transport.Wired ? (byte)0xff : Slot;
        byte software = (byte)Random.Shared.Next(1, 16);
        async Task<byte[]?> Query(byte feature, byte function, ushort requestedFeature = 0)
        {
            byte[] packet = new byte[20];
            packet[0] = 0x11;
            packet[1] = target;
            packet[2] = feature;
            packet[3] = (byte)(function << 4 | software);
            packet[4] = (byte)(requestedFeature >> 8);
            packet[5] = (byte)requestedFeature;
            listener?.Arm(feature, packet[3], request);
            try
            {
                await stream.WriteAsync(packet, request.Token);
                byte[] response = new byte[20];
                while (true)
                {
                    int count = await stream.ReadAsync(response, request.Token);
                    if (count == 0) throw new EndOfStreamException();
                    if (count != 20 || response[0] != 0x11 || response[1] != target) continue;
                    if (response[2] == 0xff && response[3] == feature && response[4] == packet[3])
                    {
                        trace?.Invoke($"HID++ long error {response[5]:X2}");
                        return null;
                    }
                    if (response[2] == feature && response[3] == packet[3]) return response;
                }
            }
            catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
            {
                trace?.Invoke(listener?.Error is byte error
                    ? $"HID++ short error {error:X2}, feature={feature:X2} function={function}"
                    : $"HID++ timeout or link change, feature={feature:X2} function={function}");
                return null;
            }
            finally { listener?.Disarm(); }
        }

        // A failed request alone does not imply a disconnect. Only a wireless
        // link-down notification from the matching receiver confirms it.
        Device Unavailable() => listener?.Link == LinkState.Disconnected
            ? device with { Connection = LinkState.Disconnected } : device;

        var feature = await Query(0, 0, 0x1004);
        if (feature == null || feature[4] == 0) return Unavailable();
        var caps = await Query(feature[4], 0);
        if (caps == null || (caps[5] & 2) == 0) return Unavailable();
        var status = await Query(feature[4], 1);
        if (status == null || status[4] > 100) return Unavailable();
        if (listener != null && listener.LinkVersion != version) return Unavailable();
        listener?.ConfirmReading(version);
        trace?.Invoke($"HID++ 1004: charging state {status[6]}");
        return device with
        {
            Connection = LinkState.Connected,
            Percent = status[4],
            Charging = status[6] switch { 0 or 3 => false, 1 or 2 => true, _ => null },
            ObservedAt = DateTimeOffset.UtcNow
        };
    }

    [LibraryImport("hid.dll")]
    private static partial byte HidD_GetPreparsedData(SafeFileHandle handle, out nint data);
    [LibraryImport("hid.dll")]
    private static partial byte HidD_FreePreparsedData(nint data);
    [LibraryImport("hid.dll")]
    private static unsafe partial int HidP_GetCaps(nint data, ushort* caps);
}
