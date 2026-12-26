using System.Globalization;
using System.Resources;

namespace Zancell.Core.Localization;

public sealed class LocalizationService
{
    private readonly ResourceManager _resources;
    private readonly CultureInfo _system;
    private CultureInfo _ui;

    public LocalizationService(CultureInfo? system = null, ResourceManager? resources = null)
    {
        _resources = resources ?? Strings.ResourceManager;
        _system = system ?? CultureInfo.CurrentUICulture;
        _ui = CultureInfo.GetCultureInfo(Resolve("system"));
    }

    // Register each new neutral language once, with its endonym resource key.
    public static IReadOnlyList<(string Tag, string NameKey)> Languages { get; } =
        Array.AsReadOnly<(string, string)>([("system", nameof(Strings.Auto)),
            ("en", nameof(Strings.English)), ("ja", nameof(Strings.Japanese))]);

    public string Language => _ui.Name;
    public event Action? Changed;

    public string Resolve(string choice)
    {
        if (choice == "system")
        {
            for (var culture = _system; culture.Name.Length > 0; culture = culture.Parent)
                if (Languages.Any(x => x.Tag == culture.Name)) return culture.Name;
        }
        else if (Languages.Any(x => x.Tag == choice)) return choice;
        return "en";
    }

    public bool Apply(string choice)
    {
        var language = Resolve(choice);
        if (Language == language) return false;
        _ui = CultureInfo.GetCultureInfo(language);
        Changed?.Invoke();
        return true;
    }

    public string this[string key]
    {
        get
        {
            string? value = _resources.GetString(key, _ui);
            if (string.IsNullOrWhiteSpace(value))
                value = _resources.GetString(key, CultureInfo.InvariantCulture);
            return !string.IsNullOrWhiteSpace(value) ? value : throw new MissingManifestResourceException(key);
        }
    }

    public string Format(string key, params ReadOnlySpan<object?> args) =>
        string.Format(CultureInfo.CurrentCulture, this[key], args);

    public string Percent(int? level) => level is >= 0 and <= 100
        ? Format(nameof(Strings.Battery), level / 100d) : this[nameof(Strings.UnknownMark)];

    public string Label(Indicator row) => string.IsNullOrEmpty(row.Label) ? Kind(row.Device.Kind) : row.Label;

    public string Kind(DeviceKind kind) => this[kind switch
    {
        DeviceKind.Headphones => nameof(Strings.Headphones),
        DeviceKind.Mouse => nameof(Strings.Mouse),
        DeviceKind.Keyboard => nameof(Strings.Keyboard),
        _ => nameof(Strings.Other)
    }];

    public string Status(Indicator row) => this[row.Device switch
    {
        { Connection: LinkState.Disconnected } => nameof(Strings.Offline),
        { Stale: true } => nameof(Strings.Stale),
        { Connection: LinkState.Unknown } => nameof(Strings.Unconfirmed),
        { Percent: null } => nameof(Strings.BatteryUnknown),
        { Charging: true } => nameof(Strings.Charging),
        _ when row.Low => nameof(Strings.Low),
        _ => nameof(Strings.Connected)
    }];
}
