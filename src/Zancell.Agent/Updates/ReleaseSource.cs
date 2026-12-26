using System.Reflection;
using System.Security.Cryptography;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;
using Zancell.Core;

namespace Zancell.Agent;

internal sealed class ReleaseSource(string key, IFileDownloader? downloader = null)
    : GithubSource(Repository, null, false, downloader)
{
    internal const string Repository = "https://github.com/euglenach/Zancell";
    internal const string Index = "releases.win.json";
#if ZANCELL_UPDATE_TEST
    internal const string Package = "Zancell.Test";
#else
    internal const string Package = "Zancell.App";
#endif
    internal ReleaseManifest Manifest { get; private set; } = null!;

    internal static string? PublicKey => typeof(ReleaseSource).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "UpdatePublicKey")?.Value;

    public override async Task<VelopackAssetFeed> GetReleaseFeed(IVelopackLogger logger, string? appId, string channel,
        Guid? stagingId = null, VelopackAsset? latestLocalRelease = null)
    {
        if (channel != "win" || appId != Package) throw new InvalidDataException();
        var releases = await GetReleases(false);
        var release = releases.FirstOrDefault(r => !r.Prerelease && r.PublishedAt.HasValue)
            ?? throw new InvalidDataException();
        string url = AssetUrl(release, Index);
        var headers = GetRequestHeaders("application/octet-stream");
        byte[] bytes = await Downloader.DownloadBytes(url, headers);
        byte[] signature = await Downloader.DownloadBytes(AssetUrl(release, Index + ".sig"), headers);
        var manifest = ReleaseManifest.Read(bytes, signature, key, Package);
        string prefix = $"{Repository}/releases/download/v{manifest.Full.Version}/";
        if (url != prefix + Index || AssetUrl(release, Index + ".sig") != prefix + Index + ".sig" ||
            AssetUrl(release, manifest.Full.FileName) != prefix + manifest.Full.FileName)
            throw new InvalidDataException();

        Manifest = manifest;
        var full = new GitBaseAsset(manifest.Full, release);
        if (manifest.Delta is { } delta && latestLocalRelease?.Version.ToString() == manifest.BaseVersion &&
            release.Assets!.Any(a => a.Name == delta.FileName) &&
            AssetUrl(release, delta.FileName) == prefix + delta.FileName)
            return new() { Assets = [full, new GitBaseAsset(delta, release)] };
        return new() { Assets = [full] };
    }

    private string AssetUrl(GithubRelease release, string name)
    {
        if (release.Assets?.Count(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)) != 1)
            throw new InvalidDataException();
        string url = GetAssetUrlFromName(release, name);
        if (!url.StartsWith(Repository + "/releases/download/v", StringComparison.Ordinal) ||
            !url.EndsWith("/" + name, StringComparison.Ordinal)) throw new InvalidDataException();
        return url;
    }
}

internal sealed class ReleaseManager(ReleaseSource source) : UpdateManager(source)
{
    private ReleaseManifest Manifest => ((ReleaseSource)Source).Manifest;

    internal async Task<UpdateOffer?> CheckAsync(CancellationToken token, string[]? restartArgs = null)
    {
        if (!IsInstalled || AppId != ReleaseSource.Package || CurrentVersion?.ToString() != AppBuild.Version ||
            Channel != "win") throw new InvalidDataException();
        var plan = await CheckForUpdatesAsync().WaitAsync(token);
        if (plan == null) return null;
        var target = plan.TargetFullRelease;
        if (plan.IsDowngrade || target.Version <= CurrentVersion) throw new InvalidDataException();

        return new(target.Version.ToString(), Manifest.Notes, async (progress, cancel) =>
        {
            string path = Path.Combine(Locator.PackagesDir!, target.FileName);
            if (File.Exists(path))
            {
                // Velopack reuses an existing full package. Don't trust an old or partial cache entry.
                try { Manifest.VerifyContents(path); }
                catch (InvalidDataException) { File.Delete(path); }
            }
            await DownloadUpdatesAsync(plan, progress, cancel);
            cancel.ThrowIfCancellationRequested();
            Manifest.VerifyContents(path);
            return () =>
            {
                // Settings can take time to close. Recheck both inputs at the handoff
                // boundary, including the launcher extracted by Velopack.
                using var package = File.OpenRead(path);
                using var updater = File.OpenRead(Locator.UpdateExePath!);
                if (!Convert.ToHexString(SHA256.HashData(updater)).Equals(Manifest.Files["lib/app/Squirrel.exe"],
                    StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                Manifest.VerifyContents(path);
                WaitExitThenApplyUpdates(target, silent: true, restart: true, restartArgs: restartArgs);
            };
        });
    }

    protected override async Task DownloadAndApplyDeltaUpdates(UpdateInfo updates, string targetFile,
        Action<int> progress, CancellationToken cancelToken)
    {
        await base.DownloadAndApplyDeltaUpdates(updates, targetFile, progress, cancelToken);
        // Reject an invalid reconstruction before Velopack extracts the new Update.exe.
        // The standard fallback then fetches the signed index's full package.
        Manifest.VerifyContents(targetFile);
    }
}
