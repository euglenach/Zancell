using System.Buffers.Binary;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Zancell.Core;

public enum MessageType
{
    Invalid, GetSnapshot, Snapshot, UpdateSettings, SettingsChanged, DevicesChanged, Exit, Error, OpenDevice,
    OpenUpdates, CheckForUpdates, UpdateStateChanged, ApplyUpdate, DeferUpdate
}
public enum Problem { None, Invalid, Conflict, ReadOnly, SaveFailed, Incompatible }

public sealed record Message(MessageType Type)
{
    public const int Version = 3;
    public static Message Hello => new(MessageType.GetSnapshot) { AppVersion = AppBuild.Version };
    [JsonRequired] public int ProtocolVersion { get; init; } = Version;
    public string? AppVersion { get; init; }
    public UpdateStatus? Update { get; init; }
    public string? TargetVersion { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ShowUpdates { get; init; }
    public int RequestId { get; init; }
    public long Revision { get; init; }
    public AppSettings? Settings { get; init; }
    public Device[]? Devices { get; init; }
    public string? DeviceId { get; init; }
    public string? Language { get; init; }
    public Problem Error { get; init; }
    public bool InTray { get; init; }
    public bool ReadOnly { get; init; }
    public bool Demo { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(Message))]
public partial class ZancellJson : JsonSerializerContext
{
    public static ZancellJson FileFormat { get; }

    static ZancellJson() => FileFormat =
        new(new JsonSerializerOptions(Default.Options)
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
        });
}

public static class Protocol
{
    public const int MaxBytes = 512 * 1024;

    public static async ValueTask WriteAsync(Stream stream, Message message, CancellationToken cancel)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, ZancellJson.Default.Message);
        if (payload.Length > MaxBytes) throw new InvalidDataException();
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        await stream.WriteAsync(header, cancel).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancel).ConfigureAwait(false);
    }

    public static async ValueTask<Message> ReadAsync(Stream stream, CancellationToken cancel)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, cancel).ConfigureAwait(false);
        int size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size is <= 0 or > MaxBytes) throw new InvalidDataException();
        byte[] payload = GC.AllocateUninitializedArray<byte>(size);
        await stream.ReadExactlyAsync(payload, cancel).ConfigureAwait(false);
        var result = JsonSerializer.Deserialize(payload, ZancellJson.Default.Message);
        if (result is null || result.Type == MessageType.Invalid || !Enum.IsDefined(result.Type))
            throw new InvalidDataException();
        return result;
    }
}
