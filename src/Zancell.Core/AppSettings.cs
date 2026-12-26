namespace Zancell.Core;

public enum Theme { System, Light, Dark }
public enum Placement { Automatic, Tray }
public enum Accent { Auto, Blue, Mint, Amber, Pink, Purple }

public sealed record DeviceOptions(string Id)
{
    public bool Show { get; init; } = true;
    public string? Name { get; init; }
    public DeviceKind? Icon { get; init; }
    public Accent Color { get; init; }
    public int Threshold { get; init; } = 20;
}

public sealed record AppSettings
{
    public const int CurrentSchema = 1;
    public int SchemaVersion { get; init; } = CurrentSchema;
    public string Language { get; init; } = "system";
    public Theme Theme { get; init; }
    public Placement Placement { get; init; }
    public DeviceOptions[] Devices { get; init; } = [];

    public bool SameValues(AppSettings other) => SchemaVersion == other.SchemaVersion && Language == other.Language &&
        Theme == other.Theme && Placement == other.Placement && Devices.AsSpan().SequenceEqual(other.Devices);

    public bool IsValid()
    {
        if (SchemaVersion != CurrentSchema || !Localization.LocalizationService.Languages.Any(x => x.Tag == Language)
            || !Enum.IsDefined(Theme) || !Enum.IsDefined(Placement) || Devices is not { Length: <= 128 })
            return false;

        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (var d in Devices)
        {
            if (d is null || string.IsNullOrWhiteSpace(d.Id) || d.Id.Length > 128 ||
                d.Id.Any(char.IsControl) || !seen.Add(d.Id) || !Enum.IsDefined(d.Color) ||
                (d.Icon.HasValue && !Enum.IsDefined(d.Icon.Value)) || d.Threshold is < 0 or > 100 ||
                (d.Name != null && (string.IsNullOrWhiteSpace(d.Name) || d.Name.Length > 64 || d.Name.Any(char.IsControl))))
                return false;
        }
        return true;
    }

    // Preserve preferences for unplugged devices when editing a visible row.
    public AppSettings Edit(Device[] devices, DeviceOptions value, int move = 0)
    {
        var items = Devices.ToList();
        foreach (var device in devices)
            if (!items.Exists(o => o.Id == device.Id)) items.Add(new(device.Id));
        int index = items.FindIndex(o => o.Id == value.Id);
        if (index == -1) return this;
        items[index] = value;
        if (move is -1 or 1)
        {
            for (int n = index + move; n >= 0 && n < items.Count; n += move)
            {
                if (!devices.Any(d => d.Id == items[n].Id)) continue;
                (items[n], items[index]) = (items[index], items[n]);
                break;
            }
        }
        return this with { Devices = items.ToArray() };
    }
}
