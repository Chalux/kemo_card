using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat.Presentation;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Global.Ui;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>
/// 战斗日志与统计浮层：半透明底 + 顶部统计摘要（伤害占比等）+ 日志列表 + 关闭按钮。
/// 数据来自 <see cref="CombatSimulation.Journal"/>（纯值事件聚合，不由界面重算战斗结果）。
/// </summary>
public partial class RunCombatLogDlg : BaseDlg
{
    [Export] private Label? _lblTitle;
    [Export] private Label? _lblStatsSummary;
    [Export] private Button? _btnClose;
    [Export] private Container? _statsRows;
    [Export] private PackedScene? _lineScene;
    [Export] private VirtualList? _logList;
    [Export] private Label? _lblEmpty;

    private readonly UiNodePool<CombatLogLineCmp> _statsPool = new();
    private readonly List<string> _lines = [];

    public override string UIId => RunUiIds.CombatLog;
    public override string UIDir => "Src/mod/run/Ui/Combat";

    protected override void InitEvent()
    {
        _statsPool.Configure(_statsRows, _lineScene);
        if (_btnClose != null)
            OnClicks(_btnClose, Close);
    }

    protected override void OnOpen()
    {
        if (_lblTitle != null)
            _lblTitle.Text = Localization.Tr("UI_COMBAT_LOG_TITLE");
        if (_btnClose != null)
            _btnClose.Text = Localization.Tr("UI_COMBAT_LOG_CLOSE");
        if (_lblEmpty != null)
            _lblEmpty.Text = Localization.Tr("UI_COMBAT_LOG_EMPTY");

        var simulation = RunRuntime.Current?.Simulation;
        if (simulation is null)
        {
            BindEmpty();
            return;
        }

        Render(simulation);
    }

    protected override void UpdateView()
    {
        var simulation = RunRuntime.Current?.Simulation;
        if (simulation is null)
            BindEmpty();
        else
            Render(simulation);
    }

    /// <summary>浮层整屏推开会把半透明底一起缩放，直接跳过入场动画保持铺满。</summary>
    protected override Action? OnOpenAnim(Action done)
    {
        done();
        return null;
    }

    private void BindEmpty()
    {
        _statsPool.SyncCount(0, (_, _) => { });
        if (_lblStatsSummary != null)
            _lblStatsSummary.Text = "";
        _lines.Clear();
        _logList?.SetData(0, (_, _) => { });
        if (_lblEmpty != null)
            _lblEmpty.Visible = true;
    }

    private void Render(CombatSimulation simulation)
    {
        var journal = simulation.Journal;
        var store = simulation.Definitions.Store;
        if (_lblStatsSummary != null)
            _lblStatsSummary.Text = FormatSummary(journal.Stats);

        var statRows = BuildStatRows(simulation, store, journal.Stats);
        _statsPool.Sync(statRows, (line, text, _) => line.Bind(text));

        // 最新记录在上，打开即可看到最近动作。
        _lines.Clear();
        for (var i = journal.Entries.Count - 1; i >= 0; i--)
            _lines.Add(FormatEntry(store, journal.Entries[i]));

        _logList?.SetData(_lines.Count, (index, item) =>
        {
            if (item is CombatLogLineCmp line && index >= 0 && index < _lines.Count)
                line.Bind(_lines[index]);
        });
        if (_lblEmpty != null)
            _lblEmpty.Visible = _lines.Count == 0;
    }

    private static string FormatSummary(CombatStats stats) =>
        string.Format(
            Localization.Tr("UI_COMBAT_LOG_STAT_SUMMARY"),
            FormatNumber(stats.TotalDamageDealt),
            FormatNumber(stats.TotalDamageTaken),
            FormatNumber(stats.TotalHealingDone),
            stats.Turns,
            stats.CardsPlayed,
            stats.EnemiesDefeated);

    private static List<string> BuildStatRows(CombatSimulation simulation, GameDefinitionStore store, CombatStats stats)
    {
        var rows = new List<string>();
        var characters = simulation.PlayerTeam.Characters;
        var count = Math.Min(characters.Count, stats.Characters.Count);
        for (var i = 0; i < count; i++)
        {
            var bucket = stats.Characters[i];
            var name = ResolveCharacterName(characters[i].DefinitionId, i, store);
            rows.Add(FormatStatRow(name, bucket, stats.GetDamageShare(i)));
        }

        if (stats.Team.DamageDealt > 0f || stats.Team.HealingDone > 0f || stats.Team.CardsPlayed > 0)
            rows.Add(FormatStatRow(Localization.Tr("UI_COMBAT_LOG_TEAM"), stats.Team, stats.TeamDamageShare));

        return rows;
    }

    private static string FormatStatRow(string name, CombatCombatantStats bucket, float share) =>
        string.Format(
            Localization.Tr("UI_COMBAT_LOG_STAT_ROW"),
            name,
            FormatNumber(bucket.DamageDealt),
            Localization.FormatNumber((double)share * 100d),
            FormatNumber(bucket.HealingDone),
            bucket.CardsPlayed);

    private static string FormatEntry(GameDefinitionStore store, CombatJournalEntry entry) =>
        entry switch
        {
            BattleStartedJournalEntry => Localization.Tr("UI_COMBAT_LOG_BATTLE_START"),
            WaveStartedJournalEntry wave => string.Format(Localization.Tr("UI_COMBAT_LOG_WAVE_START"), wave.WaveIndex + 1),
            TurnStartedJournalEntry turn => string.Format(Localization.Tr("UI_COMBAT_LOG_TURN"), turn.TurnNumber),
            BattleEndedJournalEntry ended => Localization.Tr(
                ended.Victory ? "UI_COMBAT_LOG_VICTORY" : "UI_COMBAT_LOG_DEFEAT"),
            CardPlayedJournalEntry card => string.Format(
                Localization.Tr("UI_COMBAT_LOG_CARD_PLAYED"),
                ResolveCharacterName(card.CharacterDefinitionId, card.CharacterIndex, store),
                ResolveCardName(card.CardId, store)),
            DamageJournalEntry damage => string.Format(
                Localization.Tr("UI_COMBAT_LOG_DAMAGE"),
                ResolveActorName(damage.Source, store),
                ResolveActorName(damage.Target, store),
                FormatNumber(damage.Amount),
                FormatDamageKind(damage.Kind, damage.Element)),
            HealJournalEntry heal => string.Format(
                Localization.Tr("UI_COMBAT_LOG_HEAL"),
                ResolveActorName(heal.Source, store),
                ResolveActorName(heal.Target, store),
                FormatNumber(heal.Amount)),
            EnemyActionJournalEntry action => string.Format(
                Localization.Tr("UI_COMBAT_LOG_ENEMY_ACTION"),
                ResolveEnemyName(action.EnemyDefinitionId, action.EnemyIndex, store),
                ResolveSkillName(action.SkillId, store)),
            EnemyDefeatedJournalEntry defeated => string.Format(
                Localization.Tr("UI_COMBAT_LOG_ENEMY_DEFEATED"),
                ResolveEnemyName(defeated.EnemyDefinitionId, defeated.EnemyIndex, store)),
            EnemySummonedJournalEntry summoned => string.Format(
                Localization.Tr("UI_COMBAT_LOG_ENEMY_SUMMONED"),
                ResolveEnemyName(summoned.EnemyDefinitionId, summoned.EnemyIndex, store)),
            MechanismDamageJournalEntry mechanism => string.Format(
                Localization.Tr("UI_COMBAT_LOG_MECHANISM_DAMAGE"),
                mechanism.MechanismId,
                FormatNumber(mechanism.Amount)),
            OrbGainedJournalEntry orb => string.Format(
                Localization.Tr("UI_COMBAT_LOG_ORB_GAINED"),
                orb.ProducerIndex < 0
                    ? Localization.Tr("UI_COMBAT_LOG_TEAM")
                    : ResolveCharacterName(orb.ProducerDefinitionId, orb.ProducerIndex, store),
                ResolveOrbName(orb.OrbTypeId, store)),
            OrbsTriggeredJournalEntry triggered => string.Format(
                Localization.Tr("UI_COMBAT_LOG_ORBS_TRIGGERED"),
                string.Join(
                    Localization.Tr("UI_COMBAT_LOG_LIST_SEPARATOR"),
                    triggered.OrbTypeIds.Select(id => ResolveOrbName(id, store)))),
            CSkillJournalEntry cSkill => string.Format(
                Localization.Tr("UI_COMBAT_LOG_CSKILL"),
                ResolveCharacterName(cSkill.CharacterDefinitionId, cSkill.CharacterIndex, store),
                ResolveSkillName(cSkill.SkillId, store),
                cSkill.CCount),
            _ => "",
        };

    private static string FormatNumber(float value) => Localization.FormatNumber(value);

    private static string FormatDamageKind(EDamageKind kind, EElement element)
    {
        var kindText = Localization.Tr(kind == EDamageKind.Physical
            ? "UI_COMBAT_LOG_KIND_PHYSICAL"
            : "UI_COMBAT_LOG_KIND_ELEMENTAL");
        var elementText = CharacterIdentityLabels.Element(element, Localization.Tr);
        return elementText.Length == 0
            ? kindText
            : string.Format(Localization.Tr("UI_COMBAT_LOG_DAMAGE_KIND_FORMAT"), kindText, elementText);
    }

    private static string ResolveActorName(CombatJournalActor actor, GameDefinitionStore store) =>
        actor.Side == ECombatSide.Player
            ? actor.Index < 0
                ? Localization.Tr("UI_COMBAT_LOG_TEAM")
                : ResolveCharacterName(actor.DefinitionId, actor.Index, store)
            : ResolveEnemyName(actor.DefinitionId, actor.Index, store);

    private static string ResolveCharacterName(string definitionId, int index, GameDefinitionStore store)
    {
        if (string.IsNullOrWhiteSpace(definitionId))
            return string.Format(Localization.Tr("UI_COMBAT_LOG_CHARACTER_FALLBACK"), index + 1);

        return store.TryGetCharacter(definitionId, out var character) && !string.IsNullOrWhiteSpace(character.DisplayNameId)
            ? Localization.Tr(character.DisplayNameId)
            : definitionId;
    }

    private static string ResolveEnemyName(string definitionId, int index, GameDefinitionStore store)
    {
        if (string.IsNullOrWhiteSpace(definitionId))
            return string.Format(Localization.Tr("UI_COMBAT_LOG_ENEMY_FALLBACK"), index + 1);

        return store.TryGetEnemy(definitionId, out var enemy) && !string.IsNullOrWhiteSpace(enemy.DisplayNameId)
            ? Localization.Tr(enemy.DisplayNameId)
            : definitionId;
    }

    private static string ResolveCardName(string cardId, GameDefinitionStore store) =>
        store.TryGetCard(cardId, out var card) && !string.IsNullOrWhiteSpace(card.DisplayNameId)
            ? Localization.Tr(card.DisplayNameId)
            : cardId;

    private static string ResolveSkillName(string skillId, GameDefinitionStore store) =>
        store.TryGetSkill(skillId, out var skill) && !string.IsNullOrWhiteSpace(skill.DisplayNameId)
            ? Localization.Tr(skill.DisplayNameId)
            : skillId;

    private static string ResolveOrbName(string orbTypeId, GameDefinitionStore store) =>
        store.TryGetOrbType(orbTypeId, out var orb) && !string.IsNullOrWhiteSpace(orb.DisplayNameId)
            ? Localization.Tr(orb.DisplayNameId)
            : orbTypeId;
}
