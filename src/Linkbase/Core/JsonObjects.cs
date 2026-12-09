using System.Text.Json.Nodes;

namespace Linkbase.Core;

public static class JsonObjects
{
    // The JSON object in some stored text, or an empty one when there is no text or it holds anything else. Stored values and
    // summaries are objects, so this only matters for a row written by hand.
    public static JsonObject Parse(string? json) => (json is null ? null : JsonNode.Parse(json)) as JsonObject ?? [];
}
