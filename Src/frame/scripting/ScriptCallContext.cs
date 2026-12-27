namespace KemoCard.Frame.Scripting;

public class ScriptCallContext
{
    public required int Seed { get; init; }

    public required string StreamKey { get; init; }

    public required IContentLookup Registry { get; init; }

    /// <summary>只通过标量 JSON 传递宿主扩展，不向脚本暴露托管对象。</summary>
    public virtual IReadOnlyDictionary<string, int>? IntegerFields => null;

    /// <summary>可选预序列化扩展字段 JSON（供零分配热路径覆盖，避免每次调用反射序列化字典）。</summary>
    public virtual string? IntegerFieldsJson => null;

    public string? CallerId { get; init; }
}