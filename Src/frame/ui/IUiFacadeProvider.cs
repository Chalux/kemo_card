namespace KemoCard.Frame.UI;

/// <summary>
/// 按归属解析功能 Mod 暴露给<b>自家界面</b>的门面。
/// </summary>
/// <remarks>
/// <para>由组合根实现并注入 <see cref="UIManager"/>。
/// 之所以做成"提供者"而不是让功能模块实例直接暴露，是因为会话级功能模块可能按局重建
/// ，而界面注册只在启动期发生一次——动态解析可确保界面每次拿到当前会话的门面。</para>
/// <para>界面侧统一经 <c>BaseWin.Facade&lt;TFacade&gt;()</c> 取用，避免直接依赖组合根全局服务。</para>
/// </remarks>
public interface IUiFacadeProvider
{
    /// <summary>
    /// 解析指定功能 Mod 的门面。
    /// </summary>
    /// <param name="ownerModId">功能 Mod 的 id（来自 <c>UIVo.OwnerModId</c>）。</param>
    /// <returns>该功能的门面实例；无此功能或无门面时返回 <c>null</c>。</returns>
    object? ResolveUiFacade(string ownerModId);
}