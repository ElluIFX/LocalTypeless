using System.Text.Json;
using System.Text.Json.Serialization;

namespace LocalTypeless.Core;

public sealed record InputHostBindingDto(int Id, Hotkey Shortcut, bool CopyOnDoubleTap = false);

public enum InputHostAction
{
    PrepareRecording, PrepareRecordingWithTarget, DiscardRecording, StartRecording, StopRecording, CancelRecording, CopyLastTranscript
}

public sealed record InputHostCommand(
    string Type,
    InputHostBindingDto[]? Bindings = null,
    int? HoldThresholdMilliseconds = null,
    bool? IsSuspended = null,
    bool? CancelEnabled = null,
    int Id = 0,
    long Timestamp = 0);

public sealed record InputHostEvent(
    string Type,
    int Id = 0,
    bool Down = false,
    long Timestamp = 0,
    uint Key = 0,
    bool Available = false,
    long Revision = 0,
    int Pid = 0,
    bool IsElevated = false,
    InputHostAction? Action = null);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(InputHostCommand))]
[JsonSerializable(typeof(InputHostEvent))]
[JsonSerializable(typeof(InputHostBindingDto))]
public sealed partial class InputHostJsonContext : JsonSerializerContext;

public static class InputHostProtocol
{
    public const int HeartbeatIntervalMs = 500;
    public const int MissedHeartbeatsLimit = 4;
    public const int HostReadTimeoutMs = 3000;

    public static string GetPipeName(int sessionId, int parentPid) =>
        $"LocalTypeless.InputHost.v1.{sessionId}.{parentPid}";

    public static string SerializeCommand(InputHostCommand command) =>
        JsonSerializer.Serialize(command, InputHostJsonContext.Default.InputHostCommand);

    public static InputHostCommand? DeserializeCommand(string line) =>
        JsonSerializer.Deserialize(line, InputHostJsonContext.Default.InputHostCommand);

    public static string SerializeEvent(InputHostEvent evt) =>
        JsonSerializer.Serialize(evt, InputHostJsonContext.Default.InputHostEvent);

    public static InputHostEvent? DeserializeEvent(string line) =>
        JsonSerializer.Deserialize(line, InputHostJsonContext.Default.InputHostEvent);
}
