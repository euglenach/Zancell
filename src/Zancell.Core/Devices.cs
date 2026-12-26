namespace Zancell.Core;

public enum DeviceKind { Other, Headphones, Mouse, Keyboard }
public enum Transport { Bluetooth, Receiver, Wired }
public enum LinkState { Unknown, Connected, Disconnected }

public sealed record Device(
    string Id, string Name, DeviceKind Kind, Transport Transport,
    LinkState Connection, byte? Percent = null, bool? Charging = null,
    DateTimeOffset? ObservedAt = null, bool Stale = false)
{
    public static byte? Validate(int value) => value is >= 0 and <= 100 ? (byte)value : null;

    public Device WithPrevious(Device? previous)
    {
        if (Connection == LinkState.Disconnected)
            return this with { Percent = null, Charging = null, Stale = false, ObservedAt = null };

        if (Percent != null || previous?.Id != Id || previous.Transport != Transport || previous.Percent == null ||
            previous.Connection == LinkState.Disconnected) return this;

        return this with { Percent = previous.Percent, Stale = true, Charging = null, ObservedAt = previous.ObservedAt };
    }
}

public sealed record Indicator(Device Device, DeviceOptions Options)
{
    public string Label => Options.Name ?? Device.Name;

    // A successful confirmation only advances the timestamp. Keep it for later snapshots, without
    // invalidating the current frame unless that timestamp is itself visible as a stale reading.
    public static bool SameReadings(ReadOnlySpan<Device> before, ReadOnlySpan<Device> after)
    {
        if (before.Length != after.Length) return false;
        for (int i = 0; i < before.Length; i++)
        {
            Device a = before[i], b = after[i];
            if (a.Id != b.Id || a.Name != b.Name || a.Kind != b.Kind || a.Transport != b.Transport ||
                a.Connection != b.Connection || a.Percent != b.Percent || a.Charging != b.Charging ||
                a.Stale != b.Stale || (a.Stale && a.ObservedAt != b.ObservedAt)) return false;
        }
        return true;
    }
    public DeviceKind Icon => Options.Icon ?? Device.Kind;
    public bool Low => !Device.Stale && Device.Percent <= Options.Threshold;

    public static Indicator[] Arrange(Device[] devices, AppSettings settings, bool visibleOnly)
    {
        var ordered = new List<Indicator>(devices.Length);
        foreach (var options in settings.Devices)
        {
            foreach (var d in devices)
                if (d.Id == options.Id) { Include(d, options); break; }
        }
        foreach (var d in devices)
            if (!settings.Devices.Any(x => x.Id == d.Id)) Include(d, new(d.Id));
        return ordered.ToArray();

        void Include(Device d, DeviceOptions o)
        {
            if (!visibleOnly || (o.Show && d.Connection != LinkState.Disconnected &&
                (d.Connection == LinkState.Connected || d.Percent != null)))
                ordered.Add(new(d, o));
        }
    }
}
