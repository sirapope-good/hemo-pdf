using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hemo.Pdf.Core.Hprp.Table;

/// <summary>Field tree node for Studio data mapper (from adapter schema JSON).</summary>
public sealed class HprpAdapterFieldNode
{
    [JsonPropertyName("path")]
    public string Path { get; init; } = "";

    [JsonPropertyName("label")]
    public string Label { get; init; } = "";

    [JsonPropertyName("type")]
    public string Type { get; init; } = "string";

    [JsonPropertyName("children")]
    public IReadOnlyList<HprpAdapterFieldNode> Children { get; init; } = [];
}

public sealed class HprpAdapterSchema
{
    [JsonPropertyName("dataAdapter")]
    public string DataAdapter { get; init; } = "";

    [JsonPropertyName("displayName")]
    public string DisplayName { get; init; } = "";

    [JsonPropertyName("fields")]
    public IReadOnlyList<HprpAdapterFieldNode> Fields { get; init; } = [];
}
