namespace KemoCard.Frame.Mvc;

/// <summary>
/// 功能 Controller：封装对 Model 的读写与加工；业务与界面逻辑应通过本类公开 API 访问，避免直接操作 Model 字段。
/// </summary>
/// <typeparam name="TModel">与本功能绑定的 Model 类型。</typeparam>
public abstract class BaseController<TModel>(TModel model) : IDisposable, IEventBusProvider where TModel : BaseMod
{
    protected TModel Model { get; } = model;

    protected EventDispatcher InternalBus => Model.InternalBus;

    EventDispatcher IEventBusProvider.EventBus => InternalBus;

    private bool _disposed;

    public virtual void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            OnDispose();
        }
        finally
        {
            if (InternalBus.HasCaller(this))
                InternalBus.OffCaller(this);
            if (GlobalEvents.Bus.HasCaller(this))
                GlobalEvents.Bus.OffCaller(this);
            GC.SuppressFinalize(this);
        }
    }

    /// <summary>派生类释放自身资源（订阅解除仍由基类统一按 caller 清理）。</summary>
    protected virtual void OnDispose()
    {
    }
}
