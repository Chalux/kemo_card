using Godot;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Global.Ui.Themes;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 主动技分段蓄力条：纯 <see cref="_Draw"/> 绘出累计档位刻度与进度，
/// 区分「蓄力中（紫蓝）/ 可释放（琥珀金）/ 满档（亮金）」。
/// </summary>
public partial class SkillChargeBarCmp : Control
{
    private int _counter;
    private int _cap;
    private int _castableTier = -1;
    private int[] _thresholds = [];

    public SkillChargeBarCmp()
    {
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public void Bind(CharacterBattleInstance character)
    {
        ArgumentNullException.ThrowIfNull(character);

        if (character.ActiveSkillChain.Count == 0 || character.SkillCounterCap <= 0)
        {
            // 保持占位与固定高度，避免切换角色时触发 ActorInfoCmp / FitScaleBox 高度抖动。
            _counter = 0;
            _cap = 0;
            _castableTier = -1;
            _thresholds = [];
            QueueRedraw();
            return;
        }

        _counter = Math.Max(0, character.SkillCounter);
        _cap = Math.Max(1, character.SkillCounterCap);
        _castableTier = character.ResolveCastableTier();

        var count = character.ActiveSkillChain.Count;
        if (_thresholds.Length != count)
            _thresholds = new int[count];
        var cumulative = 0;
        for (var i = 0; i < count; i++)
        {
            cumulative += Math.Max(0, character.ActiveSkillChain[i].Cooldown);
            _thresholds[i] = cumulative;
        }

        QueueRedraw();
    }

    public override void _Draw()
    {
        if (_cap <= 0 || Size.X < 2f || Size.Y < 2f)
            return;

        var width = Size.X;
        var height = Size.Y;
        var track = new Color(0.08f, 0.06f, 0.15f, 0.92f);
        var border = new Color(0.36f, 0.29f, 0.54f, 0.72f);
        var fill = _counter >= _cap
            ? new Color(1.25f, 0.96f, 0.42f, 1f)
            : _castableTier >= 0
                ? KemoPalette.Accent
                : new Color("7a6be6");

        DrawRect(new Rect2(0f, 0f, width, height), track, filled: true);
        var ratio = Math.Clamp(_counter / (float)_cap, 0f, 1f);
        if (ratio > 0f)
            DrawRect(new Rect2(0f, 0f, width * ratio, height), fill, filled: true);

        // 在多档累计门槛处画刻度线，方便一眼看清下一档断点。
        for (var i = 0; i < _thresholds.Length - 1; i++)
        {
            var tickRatio = Math.Clamp(_thresholds[i] / (float)_cap, 0f, 1f);
            if (tickRatio <= 0.02f || tickRatio >= 0.98f)
                continue;
            var x = width * tickRatio;
            DrawLine(new Vector2(x, 0f), new Vector2(x, height), new Color(0.06f, 0.04f, 0.12f, 0.95f), 2f);
        }

        DrawRect(new Rect2(0f, 0f, width, height), border, filled: false, width: 1f);
    }
}
