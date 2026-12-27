using KemoCard.Frame.Audio;
namespace KemoCard.Domain.Audio;

/// <summary>全局程序化音效提示键，供 UI、卡牌、战斗与 Run 流程统一触发。</summary>
public static class SoundCues
{
    public const string UiHover = "ui.hover";
    public const string UiClick = "ui.click";
    public const string UiCancel = "ui.cancel";
    public const string DialogOpen = "ui.dialog_open";
    public const string DialogClose = "ui.dialog_close";

    public const string CardHover = "card.hover";
    public const string CardDraw = "card.draw";
    public const string CardDragStart = "card.drag_start";
    public const string CardPlay = "card.play";
    public const string CardDiscard = "card.discard";
    public const string AimLock = "card.aim_lock";

    public const string HitLight = "combat.hit_light";
    public const string HitHeavy = "combat.hit_heavy";
    public const string HitMagic = "combat.hit_magic";
    public const string HitAlly = "combat.hit_ally";
    public const string Heal = "combat.heal";
    public const string Shield = "combat.shield";
    public const string BuffGain = "combat.buff_gain";
    public const string BuffLose = "combat.buff_lose";
    public const string EnemyDefeat = "combat.enemy_defeat";
    public const string LifeBarBreak = "combat.lifebar_break";
    public const string OrbGain = "combat.orb_gain";
    public const string OrbTrigger = "combat.orb_trigger";
    public const string CSkill = "combat.c_skill";
    public const string Crescendo = "combat.crescendo";
    public const string TurnPlayer = "combat.turn_player";
    public const string TurnEnemy = "combat.turn_enemy";
    public const string Victory = "combat.victory";
    public const string Defeat = "combat.defeat";

    public const string MapStep = "run.map_step";
    public const string GoldGain = "run.gold_gain";
    public const string RewardOpen = "run.reward_open";
}
