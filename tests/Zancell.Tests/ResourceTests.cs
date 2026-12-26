using System.Globalization;
using System.Resources;
using System.Text;
using System.Xml.Linq;
using Zancell.Core.Localization;

namespace Zancell.Tests;

public sealed class ResourceTests
{
    private static Dictionary<string, string> Load(string path)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var data in XDocument.Load(path).Root!.Elements("data"))
        {
            string name = (string?)data.Attribute("name") ?? "";
            string value = (string?)data.Element("value") ?? "";
            Assert.True(!string.IsNullOrWhiteSpace(name) && values.TryAdd(name, value), $"{path}: duplicate key '{name}'");
            Assert.False(string.IsNullOrWhiteSpace(value), $"{path}: empty '{name}'");
            Assert.True(IsValid(value), $"{path}: invalid composite format in '{name}'");
        }
        Assert.NotEmpty(values);
        return values;
    }

    private static bool IsValid(string s)
    {
        try { CompositeFormat.Parse(s); return true; }
        catch (FormatException) { return false; }
    }

    // Validation is performed by the framework. Compare complete placeholders as a multiset.
    private static string[] Arguments(string text)
    {
        List<string> slots = [];
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '{') continue;
            if (text[i + 1] == '{') { i++; continue; }
            int end = text.IndexOf('}', i + 1);
            slots.Add(text[(i + 1)..end]);
            i = end;
        }
        return slots.Order(StringComparer.Ordinal).ToArray();
    }

    private static void Compare(string path, Dictionary<string, string> baseline)
    {
        var entries = Load(path);
        foreach (string key in baseline.Keys.Union(entries.Keys))
        {
            Assert.True(entries.ContainsKey(key), $"{path}: missing '{key}'");
            Assert.True(baseline.ContainsKey(key), $"{path}: extra '{key}'");
            Assert.True(Arguments(baseline[key]).SequenceEqual(Arguments(entries[key])),
                $"{path}: different arguments for '{key}'");
        }
    }

    [Fact]
    public void TranslationsMatchTheNeutralResource()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "Resources");
        var en = Load(Path.Combine(root, "Strings.resx"));
        var paths = Directory.GetFiles(root, "Strings.*.resx");
        Assert.Contains(Path.Combine(root, "Strings.ja.resx"), paths);
        foreach (var language in LocalizationService.Languages)
        {
            Assert.True(en.ContainsKey(language.NameKey), $"Missing language name: {language.NameKey}");
            if (language.Tag is not ("system" or "en"))
                Assert.Contains(Path.Combine(root, $"Strings.{language.Tag}.resx"), paths);
        }
        foreach (string path in paths) Compare(path, en);
    }

    [Theory]
    [InlineData("<data name='Other'><value>{0}</value></data>")]
    [InlineData("<data name='K'><value>{0:P0}</value></data><data name='K'><value>{0:P0}</value></data>")]
    [InlineData("<data name='K'><value>{0:P0}</value></data><data name='Other'><value>ok</value></data>")]
    [InlineData("<data name='K'><value> </value></data>")]
    [InlineData("<data name='K'><value>{1:P0}</value></data>")]
    [InlineData("<data name='K'><value>{0:P1}</value></data>")]
    [InlineData("<data name='K'><value>{0</value></data>")]
    public void MalformedTranslationsFail(string xml)
    {
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, $"<root>{xml}</root>");
            Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => Compare(path, new() { ["K"] = "{0:P0}" }));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ReorderingAndEscapesAreAllowed() =>
        Assert.Equal(Arguments("{1} {{abc}} {0:P0}"), Arguments("{{{0:P0}}} {1}"));

    [Fact]
    public void SwitchingLanguagePreservesRegionAndOnlyRaisesRealChanges()
    {
        var culture = CultureInfo.CurrentCulture;
        var text = new LocalizationService(CultureInfo.GetCultureInfo("ja-JP"));
        int count = 0;
        text.Changed += () => count++;
        Assert.Equal("設定", text[nameof(Strings.Settings)]);
        Assert.False(text.Apply("ja"));
        Assert.True(text.Apply("en"));
        Assert.Equal("Settings", text[nameof(Strings.Settings)]);
        Assert.True(text.Apply("system"));
        Assert.Equal(2, count);
        Assert.Equal(culture, CultureInfo.CurrentCulture);
        Assert.Equal(0.30.ToString("P0", culture), text.Percent(30));
        Assert.Equal("en", new LocalizationService(CultureInfo.GetCultureInfo("fr-FR")).Language);
    }

    [Fact]
    public void EmptyOrMissingKeysUseEnglish()
    {
        var text = new LocalizationService(CultureInfo.GetCultureInfo("ja-JP"), new IncompleteResources());
        Assert.Equal("English", text["blank"]);
        Assert.Equal("English", text["missing"]);
    }

    private sealed class IncompleteResources : ResourceManager
    {
        public override string? GetString(string name, CultureInfo? culture) =>
            culture?.Name == "ja" ? (name == "blank" ? " " : null) : "English";
    }
}
