using System.Text.Json;

namespace MetaApp.Tools.Pictures;

/// <summary>What the engine says about a picture it is making.</summary>
/// <param name="StageSeconds">Since the current stage began.</param>
/// <param name="Seconds">In all.</param>
internal sealed record Job(string Status, string Stage, int Done, double StageSeconds, double Seconds, string Error, byte[]? Preview, byte[]? Image)
{
    public static Job Read(JsonElement json)
    {
        static JsonElement? Get(JsonElement? from, string name) =>
            from is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;
        var progress = Get(json, "progress");
        var images = Get(Get(json, "result"), "images");
        return new(Get(json, "status")?.GetString() ?? "", Get(progress, "stage")?.GetString() ?? "", Get(progress, "completed")?.GetInt32() ?? 0,
            (Get(progress, "stage_elapsed_ms")?.GetDouble() ?? 0) / 1000, (Get(progress, "elapsed_ms")?.GetDouble() ?? 0) / 1000,
            Get(Get(json, "error"), "message")?.GetString() ?? "", Get(Get(json, "preview"), "b64_json")?.GetBytesFromBase64(),
            images is { } list && list.GetArrayLength() > 0 ? list[0].GetProperty("b64_json").GetBytesFromBase64() : null);
    }
}
