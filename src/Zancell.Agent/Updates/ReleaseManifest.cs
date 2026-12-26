using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Velopack;

namespace Zancell.Agent;

// Verify the exact feed bytes before trusting any names, notes or package hashes.
internal sealed record ReleaseManifest(VelopackAsset Full, VelopackAsset? Delta, string? BaseVersion,
    Dictionary<string, string> Notes, Dictionary<string, string> Files)
{
    internal static ReleaseManifest Read(byte[] json, byte[] signature, string publicKey, string id)
    {
        if (json.Length is 0 or > 256 * 1024) throw new InvalidDataException();
        using var key = RSA.Create();
        var der = Convert.FromBase64String(publicKey);
        key.ImportSubjectPublicKeyInfo(der, out int read);
        if (read != der.Length || key.KeySize < 3072 ||
            !key.VerifyData(json, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
            throw new CryptographicException();

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var assets = VelopackAssetFeed.FromJson(Encoding.UTF8.GetString(json)).Assets;
        if (assets is not { Length: 1 or 2 } || !root.TryGetProperty("Zancell", out var metadata))
            throw new InvalidDataException();

        var full = Array.Find(assets, a => a.Type == VelopackAssetType.Full);
        var delta = Array.Find(assets, a => a.Type == VelopackAssetType.Delta);
        if (full?.Version == null || (assets.Length == 2) != (delta != null)) throw new InvalidDataException();
        string version = full.Version.ToString();
        if (!Stable(version, out var target)) throw new InvalidDataException();
        foreach (var asset in assets)
        {
            string suffix = asset.Type == VelopackAssetType.Full ? "full" : "delta";
            if (asset.PackageId != id || asset.Version?.ToString() != version ||
                asset.FileName != $"{id}-{version}-{suffix}.nupkg" || !Hash(asset.SHA256) ||
                asset.Size is <= 0 or > 256 * 1024 * 1024)
                throw new InvalidDataException();
        }

        string? previous = metadata.TryGetProperty("BaseVersion", out var value) ? value.GetString() : null;
        if ((delta != null) != (previous != null) ||
            (previous != null && (!Stable(previous, out var from) || from >= target)))
            throw new InvalidDataException();
        var notes = ReadMap(metadata, "Notes", 16, 4096);
        if (!notes.ContainsKey("en")) throw new InvalidDataException();
        var files = ReadMap(metadata, "Files", 64, 64);
        if (!files.ContainsKey("lib/app/Zancell.Agent.exe") || !files.ContainsKey("lib/app/Zancell.Settings.exe") ||
            !files.ContainsKey("lib/app/libSkiaSharp.dll") || !files.ContainsKey("lib/app/Squirrel.exe") ||
            !files.ContainsKey("lib/app/sq.version") || files.Values.Any(x => !Hash(x))) throw new InvalidDataException();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in files.Keys)
            if (!paths.Add(name) || name.Contains('\\') || name.Contains(':') ||
                name.Split('/').Any(segment => segment is "" or "." or ".."))
                throw new InvalidDataException();
        return new(full, delta, previous, notes, files);
    }

    private static bool Stable(string value, out Version? parsed) =>
        Version.TryParse(value, out parsed) && parsed.Major < 65535 && parsed.Minor < 65535 &&
        parsed.Build is >= 0 and < 65535 && parsed.Revision < 0 && parsed.ToString() == value;

    private static bool Hash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static Dictionary<string, string> ReadMap(JsonElement parent, string name, int count, int length)
    {
        if (!parent.TryGetProperty(name, out var map) || map.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException();
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        foreach (var item in map.EnumerateObject())
        {
            if (item.Value.ValueKind != JsonValueKind.String || item.Value.GetString() is not { } text ||
                string.IsNullOrWhiteSpace(text) || text.Length > length || item.Name.Length is 0 or > 128 ||
                result.Count >= count || !result.TryAdd(item.Name, text)) throw new InvalidDataException();
        }
        return result;
    }

    // Delta reconstruction can change ZIP compression and timestamps. Authenticate every
    // uncompressed entry, including the updater, and reject extra or duplicate paths.
    internal void VerifyContents(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var remaining = new Dictionary<string, string>(Files, StringComparer.Ordinal);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            if (!remaining.Remove(entry.FullName, out var hash) ||
                entry.Length > 256 * 1024 * 1024 || (total += entry.Length) > 512 * 1024 * 1024)
                throw new InvalidDataException();
            using var stream = entry.Open();
            if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
        }
        if (remaining.Count != 0) throw new InvalidDataException();
    }
}
