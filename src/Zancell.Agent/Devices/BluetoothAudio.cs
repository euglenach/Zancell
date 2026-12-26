using System.Globalization;
using System.Runtime.InteropServices;
using Zancell.Core;
using static Zancell.Agent.Devices.DeviceRegistry;

namespace Zancell.Agent.Devices;

// Read the HFP battery property belonging to the same Bluetooth device as the paired endpoint.
// The service can be present and retain the last value while the earbuds are in their case.
internal static unsafe partial class BluetoothAudio
{
    private static readonly Key Battery = new(new("104ea319-6ee2-4701-bd47-8ddbf425bbe5"), 2);
    private static readonly Key BatteryTime = new(Battery.Set, 7);

    public static List<Device> Scan()
    {
        var ids = DeviceRegistry.Devices("BTHENUM");
        List<Device> devices = [];
        foreach (var id in ids)
        {
            const string prefix = @"BTHENUM\DEV_";
            if (!id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || id.Length < prefix.Length + 12 ||
                !TryNode(id, out var node)) continue;
            string address = id.Substring(prefix.Length, 12);
            if (!ulong.TryParse(address, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong mac)) continue;
            string? name = Name(node);
            if (string.IsNullOrWhiteSpace(name)) continue;
            var container = Read<Guid>(node, Container, 13);
            foreach (string service in ids)
            {
                if (!service.StartsWith(@"BTHENUM\{0000111E-", StringComparison.OrdinalIgnoreCase) ||
                    !TryNode(service, out uint hfp)) continue;
                var serviceContainer = Read<Guid>(hfp, Container, 13);
                bool sameContainer = container.HasValue && container != Guid.Empty && serviceContainer == container;
                if (!sameContainer && !service.Contains("&" + address + "_", StringComparison.OrdinalIgnoreCase)) continue;

                DeviceInfo info = new() { Size = (uint)sizeof(DeviceInfo), Address = mac };
                var link = BluetoothGetDeviceInfo(0, ref info) == 0
                    ? (info.Connected != 0 ? LinkState.Connected : LinkState.Disconnected)
                    : LinkState.Unknown;
                // Read the timestamp first so an update between the two reads cannot
                // make an already-read, cached level look like a new measurement.
                var fileTime = link == LinkState.Disconnected ? null : Read<long>(hfp, BatteryTime, 16);
                byte? level = link == LinkState.Disconnected ? null : Read<byte>(hfp, Battery, 3);
                if (level > 100) level = null;
                DateTimeOffset? stamp = level.HasValue && fileTime is > 0 and < 2650467743999999999
                    ? DateTimeOffset.FromFileTime(fileTime.Value).ToUniversalTime() : null;
                devices.Add(new(StableId("bt", address.ToUpperInvariant()), name, DeviceKind.Headphones,
                    Transport.Bluetooth, link, level, null, stamp, level.HasValue && (link != LinkState.Connected ||
                    !stamp.HasValue || DateTimeOffset.UtcNow - stamp.Value > TimeSpan.FromHours(2))));
                break;
            }
        }
        return devices;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfo
    {
        public uint Size;
        public ulong Address;
        public uint Class;
        public int Connected, Remembered, Authenticated;
        public fixed ushort SeenAndUsed[16];
        public fixed char Name[248];
    }

    [LibraryImport("bthprops.cpl")]
    private static partial uint BluetoothGetDeviceInfo(nint radio, ref DeviceInfo info);
}
