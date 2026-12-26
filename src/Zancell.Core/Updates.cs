using System.Text.Json.Serialization;

namespace Zancell.Core;

public static class AppBuild
{
    public static string Version { get; } = typeof(AppBuild).Assembly.GetName().Version!.ToString(3);
}

public enum UpdatePhase { Idle, Unavailable, Checking, Current, Available, Downloading, Preparing, Failed, Installed }
public enum UpdateFailure { None, Connection, Verification, Storage, SettingsOpen, Apply, Recovery }

// The notes are the original release document, never translated UI or executable markup.
public sealed record UpdateStatus(UpdatePhase Phase, string? Version = null, int? Progress = null,
    UpdateFailure Failure = UpdateFailure.None, Dictionary<string, string>? Notes = null)
{
    public static readonly UpdateStatus Idle = new(UpdatePhase.Idle);

    [JsonIgnore] public bool Busy => Phase is UpdatePhase.Checking or UpdatePhase.Downloading or UpdatePhase.Preparing;
    [JsonIgnore] public bool Applying => Phase is UpdatePhase.Downloading or UpdatePhase.Preparing;

    public string ReleaseNotes(string language) =>
        Notes != null && Notes.TryGetValue(language, out var body) && !string.IsNullOrWhiteSpace(body)
            ? body : Notes?.GetValueOrDefault("en") ?? "";
}
