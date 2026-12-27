using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Global;
using KemoCard.Mod.Global.Def;
using KemoCard.Mod.Global.Ui;
using KemoCard.Mod.Global.Ui.Comp;
using KemoCard.Mod.Global.Ui.Themes;
using KemoCard.Mod.Run.Team;

namespace KemoCard.Mod.Run.Ui;

/// <summary>二级界面的载荷：要查看的角色实例 + 上阵目标槽位。</summary>
public record struct RunCharacterDeckDlgPayload
{
    public string InstanceId { get; init; }

    public int SlotIndex { get; init; }
}

/// <summary>
/// 队伍编辑的二级界面：只读查看某个角色的卡组（初始卡 + 同定位已获得卡池），或把他上阵到指定槽位。
/// 玩家不能手动编辑卡组；获得的卡牌会在进入战斗时自动合并进对应定位角色的卡组。
/// </summary>
/// <remarks>语义全部在 <see cref="RunTeamEditService"/>；本类只做绑定与显示。</remarks>
public partial class RunCharacterDeckDlg : BaseDlg
{
    [Export] private Label? _lblTitle;
    [Export] private StarRatingBar? _starBar;
    [Export] private Button? _btnClose;
    [Export] private Label? _lblDeckCaption;
    [Export] private Label? _lblDeckCount;
    [Export] private VirtualList? _deckList;
    [Export] private Button? _btnDeploy;
    [Export] private Label? _lblStatus;
    [Export] private Control? _activeSkillBox;
    [Export] private RichTextLabel? _rtActiveSkill;
    [Export] private Control? _passiveBox;
    [Export] private RichTextLabel? _rtPassives;

    private RunTeamEditService? _service;
    private string _instanceId = "";
    private int _slotIndex;

    public override string UIId => RunUiIds.CharacterDeck;
    public override string UIDir => "Src/mod/run/Ui";

    protected override void InitEvent()
    {
        if (_btnClose != null)
        {
            OnClicks(_btnClose, Close);
        }

        if (_btnDeploy != null)
        {
            OnClicks(_btnDeploy, OnDeploy);
        }
    }

    protected override void OnOpen()
    {
        var payload = GetTypedPayload<RunCharacterDeckDlgPayload>();
        _instanceId = payload.InstanceId ?? "";
        _slotIndex = payload.SlotIndex;

        _service = RunRuntime.CreateTeamEditService();
        if (_service is null)
        {
            SetStatus(false, Localization.Tr("UI_TEAM_NO_RUN"));
            return;
        }

        if (_lblDeckCaption != null)
        {
            _lblDeckCaption.Text = Localization.Tr("UI_TEAM_DECK_CAPTION");
        }

        if (_service.FindCharacter(_instanceId) is null)
        {
            SetStatus(false, Localization.Tr("UI_TEAM_CHARACTER_MISSING"));
            return;
        }

        RefreshAll();
    }

    protected override void OnClose()
    {
        // 部署发生在二级弹窗自己的服务实例上；父界面持有的是另一实例（IsDirty=false），
        // 因此必须在本界面关闭时自行落盘，否则换人后关闭父界面会丢档。
        if (_service is { IsDirty: true, CanEdit: true })
            RunRuntime.SaveCurrent();
    }

    protected override void UpdateView() => RefreshAll();

    #region 刷新

    private void RefreshAll()
    {
        if (_service is null)
        {
            return;
        }

        var character = _service.FindCharacter(_instanceId);
        if (character is null)
        {
            return;
        }

        if (_lblTitle != null)
        {
            var name = string.IsNullOrWhiteSpace(character.Definition?.DisplayNameId)
                ? character.DefinitionId
                : Localization.Tr(character.Definition!.DisplayNameId);
            _lblTitle.Text = string.Format(Localization.Tr("UI_TEAM_DECK_TITLE_FORMAT"), name);
        }

        _starBar?.SetStars(character.Stars, CharacterInstance.MaxStars);

        RefreshDeckList();
        RefreshActiveSkill();
        RefreshPassives();
        RefreshFooter(character);
    }

    /// <summary>
    /// 左栏主动技区（2026-09-26）：蓄力链各档的名称 + 门槛 + 描述（文案口径 <see cref="ActiveSkillTextBuilder"/>，
    /// 与角色详情 / 角色悬停摘要共用）。没有主动技的角色整块隐藏，不留空面板。
    /// </summary>
    private void RefreshActiveSkill()
    {
        if (_rtActiveSkill is null)
        {
            return;
        }

        var character = _service?.FindCharacter(_instanceId);
        IReadOnlyList<string> entries = character?.Definition is { } definition && _service is not null
            ? ActiveSkillTextBuilder.Entries(definition, _service.GetSkill, Localization.Tr, _service.DefinitionStore)
            : [];

        if (_activeSkillBox != null)
        {
            _activeSkillBox.Visible = entries.Count > 0;
        }

        _rtActiveSkill.Text = string.Join("\n\n", entries);
    }

    /// <summary>
    /// 左栏被动区：按角色定义顺序展示所有被动描述。
    /// 没有被动的角色整块隐藏（标题与文本一起），不留空面板。
    /// </summary>
    private void RefreshPassives()
    {
        if (_rtPassives is null)
        {
            return;
        }

        var passives = _service?.GetPassiveViews(_instanceId) ?? [];
        if (_passiveBox != null)
        {
            _passiveBox.Visible = passives.Count > 0;
        }

        if (passives.Count == 0)
        {
            _rtPassives.Text = "";
            return;
        }

        _rtPassives.Text = string.Join(
            "\n\n",
            passives
                .Select(passive => RunTeamEditService.FormatPassiveText(passive, Localization.Tr))
                .Where(line => !string.IsNullOrWhiteSpace(line)));
    }

    private void RefreshDeckList()
    {
        if (_deckList is null || _service is null)
        {
            return;
        }

        var cards = _service.GetDeckCardIds(_instanceId);
        if (_lblDeckCount != null)
        {
            _lblDeckCount.Text = string.Format(Localization.Tr("UI_TEAM_DECK_COUNT_FORMAT"), cards.Count);
        }

        _deckList.SetData(cards.Count, (index, item) => RenderDeckCard(index, item, cards));
    }

    private void RenderDeckCard(int index, Control item, IReadOnlyList<string> cards)
    {
        if (item is not BaseCardItem cardItem || _service is null || index < 0 || index >= cards.Count)
        {
            return;
        }

        var cardId = cards[index];
        cardItem.SetData(_service.GetCard(cardId));
        cardItem.EnableHoverTip = true;
        cardItem.ClickAction = ECardClickAction.OpenDetails;
        cardItem.Clicked = null;
        cardItem.LongPressed = null;
        cardItem.MouseFilter = MouseFilterEnum.Stop;
    }

    private void RefreshFooter(CharacterInstance character)
    {
        if (_btnDeploy != null)
        {
            var deployedHere = _service?.FindPoolEntry(_instanceId)?.AssignedSlotIndex == _slotIndex;
            _btnDeploy.Text = deployedHere
                ? Localization.Tr("UI_TEAM_ALREADY_DEPLOYED")
                : string.Format(Localization.Tr("UI_TEAM_DEPLOY_TO_SLOT_FORMAT"), _slotIndex + 1);
            _btnDeploy.Disabled = _service is null || !_service.CanEdit;
        }

        if (_service is { CanEdit: false } service && service.EditBlockReasonKey is { } reasonKey)
        {
            SetStatus(false, Localization.Tr(reasonKey));
            return;
        }

        SetStatus(true, Localization.Tr("UI_TEAM_HINT_CLICK_OR_HOLD"));
    }

    #endregion

    #region 交互

    private void OnDeploy()
    {
        if (_service is null)
        {
            return;
        }

        var result = _service.AssignToSlot(_slotIndex, _instanceId);
        if (result.Ok && _service.IsDirty)
            RunRuntime.SaveCurrent();
        RefreshAll();
        SetStatus(result.Ok, Localization.Tr(result.MessageKey));
    }

    #endregion

    #region 状态

    private void SetStatus(bool ok, string message)
    {
        if (_lblStatus is null)
        {
            return;
        }

        _lblStatus.Text = message;
        _lblStatus.ThemeTypeVariation = ok ? KemoTheme.CaptionVariation : KemoTheme.DangerTextVariation;
    }

    #endregion
}