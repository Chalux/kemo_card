using System.Threading;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>
/// 战斗表现播放的取消上下文：由 <see cref="CombatPresentationDirector"/> 在每次播放期间安装，
/// 经 <see cref="AsyncLocal{T}"/> 流入所有被 await 的表现任务，使重开/关窗时挂起的 Tween/计时器能立即解除。
/// </summary>
internal static class CombatPlaybackContext
{
    private static readonly AsyncLocal<CancellationToken> CurrentToken = new();

    public static CancellationToken Token => CurrentToken.Value;

    public static bool IsCancelled => Token.IsCancellationRequested;

    public static IDisposable Use(CancellationToken token)
    {
        var previous = CurrentToken.Value;
        CurrentToken.Value = token;
        return new Scope(previous);
    }

    private sealed class Scope(CancellationToken previous) : IDisposable
    {
        public void Dispose() => CurrentToken.Value = previous;
    }
}
