using Godot;
using KemoCard.Frame.Logging;

namespace KemoCard.Frame.UI;

/// <summary>
/// UI 异步加载上下文（flag、token、预加载资源引用），从 UIVo 中拆出的独立对象。
/// </summary>
public sealed class UILoadContext : IDisposable
{
    private CancellationTokenSource? _loadToken = new();

    public int LoadFlag { get; set; }
    public int PreLoadFlag { get; set; }
    public bool HasMaskLoaded { get; set; }

    /// <summary>加载期间取回的 PreLoadResList 资源引用；持有到下一次冷加载或销毁，避免刚加载即被丢弃。</summary>
    public List<Resource> PreloadedResources { get; } = [];

    public CancellationTokenSource LoadToken
    {
        get => _loadToken ??= new CancellationTokenSource();
        private set => _loadToken = value;
    }

    /// <summary>同一 VO 开始新请求：立即使旧回调失效，再替换取消源。</summary>
    public void BeginRequest()
    {
        IncrementLoadFlag();
        IncrementPreLoadFlag();
        var previous = _loadToken;
        _loadToken = new CancellationTokenSource();
        try
        {
            if (previous is not null)
            {
                CancelToken(previous);
            }
        }
        finally
        {
            previous?.Dispose();
        }
    }

    public void Cancel()
    {
        IncrementLoadFlag();
        IncrementPreLoadFlag();
        if (_loadToken is { } token)
        {
            CancelToken(token);
        }
    }

    /// <summary>
    /// 销毁上下文：失效所有在途回调、释放预加载资源引用并释放底层 CancellationTokenSource。
    /// </summary>
    public void Dispose()
    {
        IncrementLoadFlag();
        IncrementPreLoadFlag();
        PreloadedResources.Clear();
        var token = _loadToken;
        _loadToken = null;
        if (token is null)
        {
            return;
        }

        CancelToken(token);
        try
        {
            token.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static void CancelToken(CancellationTokenSource token)
    {
        try
        {
            token.Cancel();
        }
        catch (ObjectDisposedException) { }
        catch (AggregateException ex) { AppLog.Error($"UI 加载取消回调失败：{ex.Message}", "UI"); }
    }

    public int IncrementLoadFlag() => ++LoadFlag;

    public int IncrementPreLoadFlag() => ++PreLoadFlag;
}
