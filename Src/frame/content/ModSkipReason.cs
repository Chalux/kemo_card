namespace KemoCard.Frame.Content;

public enum ModSkipReason
{
    InvalidManifest,
    DuplicateModId,
    MissingRequiredDependency,
    CyclicDependency,
    LoadFailed,

    /// <summary>宿主策略拒绝本次重建（例如活动会话进行中禁止热重载）。</summary>
    RebuildRejected,
}