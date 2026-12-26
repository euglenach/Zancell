using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Zancell.Agent;

namespace Zancell.Tests;

public sealed class ReleaseManifestTests
{
    private const string Id = "Zancell.App";
    private static readonly string[] Entries = ["lib/app/Zancell.Agent.exe", "lib/app/Zancell.Settings.exe",
        "lib/app/libSkiaSharp.dll", "lib/app/Squirrel.exe", "lib/app/sq.version"];

    private static string Feed()
    {
        string hash = Convert.ToHexString(SHA256.HashData("data"u8));
        string files = string.Join(',', Entries.Select(name => $"\"{name}\":\"{hash}\""));
        return $$"""
            {
              "Assets":[{"PackageId":"{{Id}}","Version":"1.2.3","Type":"Full","FileName":"{{Id}}-1.2.3-full.nupkg",
                "SHA1":"{{new string('0', 40)}}","SHA256":"{{hash}}","Size":123}],
              "Zancell":{"BaseVersion":null,"Notes":{"en":"Changes"},"Files":{ {{files}} } }
            }
            """;
    }

    private static byte[] Sign(RSA key, byte[] bytes) =>
        key.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

    [Fact]
    public void OnlyThePinnedKeyAndExactDocumentAreAccepted()
    {
        using var key = RSA.Create(3072);
        using var other = RSA.Create(3072);
        var bytes = Encoding.UTF8.GetBytes(Feed());
        string pin = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        var signature = Sign(key, bytes);
        var result = ReleaseManifest.Read(bytes, signature, pin, Id);
        Assert.Equal("1.2.3", result.Full.Version.ToString());
        Assert.Null(result.Delta);
        Assert.Equal("Changes", result.Notes["en"]);
        Assert.Throws<CryptographicException>(() => ReleaseManifest.Read(bytes, Sign(other, bytes), pin, Id));
        signature[0] ^= 1;
        Assert.Throws<CryptographicException>(() => ReleaseManifest.Read(bytes, signature, pin, Id));
        signature[0] ^= 1;
        bytes[0] ^= 1;
        Assert.Throws<CryptographicException>(() => ReleaseManifest.Read(bytes, signature, pin, Id));
    }

    [Fact]
    public void EvenSignedDocumentsNeedTheRightPackageAndStructure()
    {
        using var key = RSA.Create(3072);
        string pin = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        var source = Feed();
        foreach (string invalid in new[]
        {
            source.Replace(Id, "Other"),
            source.Replace("-full.nupkg", "-delta.nupkg"),
            source.Replace("1.2.3", "1.2.3-beta"),
            source.Replace("1.2.3", "1.2.65535"),
            source.Replace("null", "\"1.1.0\""),
            source.Replace("\"en\"", "\"ja\""),
            source.Replace("Changes", "  "),
            source.Replace("123}", "0}"),
            source.Replace("Squirrel.exe", "missing.exe"),
            source.Replace("\"Files\":{", "\"Files\":{\"../bad\":\"" + new string('A', 64) + "\",")
        })
        {
            var bytes = Encoding.UTF8.GetBytes(invalid);
            var signature = Sign(key, bytes);
            Assert.Throws<InvalidDataException>(() => ReleaseManifest.Read(bytes, signature, pin, Id));
        }
    }

    [Fact]
    public void ReconstructedPackageMustMatchEveryEntryExactlyOnce()
    {
        using var key = RSA.Create(3072);
        var bytes = Encoding.UTF8.GetBytes(Feed());
        var manifest = ReleaseManifest.Read(bytes, Sign(key, bytes), Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()), Id);
        string path = Path.GetTempFileName();
        try
        {
            void Write(IEnumerable<string> names, bool changed = false)
            {
                using var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
                foreach (string name in names)
                {
                    using var output = zip.CreateEntry(name).Open();
                    output.Write(changed && name == "lib/app/Squirrel.exe" ? "oops"u8 : "data"u8);
                }
            }
            Write(Entries.Reverse());
            manifest.VerifyContents(path);
            Write(Entries, true);
            Assert.Throws<InvalidDataException>(() => manifest.VerifyContents(path));
            Write(Entries.Skip(1));
            Assert.Throws<InvalidDataException>(() => manifest.VerifyContents(path));
            Write(Entries.Append(Entries[0]));
            Assert.Throws<InvalidDataException>(() => manifest.VerifyContents(path));
            Write(Entries.Append("lib/app/extra.exe"));
            Assert.Throws<InvalidDataException>(() => manifest.VerifyContents(path));
        }
        finally { File.Delete(path); }
    }
}
