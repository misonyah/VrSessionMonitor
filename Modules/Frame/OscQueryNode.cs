using System.Text.Json;

namespace VrSessionMonitor.Modules.Frame;

/// <summary>Reads the value of one VRChat OSCQuery node (<c>{"VALUE":[x], ...}</c>).</summary>
public static class OscQueryNode
{
    /// <summary>Reads the first VALUE of an OSCQuery node as an int; null when absent or malformed.</summary>
    public static int? ParseInt(string json) =>
        FirstValue(json) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var i) ? i : null;

    /// <summary>Reads the first VALUE of an OSCQuery node as a bool (numbers count as non-zero = true);
    /// null when absent or malformed.</summary>
    public static bool? ParseBool(string json) => FirstValue(json) switch
    {
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.False } => false,
        { ValueKind: JsonValueKind.Number } n => n.GetDouble() != 0,
        _ => null,
    };

    private static JsonElement? FirstValue(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("VALUE", out var arr)
                || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() == 0)
                return null;
            return arr[0].Clone();
        }
        catch (JsonException) { return null; }
    }
}
