using System.Text.Json;
using Zancell.Core;

namespace Zancell.Agent;

// Only Agent writes this file. A damaged or unsupported file must survive startup.
internal sealed class SettingsStore(string path, Action<int>? reportWriteFailure = null)
{
    private string Backup => path + ".bak";
    internal string FilePath => path;
    internal bool ReadOnly { get; private set; }
    internal AppSettings Current { get; private set; } = new();
    internal long Revision { get; private set; }

    internal void Protect() => ReadOnly = true;

    public void Load()
    {
        if (!TryRead(path, out var result, out bool future))
        {
            if (!File.Exists(path) && !File.Exists(Backup) && !future) return;
            ReadOnly = true;
            if (!future) TryRead(Backup, out result, out _);
        }
        if (result is not null) Current = result;
    }

    internal static bool TryRead(string file, out AppSettings? result, out bool future)
    {
        future = false;
        result = null;
        try
        {
            using var stream = File.OpenRead(file);
            if (stream.Length > Protocol.MaxBytes) return false;
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            if (doc.RootElement.TryGetProperty("schemaVersion", out var version) &&
                (!version.TryGetInt32(out int n) || n > AppSettings.CurrentSchema))
            {
                future = true;
                return false;
            }
            var parsed = doc.Deserialize(ZancellJson.FileFormat.AppSettings);
            if (parsed is null) return false;
            if (parsed.SchemaVersion == 0) parsed = parsed with { SchemaVersion = AppSettings.CurrentSchema };
            if (!parsed.IsValid()) return false;
            result = parsed;
            return true;
        }
        catch (Exception e) when (e is JsonException or IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public Problem Commit(AppSettings? next, long expected)
    {
        if (ReadOnly) return Problem.ReadOnly;
        if (expected != Revision) return Problem.Conflict;
        if (next is null || !next.IsValid()) return Problem.Invalid;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, next, ZancellJson.FileFormat.AppSettings);
                file.Flush(flushToDisk: true);
            }
            if (File.Exists(path)) Replace(temp);
            else File.Move(temp, path);
            Current = next;
            Revision++;
            return Problem.None;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            reportWriteFailure?.Invoke(e.HResult);
            return Problem.SaveFailed;
        }
    }

    // ReplaceFile guarantees both names are unchanged for error 1175.
    // A short-lived reader of the previous backup can trigger this error.
    // The single pipe worker owns the write, outside the UI and state locks.
    private void Replace(string temp)
    {
        const int unableToRemoveReplaced = unchecked((int)0x80070497);
        ReadOnlySpan<int> delays = [10, 30, 80, 160];
        for (int retry = 0; ; ++retry)
        {
            try
            {
                File.Replace(temp, path, Backup);
                return;
            }
            catch (IOException e) when (e.HResult == unableToRemoveReplaced && retry < delays.Length)
            {
                reportWriteFailure?.Invoke(e.HResult);
                Thread.Sleep(delays[retry]);
            }
        }
    }
}
