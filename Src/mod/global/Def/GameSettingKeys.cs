namespace KemoCard.Mod.Global.Def;

/// <summary>游戏内行为类设置键（非显示 / 音频 / 语言）。</summary>
public static class GameSettingKeys
{
    /// <summary>不弹出“未发射弹珠即提前结束”的确认提示；默认关闭（即默认弹出）。</summary>
    public const string SuppressMarbleEndPrompt = "game.suppress_marble_end_prompt";

    public const bool DefaultSuppressMarbleEndPrompt = false;
}
