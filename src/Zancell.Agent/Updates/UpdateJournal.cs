using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Zancell.Core;

namespace Zancell.Agent;

// The normal .bak rotates on each edit. Preserve the exact, pre-migration file separately.
internal sealed class UpdateJournal(string path)
{
    private string Pending => path + ".update.json";
    private string Original => path + ".before-update";

    internal void Prepare(AppSettings saved, string target)
    {
        if (!saved.IsValid() || File.Exists(Pending)) throw new InvalidDataException();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] data = File.Exists(path) ? File.ReadAllBytes(path)
            : JsonSerializer.SerializeToUtf8Bytes(saved, ZancellJson.FileFormat.AppSettings);
        Write(Original, data);
        if (!SettingsStore.TryRead(Original, out var copy, out _) || !saved.SameValues(copy!))
            throw new InvalidDataException();
        var stamp = new UpdateStamp(AppBuild.Version, target, Convert.ToHexString(SHA256.HashData(data)));
        Write(Pending, JsonSerializer.SerializeToUtf8Bytes(stamp, JournalJson.Default.UpdateStamp));
    }

    internal void Cancel() => File.Delete(Pending);

    internal UpdateStatus Recover(string version, Func<string> peerVersion)
    {
        if (!File.Exists(Pending)) return UpdateStatus.Idle;
        try
        {
            if (new FileInfo(Pending).Length > 2048 || new FileInfo(Original).Length > Protocol.MaxBytes)
                throw new InvalidDataException();
            var stamp = JsonSerializer.Deserialize(File.ReadAllBytes(Pending), JournalJson.Default.UpdateStamp);
            if (stamp == null || (version != stamp.From && version != stamp.To) || peerVersion() != version)
                throw new InvalidDataException();

            bool rollback = version == stamp.From;
            byte[] data = File.ReadAllBytes(Original);
            if (Convert.ToHexString(SHA256.HashData(data)) != stamp.Hash ||
                !SettingsStore.TryRead(Original, out _, out _)) throw new InvalidDataException();

            // Velopack restarts the prior executable after a failed swap. Keep any
            // migrated file for diagnosis before restoring its previous format.
            if (!SettingsStore.TryRead(path, out _, out bool future) || rollback)
            {
                if (future && !rollback) throw new InvalidDataException();
                if (File.Exists(path) && !File.ReadAllBytes(path).AsSpan().SequenceEqual(data))
                    File.Copy(path, path + ".after-update", true);
                Write(path, data);
            }
            Cancel();
            return rollback ? new(UpdatePhase.Failed, Failure: UpdateFailure.Apply)
                : new(UpdatePhase.Installed, version);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return new(UpdatePhase.Failed, Failure: UpdateFailure.Recovery);
        }
    }

    private static void Write(string destination, byte[] data)
    {
        string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(true);
            }
            File.Move(temp, destination, true);
        }
        finally { File.Delete(temp); }
    }
}

internal sealed record UpdateStamp(string From, string To, string Hash);

[JsonSerializable(typeof(UpdateStamp))]
internal sealed partial class JournalJson : JsonSerializerContext;
