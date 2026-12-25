namespace KemoCard.Frame.Mvc;

/// <summary>
/// 功能内 Model：仅承担本功能数据持有；对外数据变更入口应由对应 Controller 调用。
/// 内部事件通过 <see cref="InternalBus"/> 在功能内通知（Model / Controller / 视图绑定等）。
/// </summary>
public abstract class BaseMod : IDisposable
{
    public string ModId { get; }

    protected BaseMod(string modId)
    {
        ModId = modId;
    }

    public EventDispatcher InternalBus { get; } = new();

    /// <summary>
    /// 派生类完成构造后由组合根显式调用（不在基类构造函数内调用虚方法，避免派生字段尚未初始化）。
    /// </summary>
    public virtual void Init()
    {
    }

    public virtual void Dispose()
    {
        InternalBus.OffAll();
        GC.SuppressFinalize(this);
    }
}
