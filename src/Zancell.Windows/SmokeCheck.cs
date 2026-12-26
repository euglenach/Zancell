using System.Globalization;
using System.Resources;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Zancell.Core;
using Zancell.Core.Localization;

namespace Zancell.Windows;

public static class SmokeCheck
{
    public static void Verify(bool settings)
    {
        if (RuntimeFeature.IsDynamicCodeSupported) throw new InvalidOperationException();
        var text = new LocalizationService(CultureInfo.GetCultureInfo("ja-JP"));
        string japanese = text[nameof(Strings.Settings)];
        text.Apply("en");
        string english = text[nameof(Strings.Settings)];
        if (english == japanese || !text.Apply("system") || japanese != text[nameof(Strings.Settings)])
            throw new MissingManifestResourceException();
        var fallback = new LocalizationService(CultureInfo.GetCultureInfo("ja-JP"), new FallbackFixture());
        if (fallback[nameof(Strings.Settings)] != english || fallback[nameof(Strings.Exit)] !=
            Strings.ResourceManager.GetString(nameof(Strings.Exit), CultureInfo.InvariantCulture))
            throw new MissingManifestResourceException();
        AppSettings value = new() { Language = "ja", Devices = [new("test") { Name = japanese }] };
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(value, ZancellJson.FileFormat.AppSettings);
        if (JsonSerializer.Deserialize(json, ZancellJson.FileFormat.AppSettings)?.Devices[0].Name != japanese)
            throw new JsonException();
        if ((Native.GetModuleHandleW("libSkiaSharp.dll") != 0) != settings)
            throw new InvalidOperationException();
    }

    private sealed class FallbackFixture : ResourceManager
    {
        public override string? GetString(string name, CultureInfo? culture) =>
            culture?.Name == "ja" ? name == nameof(Strings.Settings) ? " " : null
                : Strings.ResourceManager.GetString(name, culture);
    }
}
