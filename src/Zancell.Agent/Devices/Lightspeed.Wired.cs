using System.Buffers.Binary;
using System.Globalization;
using Zancell.Core;
using static Zancell.Agent.Devices.DeviceRegistry;

namespace Zancell.Agent.Devices;

internal sealed partial class Lightspeed
{
    private const string WiredMouse = @"USB\VID_046D&PID_C09A\";
    private const string WiredInterface = @"HID\VID_046D&PID_C09A&MI_02&COL02\";

    internal static bool TryWiredUnit(string instance, out uint unit)
    {
        unit = 0;
        return instance.Length == WiredMouse.Length + 8 &&
            instance.StartsWith(WiredMouse, StringComparison.OrdinalIgnoreCase) &&
            uint.TryParse(instance.AsSpan(WiredMouse.Length), NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out unit) && unit is not (0 or uint.MaxValue);
    }

    private static Dictionary<uint, (Guid Container, string Name)>? FindWired(string[] usb)
    {
        Dictionary<uint, (Guid, string)>? result = null;
        foreach (string instance in usb)
        {
            if (!TryWiredUnit(instance, out uint unit) || !TryNode(instance, out uint node) ||
                Name(node) is not string name || !name.Contains("PRO 2 LIGHTSPEED", StringComparison.OrdinalIgnoreCase) ||
                Read<Guid>(node, Container, 13) is not Guid container || container == Guid.Empty) continue;

            (result ??= []).TryAdd(unit, (container, name));
        }
        return result;
    }

    private static async Task<uint?> PairedUnitAsync(string[] interfaces, Guid receiver, Stream replies,
        CancellationToken token, Action<string>? trace)
    {
        foreach (var path in Paths(interfaces, Events, receiver))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var output = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 1, true);
                if (!IsReport(output.SafeFileHandle, 1, 7, trace)) continue;
                return await ReadPairedUnitAsync(output, replies, token);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                trace?.Invoke($"Pairing information unavailable: {e.GetType().Name}");
            }
        }
        return null;
    }

    // The receiver takes a short read-register request and returns extended pairing
    // information on the long collection. Never use the product name as a pairing key.
    internal static async Task<uint?> ReadPairedUnitAsync(Stream output, Stream replies, CancellationToken cancel)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        request.CancelAfter(300);
        byte[] query = [0x10, 0xff, 0x83, 0xb5, 0x30 + Slot - 1, 0, 0];
        try
        {
            await output.WriteAsync(query, request.Token);
            byte[] reply = new byte[20];
            while (true)
            {
                int count = await replies.ReadAsync(reply, request.Token);
                if (count == 0) return null;
                if (count != 20 || reply[0] != 0x11 || !reply.AsSpan(1, 4).SequenceEqual(query.AsSpan(1, 4)))
                    continue;
                uint unit = BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(5));
                return unit is 0 or uint.MaxValue ? null : unit;
            }
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return null; }
    }

    private static async Task<Device> ReadWiredAsync(string[] interfaces, Guid container, Device mouse,
        CancellationToken token, Action<string>? trace)
    {
        var wired = mouse with { Transport = Transport.Wired, Connection = LinkState.Connected };
        foreach (var path in Paths(interfaces, WiredInterface, container))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite, 1, true);
                if (!IsReport(stream.SafeFileHandle, 0x0302, 20, trace, 0xff43)) continue;
                return await ReadBatteryAsync(stream, wired, token, trace);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                trace?.Invoke($"Wired battery unavailable: {e.GetType().Name}");
            }
        }
        return wired;
    }
}
