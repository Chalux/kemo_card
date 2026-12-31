using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Global.Def;
using KemoCard.Mod.Global.Glossary;
using KemoCard.Mod.Global.Ui.Comp;
using KemoCard.Mod.Global.Ui.Tip;

namespace KemoCard.Mod.Global.Ui;

public record struct CodexDlgPayload;

public partial class CodexDlg : BaseDlg
{
    private enum CodexTab
    {
        Card,
        Character,
        Term,

        /// <summary>战斗页签：只在调试构建出现（<see cref="OS.IsDebugBuild"/>）。</summary>
        Battle,
    }

    [Export] private TabContainer? _tabContainer;
    [Export] private Control? _tabCard;
    [Export] private Button? _btnQuickAll;
    [Export] private Button? _btnQuickRed;
    [Export] private Button? _btnQuickBlue;
    [Export] private Button? _btnQuickGreen;
    [Export] private Button? _btnQuickYellow;
    [Export] private OptionButton? _obField;
    [Export] private OptionButton? _obOp;
    [Export] private OptionButton? _obVal;
    [Export] private ItemList? _itemListConditions;
    [Export] private Button? _btnAdd;
    [Export] private Button? _btnSearch;
    [Export] private LineEdit? _iptTxtFilter;
    [Export] private GridContainer? _gridCardList;
    [Export] private PackedScene? _cardItemScene;
    [Export] private BasePager? _pager;

    [Export] private Control? _tabCharacter;
    [Export] private Button? _btnCharQuickAll;
    [Export] private Button? _btnCharQuickRed;
    [Export] private Button? _btnCharQuickBlue;
    [Export] private Button? _btnCharQuickGreen;
    [Export] private Button? _btnCharQuickYellow;
    [Export] private OptionButton? _obCharField;
    [Export] private OptionButton? _obCharOp;
    [Export] private OptionButton? _obCharVal;
    [Export] private ItemList? _itemListCharConditions;
    [Export] private Button? _btnCharAdd;
    [Export] private Button? _btnCharSearch;
    [Export] private LineEdit? _iptCharTxtFilter;
    [Export] private GridContainer? _gridCharList;
    [Export] private PackedScene? _charItemScene;
    [Export] private BasePager? _charPager;

    [Export] private Control? _tabTerm;
    [Export] private OptionButton? _obTermCategory;
    [Export] private LineEdit? _iptTermTxtFilter;
    [Export] private Button? _btnTermSearch;
    [Export] private Label? _lblTermHint;
    [Export] private GridContainer? _gridTermList;
    [Export] private PackedScene? _termItemScene;
    [Export] private BasePager? _termPager;

    [Export] private HBoxContainer? _tabBattle;
    [Export] private LineEdit? _iptBattleTxtFilter;
    [Export] private ItemList? _listBattles;
    [Export] private RichTextLabel? _rtBattleDetail;
    [Export] private int _pageSize = CardCodexQuery.PageSize;

    private CodexTab _tab;
    private EElement _quickCardElement = EElement.None;
    private EElement _quickCharElement = EElement.None;
    private readonly List<CardFilterCondition> _conditions = [];
    private readonly List<CharFilterCondition> _charConditions = [];
    private IReadOnlyList<CardDto> _filteredCards = [];
    private IReadOnlyList<CharacterDto> _filteredCharacters = [];
    private IReadOnlyList<TermCodexEntry> _allTerms = [];
    private IReadOnlyDictionary<string, TermCodexEntry> _termLookup = new Dictionary<string, TermCodexEntry>(StringComparer.Ordinal);
    private IReadOnlyList<TermCodexEntry> _filteredTerms = [];
    private IReadOnlyList<BattleDto> _filteredBattles = [];
    private string? _selectedBattleId;
    private readonly UiNodePool<BaseCardItem> _cardSlotPool = new();
    private readonly UiNodePool<BaseCharacterItem> _charSlotPool = new();
    private readonly UiNodePool<BaseTermItem> _termSlotPool = new();

    private bool _suppressTabChange;

    private int EffectivePageSize => Math.Max(1, _pageSize);

    /// <summary>内容定义仓库经所属 Global 门面获取，不跨功能直接访问 AppRoot.Services。</summary>
    private GameDefinitionStore ContentStore => Facade<GlobalModController>().Store;

    public override string UIId => GlobalUiIds.Codex;
    public override string UIDir => "Src/mod/global/Ui";

    protected override void InitEvent()
    {
        if (_tabContainer != null)
        {
            Binder.OnTabChanged(_tabContainer, OnTabChanged);
        }

        if (_obField != null)
        {
            Binder.OnItemSelected(_obField, OnFieldSelected);
        }

        if (_obCharField != null)
        {
            Binder.OnItemSelected(_obCharField, OnCharFieldSelected);
        }

        if (_btnAdd != null)
        {
            OnClicks(_btnAdd, OnAddPressed);
        }

        if (_btnCharAdd != null)
        {
            OnClicks(_btnCharAdd, OnCharAddPressed);
        }

        if (_btnSearch != null)
        {
            OnClicks(_btnSearch, OnSearchPressed);
        }

        if (_btnCharSearch != null)
        {
            OnClicks(_btnCharSearch, OnCharSearchPressed);
        }

        if (_itemListConditions != null)
        {
            Binder.OnItemClicked(_itemListConditions, OnConditionItemClicked);
        }

        if (_itemListCharConditions != null)
        {
            Binder.OnItemClicked(_itemListCharConditions, OnCharConditionItemClicked);
        }

        if (_iptTxtFilter != null)
        {
            Binder.OnTextChanged(_iptTxtFilter, _ => RefreshCardFilteredList(resetPage: true));
            Binder.OnTextSubmitted(_iptTxtFilter, OnTextSubmitted);
        }

        if (_iptCharTxtFilter != null)
        {
            Binder.OnTextChanged(_iptCharTxtFilter, _ => RefreshCharacterFilteredList(resetPage: true));
            Binder.OnTextSubmitted(_iptCharTxtFilter, OnCharTextSubmitted);
        }

        WireQuickElementButton(_btnQuickAll, EElement.None, isCard: true);
        WireQuickElementButton(_btnQuickRed, EElement.Red, isCard: true);
        WireQuickElementButton(_btnQuickBlue, EElement.Blue, isCard: true);
        WireQuickElementButton(_btnQuickGreen, EElement.Green, isCard: true);
        WireQuickElementButton(_btnQuickYellow, EElement.Yellow, isCard: true);

        WireQuickElementButton(_btnCharQuickAll, EElement.None, isCard: false);
        WireQuickElementButton(_btnCharQuickRed, EElement.Red, isCard: false);
        WireQuickElementButton(_btnCharQuickBlue, EElement.Blue, isCard: false);
        WireQuickElementButton(_btnCharQuickGreen, EElement.Green, isCard: false);
        WireQuickElementButton(_btnCharQuickYellow, EElement.Yellow, isCard: false);

        if (_pager != null)
        {
            Binder.Bind(() => _pager.OnPageChanged = OnPagerPageChanged, () => _pager.OnPageChanged = null);
        }

        if (_charPager != null)
        {
            Binder.Bind(() => _charPager.OnPageChanged = OnCharPagerPageChanged, () => _charPager.OnPageChanged = null);
        }

        if (_obTermCategory != null)
        {
            Binder.OnItemSelected(_obTermCategory, OnTermCategorySelected);
        }

        if (_iptTermTxtFilter != null)
        {
            Binder.OnTextChanged(_iptTermTxtFilter, _ => RefreshTermFilteredList(resetPage: true));
            Binder.OnTextSubmitted(_iptTermTxtFilter, _ => RefreshTermFilteredList(resetPage: true));
        }

        if (_btnTermSearch != null)
        {
            OnClicks(_btnTermSearch, () => RefreshTermFilteredList(resetPage: true));
        }

        if (_termPager != null)
        {
            Binder.Bind(() => _termPager.OnPageChanged = OnTermPagerPageChanged, () => _termPager.OnPageChanged = null);
        }

        if (_iptBattleTxtFilter != null)
        {
            Binder.OnTextChanged(_iptBattleTxtFilter, _ => RefreshBattleList(resetSelection: true));
        }

        if (_listBattles != null)
        {
            Binder.OnItemSelected(_listBattles, OnBattleSelected);
        }
    }

    protected override void OnOpen()
    {
        _conditions.Clear();
        _charConditions.Clear();
        _quickCardElement = EElement.None;
        _quickCharElement = EElement.None;
        RefreshQuickButtonStyles(isCard: true);
        RefreshQuickButtonStyles(isCard: false);
        _itemListConditions?.Clear();
        _itemListCharConditions?.Clear();

        if (_iptTxtFilter != null)
        {
            _iptTxtFilter.Text = "";
        }

        if (_iptCharTxtFilter != null)
        {
            _iptCharTxtFilter.Text = "";
        }

        if (_iptTermTxtFilter != null)
        {
            _iptTermTxtFilter.Text = "";
        }

        // 战斗页签只在调试构建出现：release 收起页签（不留死页签）。
        ApplyBattleTabVisibility();
        ApplyTabTitles();

        if (_iptBattleTxtFilter != null && _iptBattleTxtFilter.Text.Length > 0)
        {
            // 清空会触发一次 TextChanged（重建列表），因此放在统一刷新之前。
            _iptBattleTxtFilter.Text = "";
        }

        ConfigureSlotPools();

        _suppressTabChange = true;
        _tab = CodexTab.Card;
        if (_tabContainer != null && _tabCard != null)
        {
            var cardIdx = _tabContainer.GetTabIdxFromControl(_tabCard);
            if (cardIdx >= 0)
                _tabContainer.CurrentTab = cardIdx;
        }

        PopulateFieldOptions();
        RebuildOpAndValOptions();
        PopulateCharFieldOptions();
        RebuildCharOpAndValOptions();
        RebuildTermCatalog();
        PopulateTermCategoryOptions();
        _suppressTabChange = false;

        ApplyTabPlaceholder();
        RefreshFilteredList(resetPage: true);
    }

    protected override void OnClose()
    {
        KeywordTipService.Current?.HideTips();
    }

    protected override void UpdateView()
    {
        RefreshFilteredList(resetPage: false);
    }

    #region Tab 切换

    private void OnTabChanged(long tabIndex)
    {
        KeywordTipService.Current?.HideTips();
        _tab = ResolveTab(tabIndex);
        if (_suppressTabChange)
        {
            return;
        }

        switch (_tab)
        {
            case CodexTab.Character:
                PopulateCharFieldOptions();
                RebuildCharOpAndValOptions();
                break;
            case CodexTab.Term:
            case CodexTab.Battle:
                break;
            default:
                PopulateFieldOptions();
                RebuildOpAndValOptions();
                break;
        }

        ApplyTabPlaceholder();
        RefreshFilteredList(resetPage: true);
    }

    private void ApplyTabPlaceholder()
    {
        switch (_tab)
        {
            case CodexTab.Character:
                if (_iptCharTxtFilter != null)
                    _iptCharTxtFilter.PlaceholderText = Localization.Tr("UI_CODEX_CHAR_TXT_FILTER");
                break;
            case CodexTab.Term:
                if (_iptTermTxtFilter != null)
                    _iptTermTxtFilter.PlaceholderText = Localization.Tr("UI_TERM_TXT_FILTER");
                break;
            case CodexTab.Card:
                if (_iptTxtFilter != null)
                    _iptTxtFilter.PlaceholderText = Localization.Tr("UI_CODEX_TXT_FILTER");
                break;
        }
    }

    private CodexTab ResolveTab(long tabIndex)
    {
        if (_tabContainer != null && tabIndex >= 0 && tabIndex < _tabContainer.GetTabCount())
        {
            var control = _tabContainer.GetTabControl((int)tabIndex);
            if (control == _tabCharacter)
                return CodexTab.Character;
            if (control == _tabTerm)
                return CodexTab.Term;
            if (control == _tabBattle && IsBattleTabEnabled)
                return CodexTab.Battle;
            if (control == _tabCard)
                return CodexTab.Card;
        }

        return CodexTab.Card;
    }

    #endregion

    #region 卡牌图鉴过滤 UI

    private void ConfigureSlotPools()
    {
        // 图鉴网格紧贴 ScrollContainer 边缘，悬停时若放大 / 上移会超出视口被裁掉边框；
        // 保留悬停 Tooltip，关闭悬停缩放与浮起，避免卡片/角色列表切边。
        _cardSlotPool.Configure(
            _gridCardList,
            _cardItemScene,
            onCreated: item =>
            {
                item.EnableHoverTip = true;
                item.EnableHoverJuice = false;
            },
            onReset: item => item.SetData(null));
        _charSlotPool.Configure(
            _gridCharList,
            _charItemScene,
            onCreated: item =>
            {
                item.EnableHoverTip = true;
                item.EnableHoverJuice = false;
            },
            onReset: item =>
            {
                item.SetBadge(null);
                item.SetData(null);
            });
        _termSlotPool.Configure(
            _gridTermList,
            _termItemScene,
            onReset: item => item.SetData(null));
    }

    private void PopulateFieldOptions()
    {
        if (_obField == null)
        {
            return;
        }

        _obField.Clear();
        foreach (ECardFilterField field in Enum.GetValues<ECardFilterField>())
        {
            _obField.AddItem(Localization.Tr(CodexFilterDefinitions.GetFieldLocaleKey(field)));
            _obField.SetItemMetadata(_obField.ItemCount - 1, (int)field);
        }

        _obField.Selected = 0;
    }

    private void OnFieldSelected(long _)
    {
        if (_tab != CodexTab.Card)
        {
            return;
        }

        RebuildOpAndValOptions();
    }

    private void RebuildOpAndValOptions()
    {
        var field = GetSelectedField();
        PopulateOpOptions(field);
        PopulateValOptions(field);
    }

    private ECardFilterField GetSelectedField()
    {
        if (_obField == null || _obField.Selected < 0)
        {
            return ECardFilterField.CardType;
        }

        return (ECardFilterField)(int)_obField.GetItemMetadata(_obField.Selected);
    }

    private void PopulateOpOptions(ECardFilterField field)
    {
        if (_obOp == null)
        {
            return;
        }

        _obOp.Clear();
        foreach (var op in CardCodexQuery.OpsForField(field))
        {
            _obOp.AddItem(Localization.Tr(CodexFilterDefinitions.GetOpLocaleKey(op)));
            _obOp.SetItemMetadata(_obOp.ItemCount - 1, (int)op);
        }

        _obOp.Selected = 0;
    }

    private void PopulateValOptions(ECardFilterField field)
    {
        if (_obVal == null)
        {
            return;
        }

        _obVal.Clear();
        switch (field)
        {
            case ECardFilterField.CardType:
                foreach (ECardType v in Enum.GetValues<ECardType>())
                {
                    if (v == ECardType.Magical)
                    {
                        continue;
                    }

                    var text = CardUiDefinitions.TryGetCardTypeLocaleKey(v, out var key)
                        ? Localization.Tr(key)
                        : v.ToString();
                    _obVal.AddItem(text);
                    _obVal.SetItemMetadata(_obVal.ItemCount - 1, v.ToString());
                }
                break;
            case ECardFilterField.Cost:
                var costStore = ContentStore;
                var excludedForCost = costStore.CollectDisabledExclusiveCardIds();
                var maxCost = CardCodexQuery.MaxCostOption;
                foreach (var card in costStore.Cards.Values)
                {
                    if (!card.HideInDex && !excludedForCost.Contains(card.Id) && card.Cost > maxCost)
                        maxCost = card.Cost;
                }
                for (var i = 0; i <= maxCost; i++)
                {
                    _obVal.AddItem(i.ToString());
                    _obVal.SetItemMetadata(_obVal.ItemCount - 1, i.ToString());
                }
                break;
            case ECardFilterField.Element:
                foreach (EElement v in Enum.GetValues<EElement>())
                {
                    if (v == EElement.None || !CodexFilterDefinitions.TryGetElementLocaleKey(v, out var key))
                    {
                        continue;
                    }

                    _obVal.AddItem(Localization.Tr(key));
                    _obVal.SetItemMetadata(_obVal.ItemCount - 1, v.ToString());
                }
                break;
            case ECardFilterField.Role:
                foreach (ERole v in Enum.GetValues<ERole>())
                {
                    var text = CodexFilterDefinitions.TryGetRoleLocaleKey(v, out var key)
                        ? Localization.Tr(key)
                        : v.ToString();
                    _obVal.AddItem(text);
                    _obVal.SetItemMetadata(_obVal.ItemCount - 1, v.ToString());
                }
                break;
            case ECardFilterField.CostType:
                foreach (ECostType v in Enum.GetValues<ECostType>())
                {
                    var text = CodexFilterDefinitions.TryGetCostTypeLocaleKey(v, out var key)
                        ? Localization.Tr(key)
                        : v.ToString();
                    _obVal.AddItem(text);
                    _obVal.SetItemMetadata(_obVal.ItemCount - 1, v.ToString());
                }
                break;
            case ECardFilterField.Tag:
                var store = ContentStore;
                foreach (var tag in CardCodexQuery.CollectTags(store.Cards.Values, store.CollectDisabledExclusiveCardIds()))
                {
                    _obVal.AddItem(tag);
                    _obVal.SetItemMetadata(_obVal.ItemCount - 1, tag);
                }
                break;
        }

        _obVal.Selected = _obVal.ItemCount > 0 ? 0 : -1;
    }

    private void OnAddPressed()
    {
        if (_obOp == null || _obVal == null || _obVal.Selected < 0 || _obOp.Selected < 0)
        {
            return;
        }

        var field = GetSelectedField();
        var op = (ECardFilterOp)(int)_obOp.GetItemMetadata(_obOp.Selected);
        var valueId = _obVal.GetItemMetadata(_obVal.Selected).AsString();
        if (string.IsNullOrEmpty(valueId))
        {
            return;
        }

        var display = $"{Localization.Tr(CodexFilterDefinitions.GetFieldLocaleKey(field))} {Localization.Tr(CodexFilterDefinitions.GetOpLocaleKey(op))} {_obVal.GetItemText(_obVal.Selected)}";
        _conditions.Add(new CardFilterCondition(field, op, valueId, display));
        _itemListConditions?.AddItem(display);
    }

    private void OnConditionItemClicked(long index, Vector2 _, long mouseButtonIndex)
    {
        if (mouseButtonIndex != (long)MouseButton.Left)
        {
            return;
        }

        var i = (int)index;
        if (i < 0 || i >= _conditions.Count)
        {
            return;
        }

        _conditions.RemoveAt(i);
        _itemListConditions?.RemoveItem(i);
    }

    private void OnSearchPressed() => RefreshCardFilteredList(resetPage: true);

    private void OnTextSubmitted(string _) => RefreshCardFilteredList(resetPage: true);

    private void OnPagerPageChanged(int _) => FillCardCurrentPage();

    private void WireQuickElementButton(Button? button, EElement element, bool isCard)
    {
        if (button is null)
            return;

        OnClicks(button, () =>
        {
            if (isCard)
            {
                _quickCardElement = element;
                RefreshQuickButtonStyles(isCard: true);
                RefreshCardFilteredList(resetPage: true);
            }
            else
            {
                _quickCharElement = element;
                RefreshQuickButtonStyles(isCard: false);
                RefreshCharacterFilteredList(resetPage: true);
            }
        });
    }

    private void RefreshQuickButtonStyles(bool isCard)
    {
        var active = isCard ? _quickCardElement : _quickCharElement;
        (Button? Button, EElement Element)[] items = isCard
            ? [(_btnQuickAll, EElement.None), (_btnQuickRed, EElement.Red), (_btnQuickBlue, EElement.Blue), (_btnQuickGreen, EElement.Green), (_btnQuickYellow, EElement.Yellow)]
            : [(_btnCharQuickAll, EElement.None), (_btnCharQuickRed, EElement.Red), (_btnCharQuickBlue, EElement.Blue), (_btnCharQuickGreen, EElement.Green), (_btnCharQuickYellow, EElement.Yellow)];

        foreach (var (button, element) in items)
        {
            if (button is not null)
                button.ThemeTypeVariation = element == active ? Themes.KemoTheme.PrimaryVariation : "";
        }
    }

    private void RefreshCardFilteredList(bool resetPage)
    {
        var store = ContentStore;
        var text = _iptTxtFilter?.Text ?? "";
        var effectiveConditions = _quickCardElement == EElement.None
            ? _conditions
            : [.. _conditions, new CardFilterCondition(ECardFilterField.Element, ECardFilterOp.Contains, _quickCardElement.ToString(), _quickCardElement.ToString())];
        _filteredCards = CardCodexQuery.Filter(
            store.Cards.Values,
            effectiveConditions,
            text,
            Localization.Tr,
            id => store.TryGetSkill(id, out var skill) ? skill : null,
            store.CollectDisabledExclusiveCardIds());

        if (_pager != null)
        {
            var pages = CardCodexQuery.TotalPages(_filteredCards.Count, EffectivePageSize);
            _pager.TotalPages = pages;
            if (resetPage)
            {
                _pager.SetPage(0);
            }
        }

        FillCardCurrentPage();
    }

    private void FillCardCurrentPage()
    {
        var page = _pager?.CurrentPage ?? 0;
        var slice = CardCodexQuery.SlicePage(_filteredCards, page, EffectivePageSize);
        _cardSlotPool.Sync(slice, (slot, card, _) => slot.SetData(card));
    }

    #endregion

    #region 角色图鉴过滤 UI

    private void PopulateCharFieldOptions()
    {
        if (_obCharField == null)
        {
            return;
        }

        _obCharField.Clear();
        foreach (ECharFilterField field in CharacterCodexQuery.GetAvailableFields(IsDevMode))
        {
            _obCharField.AddItem(Localization.Tr(CodexFilterDefinitions.GetCharFieldLocaleKey(field)));
            _obCharField.SetItemMetadata(_obCharField.ItemCount - 1, (int)field);
        }

        _obCharField.Selected = 0;
    }

    private void OnCharFieldSelected(long _)
    {
        if (_tab != CodexTab.Character)
        {
            return;
        }

        RebuildCharOpAndValOptions();
    }

    private void RebuildCharOpAndValOptions()
    {
        var field = GetSelectedCharField();
        PopulateCharOpOptions(field);
        PopulateCharValOptions(field);
    }

    private ECharFilterField GetSelectedCharField()
    {
        if (_obCharField == null || _obCharField.Selected < 0)
        {
            return ECharFilterField.Element;
        }

        return (ECharFilterField)(int)_obCharField.GetItemMetadata(_obCharField.Selected);
    }

    private void PopulateCharOpOptions(ECharFilterField field)
    {
        if (_obCharOp == null)
        {
            return;
        }

        _obCharOp.Clear();
        foreach (var op in CharacterCodexQuery.OpsForField(field))
        {
            _obCharOp.AddItem(Localization.Tr(CodexFilterDefinitions.GetOpLocaleKey(op)));
            _obCharOp.SetItemMetadata(_obCharOp.ItemCount - 1, (int)op);
        }

        _obCharOp.Selected = 0;
    }

    private void PopulateCharValOptions(ECharFilterField field)
    {
        if (_obCharVal == null)
        {
            return;
        }

        _obCharVal.Clear();
        switch (field)
        {
            case ECharFilterField.Element:
                foreach (EElement v in Enum.GetValues<EElement>())
                {
                    if (v == EElement.None || !CodexFilterDefinitions.TryGetElementLocaleKey(v, out var key))
                    {
                        continue;
                    }

                    _obCharVal.AddItem(Localization.Tr(key));
                    _obCharVal.SetItemMetadata(_obCharVal.ItemCount - 1, v.ToString());
                }
                break;
            case ECharFilterField.Role:
                foreach (ERole v in Enum.GetValues<ERole>())
                {
                    var text = CodexFilterDefinitions.TryGetRoleLocaleKey(v, out var key)
                        ? Localization.Tr(key)
                        : v.ToString();
                    _obCharVal.AddItem(text);
                    _obCharVal.SetItemMetadata(_obCharVal.ItemCount - 1, v.ToString());
                }
                break;
            case ECharFilterField.Race:
                foreach (ERace v in Enum.GetValues<ERace>())
                {
                    if (v == ERace.None || !CodexFilterDefinitions.TryGetRaceLocaleKey(v, out var key))
                    {
                        continue;
                    }

                    _obCharVal.AddItem(Localization.Tr(key));
                    _obCharVal.SetItemMetadata(_obCharVal.ItemCount - 1, v.ToString());
                }
                break;
            case ECharFilterField.Disabled:
                _obCharVal.AddItem(Localization.Tr(CodexFilterDefinitions.GetBoolLocaleKey(true)));
                _obCharVal.SetItemMetadata(_obCharVal.ItemCount - 1, CharacterCodexQuery.DisabledTrueValue);
                _obCharVal.AddItem(Localization.Tr(CodexFilterDefinitions.GetBoolLocaleKey(false)));
                _obCharVal.SetItemMetadata(_obCharVal.ItemCount - 1, CharacterCodexQuery.DisabledFalseValue);
                break;
        }

        _obCharVal.Selected = _obCharVal.ItemCount > 0 ? 0 : -1;
    }

    private void OnCharAddPressed()
    {
        if (_obCharOp == null || _obCharVal == null || _obCharVal.Selected < 0 || _obCharOp.Selected < 0)
        {
            return;
        }

        var field = GetSelectedCharField();
        var op = (ECardFilterOp)(int)_obCharOp.GetItemMetadata(_obCharOp.Selected);
        var valueId = _obCharVal.GetItemMetadata(_obCharVal.Selected).AsString();
        if (string.IsNullOrEmpty(valueId))
        {
            return;
        }

        var display =
            $"{Localization.Tr(CodexFilterDefinitions.GetCharFieldLocaleKey(field))} {Localization.Tr(CodexFilterDefinitions.GetOpLocaleKey(op))} {_obCharVal.GetItemText(_obCharVal.Selected)}";
        _charConditions.Add(new CharFilterCondition(field, op, valueId, display));
        _itemListCharConditions?.AddItem(display);
    }

    private void OnCharConditionItemClicked(long index, Vector2 _, long mouseButtonIndex)
    {
        if (mouseButtonIndex != (long)MouseButton.Left)
        {
            return;
        }

        var i = (int)index;
        if (i < 0 || i >= _charConditions.Count)
        {
            return;
        }

        _charConditions.RemoveAt(i);
        _itemListCharConditions?.RemoveItem(i);
    }

    private void OnCharSearchPressed() => RefreshCharacterFilteredList(resetPage: true);

    private void OnCharTextSubmitted(string _) => RefreshCharacterFilteredList(resetPage: true);

    private void OnCharPagerPageChanged(int _) => FillCharacterCurrentPage();

    private void RefreshCharacterFilteredList(bool resetPage)
    {
        var store = ContentStore;
        var text = _iptCharTxtFilter?.Text ?? "";
        var effectiveConditions = _quickCharElement == EElement.None
            ? _charConditions
            : [.. _charConditions, new CharFilterCondition(ECharFilterField.Element, ECardFilterOp.Contains, _quickCharElement.ToString(), _quickCharElement.ToString())];
        _filteredCharacters = CharacterCodexQuery.Filter(
            store.Characters.Values,
            effectiveConditions,
            text,
            Localization.Tr,
            id => store.TryGetSkill(id, out var skill) ? skill : null,
            allowDisabled: IsDevMode);

        if (_charPager != null)
        {
            var pages = CharacterCodexQuery.TotalPages(_filteredCharacters.Count, EffectivePageSize);
            _charPager.TotalPages = pages;
            if (resetPage)
            {
                _charPager.SetPage(0);
            }
        }

        FillCharacterCurrentPage();
    }

    private void FillCharacterCurrentPage()
    {
        var page = _charPager?.CurrentPage ?? 0;
        var slice = CharacterCodexQuery.SlicePage(_filteredCharacters, page, EffectivePageSize);
        _charSlotPool.Sync(slice, (slot, character, _) =>
        {
            slot.SetData(character);
            slot.SetBadge(character.Disabled ? Localization.Tr("UI_CODEX_CHAR_DISABLED_BADGE") : null);
        });
    }

    #endregion

    #region 名词图鉴 UI

    private void RebuildTermCatalog()
    {
        _allTerms = TermCodexBuilder.Build(ContentStore, translate: Localization.Tr);
        _termLookup = _allTerms.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
    }

    private void PopulateTermCategoryOptions()
    {
        if (_obTermCategory == null)
        {
            return;
        }

        _obTermCategory.Clear();
        foreach (ETermCategory category in Enum.GetValues<ETermCategory>())
        {
            _obTermCategory.AddItem(Localization.Tr(TermCodexBuilder.GetCategoryLocaleKey(category)));
            _obTermCategory.SetItemMetadata(_obTermCategory.ItemCount - 1, (int)category);
        }

        _obTermCategory.Selected = 0;
    }

    private ETermCategory GetSelectedTermCategory()
    {
        if (_obTermCategory == null || _obTermCategory.Selected < 0)
        {
            return ETermCategory.All;
        }

        return (ETermCategory)(int)_obTermCategory.GetItemMetadata(_obTermCategory.Selected);
    }

    private void OnTermCategorySelected(long _)
    {
        if (_tab != CodexTab.Term)
        {
            return;
        }

        RefreshTermFilteredList(resetPage: true);
    }

    private void OnTermPagerPageChanged(int _) => FillTermCurrentPage();

    private void RefreshTermFilteredList(bool resetPage)
    {
        var category = GetSelectedTermCategory();
        var text = _iptTermTxtFilter?.Text ?? "";
        _filteredTerms = TermCodexBuilder.Filter(_allTerms, category, text, Localization.Tr);

        if (_lblTermHint != null)
        {
            _lblTermHint.Text = string.Format(
                Localization.Tr("UI_TERM_HOVER_HINT_COUNT"),
                _filteredTerms.Count);
        }

        if (_termPager != null)
        {
            var pages = TermCodexBuilder.TotalPages(_filteredTerms.Count, TermCodexBuilder.PageSize);
            _termPager.TotalPages = pages;
            if (resetPage)
            {
                _termPager.SetPage(0);
            }
        }

        FillTermCurrentPage();
    }

    private void FillTermCurrentPage()
    {
        var page = _termPager?.CurrentPage ?? 0;
        var slice = TermCodexBuilder.SlicePage(_filteredTerms, page, TermCodexBuilder.PageSize);
        _termSlotPool.Sync(slice, (slot, entry, _) => slot.SetData(entry, _termLookup));
    }

    #endregion

    #region 战斗图鉴（仅调试构建）

    /// <summary>开发者模式开关：当前是否为调试构建（<c>OS.IsDebugBuild()</c>）。</summary>
    private static bool IsDevMode => OS.IsDebugBuild();

    /// <summary>战斗页签的可用条件：场景里有该页签且当前是调试构建（<c>OS.IsDebugBuild()</c>）。</summary>
    private bool IsBattleTabEnabled => _tabBattle is not null && IsDevMode;

    /// <summary>
    /// 按调试构建收起 / 放出战斗页签。<b>不能用子节点 <c>Visible</c></b>：<c>TabContainer</c> 自己管理
    /// 子节点可见性、且隐藏子节点不会收起页签按钮（2026-10-11 用 headless 探针实测）；
    /// <c>SetTabHidden</c> 才是收起页签的 API，按控件反查索引避免页签重排错位。
    /// </summary>
    private void ApplyBattleTabVisibility()
    {
        if (_tabContainer is null || _tabBattle is null)
        {
            return;
        }

        var battleIdx = _tabContainer.GetTabIdxFromControl(_tabBattle);
        if (battleIdx >= 0)
        {
            _tabContainer.SetTabHidden(battleIdx, !IsBattleTabEnabled);
        }
    }

    /// <summary>
    /// 页签标题显式本地化：<c>TabContainer</c> 拿子节点名当标题且不做自动翻译，
    /// 统一交由 <see cref="TabContainerLocalization.ApplyTitles"/> 按节点名/元数据翻译。
    /// </summary>
    private void ApplyTabTitles() => TabContainerLocalization.ApplyTitles(_tabContainer, Localization.Tr);

    private void OnBattleSelected(long index)
    {
        var i = (int)index;
        if (i < 0 || i >= _filteredBattles.Count)
        {
            _selectedBattleId = null;
            ShowBattleDetail(null);
            return;
        }

        _selectedBattleId = _filteredBattles[i].Id;
        ShowBattleDetail(_filteredBattles[i]);
    }

    /// <summary>
    /// 按当前搜索词重建战斗列表并同步详情。<paramref name="resetSelection"/> 为 <c>true</c> 时丢弃
    /// 上次选中项；为 <c>false</c> 时保留，但选中项被筛掉后回落第一项。
    /// </summary>
    private void RefreshBattleList(bool resetSelection)
    {
        if (!IsBattleTabEnabled)
        {
            return;
        }

        var store = ContentStore;
        _filteredBattles = BattleCodexBuilder.Collect(store, _iptBattleTxtFilter?.Text ?? "", Localization.Tr);

        if (_listBattles != null)
        {
            _listBattles.Clear();
            foreach (var battle in _filteredBattles)
            {
                _listBattles.AddItem(BattleCodexBuilder.RowTitle(battle, Localization.Tr));
            }
        }

        if (resetSelection)
        {
            _selectedBattleId = null;
        }

        var index = IndexOfSelectedBattle();
        if (index < 0)
        {
            index = _filteredBattles.Count > 0 ? 0 : -1;
        }

        if (index < 0)
        {
            _selectedBattleId = null;
            _listBattles?.DeselectAll();
            ShowBattleDetail(null);
            return;
        }

        _selectedBattleId = _filteredBattles[index].Id;
        _listBattles?.Select(index);
        ShowBattleDetail(_filteredBattles[index]);
    }

    private int IndexOfSelectedBattle()
    {
        if (string.IsNullOrEmpty(_selectedBattleId))
        {
            return -1;
        }

        for (var i = 0; i < _filteredBattles.Count; i++)
        {
            if (string.Equals(_filteredBattles[i].Id, _selectedBattleId, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// 右侧详情：<paramref name="battle"/> 为 <c>null</c> 时按"搜不到 / 还没选"分别给空白态文案，
    /// 否则渲染该战斗的波次、敌人身份（元素 · 定位 · 种族）与各生命条的行动表。
    /// </summary>
    private void ShowBattleDetail(BattleDto? battle)
    {
        if (_rtBattleDetail == null)
        {
            return;
        }

        if (battle == null)
        {
            _rtBattleDetail.Text = _filteredBattles.Count == 0
                ? Localization.Tr("UI_BATTLE_EMPTY")
                : Localization.Tr(BattleCodexText.EmptyDetailKey);
            return;
        }

        var store = ContentStore;
        _rtBattleDetail.Text = BattleCodexText.Render(
            BattleCodexBuilder.BuildDetail(battle, store, Localization.Tr),
            Localization.Tr, TranslationServer.GetLocale());
    }

    #endregion

    #region 当前 Tab 刷新

    private void RefreshFilteredList(bool resetPage)
    {
        if (_tab == CodexTab.Character)
        {
            RefreshCharacterFilteredList(resetPage);
        }
        else if (_tab == CodexTab.Term)
        {
            RefreshTermFilteredList(resetPage);
        }
        else if (_tab == CodexTab.Battle)
        {
            RefreshBattleList(resetSelection: resetPage);
        }
        else
        {
            RefreshCardFilteredList(resetPage);
        }
    }

    #endregion
}