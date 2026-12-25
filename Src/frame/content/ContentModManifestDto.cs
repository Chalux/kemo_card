using System.Text.Json.Serialization;

namespace KemoCard.Frame.Content;

public sealed class ContentModManifestDto
{
    private string _modId = "";
    private string _displayName = "";
    private string _version = "1.0.0";
    private ContentModDependenciesDto _dependencies = new();
    private string _contentRoot = "content";

    [JsonPropertyName("modId")]
    public string ModId
    {
        get => _modId;
        init => _modId = value ?? "";
    }

    [JsonPropertyName("displayName")]
    public string DisplayName
    {
        get => _displayName;
        init => _displayName = value ?? "";
    }

    [JsonPropertyName("version")]
    public string Version
    {
        get => _version;
        init => _version = value ?? "1.0.0";
    }

    [JsonPropertyName("loadOrder")]
    public int LoadOrder { get; init; }

    [JsonPropertyName("dependencies")]
    public ContentModDependenciesDto Dependencies
    {
        get => _dependencies;
        init => _dependencies = value ?? new();
    }

    [JsonPropertyName("contentRoot")]
    public string ContentRoot
    {
        get => _contentRoot;
        init => _contentRoot = string.IsNullOrWhiteSpace(value) ? "content" : value;
    }
}

public sealed class ContentModDependenciesDto
{
    private List<string> _required = [];
    private List<string> _optional = [];

    [JsonPropertyName("required")]
    public List<string> Required
    {
        get => _required;
        init => _required = value ?? [];
    }

    [JsonPropertyName("optional")]
    public List<string> Optional
    {
        get => _optional;
        init => _optional = value ?? [];
    }
}
