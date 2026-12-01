using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Global.Ui.Comp;
using KemoCard.Mod.Global.Ui.Themes;
using KemoCard.Mod.Run.Adventure;
using KemoCard.Mod.Run.Ui.Items;

namespace KemoCard.Mod.Run.Ui;

/// <summary>
/// Run 冒险地图与事件/商店/明牌奖励面板：按 <see cref="RunMapState.Nodes"/> 实际分支与步骤
/// 动态池化 <see cref="RunMapBranchCmp"/> 与 <see cref="RunOptionCmp"/>，兼容任意分支数与节点数。
/// </summary>
public partial class RunAdventureCmp : BaseCmp
{
    [Export] private Container? _routes;
    [Export] private Control? _start;
    [Export] private Container? _lanes;
    [Export] private PackedScene? _branchScene;
    [Export] private RunMapLinesCmp? _lines;
    [Export] private Label? _nodeTitle;
    [Export] private Label? _text;
    [Export] private Container? _options;
    [Export] private PackedScene? _optionScene;
    [Export] private Button? _leave;
    [Export] private Button? _boss;
    [Export] private Button? _next;
    [Export] private TextureRect? _mapBackground;
    [Export] private RunBackdropSet? _backdrops;
    [Export] private ScrollContainer? _optionScroll;

    private readonly UiNodePool<RunMapBranchCmp> _branchPool = new();
    private readonly UiNodePool<RunOptionCmp> _optionPool = new();
    private readonly List<(string Text, string Details, bool Enabled, Action Action)> _pendingOptions = [];
    private RunAdventureService? _service;

    #region 接线与地图

    protected override void InitEvent()
    {
        _branchPool.Configure(_lanes, _branchScene, onCreated: WireBranchCallbacks, onReset: branch => branch.ClearCallbacks());
        _branchPool.ForEach(WireBranchCallbacks);

        if (_leave is not null) Binder.OnPressed(_leave, () => _service?.LeaveNode());
        if (_boss is not null) Binder.OnPressed(_boss, () =>
        {
            if (_service is not null && !_service.StartBoss(out var error) && _text is not null)
                _text.Text = error ?? Localization.Tr("UI_ACTION_BLOCKED");
        });
        if (_next is not null) Binder.OnPressed(_next, () =>
        {
            RunRuntime.Current?.NextRing();
            if (_service is not null) { _service.EnsureMap(); Bind(_service); }
        });
    }

    protected override void OnExitTree()
    {
        _branchPool.ForEach(branch => branch.ClearCallbacks());
        _optionPool.ForEach(row => row.Reset());
    }

    /// <summary>按分支号取得当前活跃的分支组件（供外部/回归测试强类型访问，不依赖路径字符串）。</summary>
    public RunMapBranchCmp? GetBranch(int branchIndex) =>
        _branchPool.FindActive(branch => branch.BranchIndex == branchIndex);

    /// <summary>按分支与步骤取得当前活跃的节点按钮。</summary>
    public BaseKemoButton? GetNodeButton(int branchIndex, int step) =>
        GetBranch(branchIndex)?.FindNodeButton(step);

    public void Bind(RunAdventureService service)
    {
        _service = service;
        service.EnsureMap();
        var map = service.State.Map;
        if (map is null) return;

        if (_mapBackground is not null)
            _mapBackground.Texture = _backdrops?.GetMap(service.State.CurrentRing);

        var branchGroups = GroupNodesByBranch(map.Nodes);
        _branchPool.Configure(_lanes, _branchScene, onCreated: WireBranchCallbacks, onReset: branch => branch.ClearCallbacks());
        _branchPool.Sync(branchGroups, (branchCmp, group, _) =>
        {
            WireBranchCallbacks(branchCmp);
            var branchIndex = group.Branch;
            var selectText = string.Format(
                Localization.Tr(map.SelectedBranch == branchIndex ? "UI_MAP_ROUTE_SELECTED" : "UI_MAP_SELECT_ROUTE"),
                branchIndex + 1);
            var selectDisabled = !service.CanNavigate || map.SelectedBranch != -1 || map.NodeOpen;
            var selectVariation = map.SelectedBranch == branchIndex ? KemoTheme.SelectedVariation : KemoTheme.MapNodeVariation;

            var nodeViews = new List<RunMapNodeView>(group.Nodes.Count);
            foreach (var node in group.Nodes)
            {
                var name = NodeName(node);
                var text = (node.Kind != ERunNodeKind.Shop && node.Completed ? "✓ " : "") + name;
                var disabled = !service.CanNavigate
                    || map.NodeOpen
                    || (node.Kind != ERunNodeKind.Shop && node.Completed)
                    || node.Branch != map.SelectedBranch;
                var variation = map.NodeOpen && node.Branch == map.SelectedBranch && node.Step == map.Position
                    ? KemoTheme.SelectedVariation
                    : KemoTheme.MapNodeVariation;
                nodeViews.Add(new RunMapNodeView(node.Step, text, name, disabled, variation));
            }

            branchCmp.Bind(branchIndex, selectText, selectDisabled, selectVariation, nodeViews);
        });

        var activeBranches = new List<RunMapBranchCmp>(_branchPool.ActiveCount);
        for (var i = 0; i < _branchPool.ActiveCount; i++)
            activeBranches.Add(_branchPool.Items[i]);
        _lines?.Bind(_start, _boss, _routes, _lanes, activeBranches);

        if (_boss is not null)
            _boss.Disabled = !service.CanStartBoss;

        if (_next is not null)
        {
            _next.Visible = service.State.Phase == ERunPhase.RingEnd;
            _next.Disabled = RunRuntime.Current?.HasNextRing() != true;
            _next.Text = Localization.Tr(_next.Visible && _next.Disabled ? "UI_MAP_FINISHED" : "UI_MAP_NEXT_RING");
        }

        _pendingOptions.Clear();
        _optionPool.Configure(_options, _optionScene, onReset: row => row.Reset());
        _optionPool.HideAll();
        _optionScroll?.Hide();

        var active = map.NodeOpen && service.CanNavigate;
        if (_leave is not null)
        {
            _leave.Visible = active && (map.CurrentNode?.Kind == ERunNodeKind.Shop
                || (map.CurrentNode?.Kind == ERunNodeKind.Event && service.CanLeaveCurrentEvent)
                || service.CanSkipVisibleReward);
            _leave.Text = Localization.Tr(map.CurrentNode?.Kind == ERunNodeKind.Shop ? "UI_MAP_RETURN"
                : map.CurrentNode?.Kind == ERunNodeKind.VisibleEvent ? "UI_VISIBLE_SKIP" : "UI_MAP_CONTINUE");
        }

        if (!active)
        {
            if (_nodeTitle is not null)
                _nodeTitle.Text = Localization.Tr("UI_MAP_TITLE");
            if (_text is not null)
                _text.Text = Localization.Tr(service.State.Phase == ERunPhase.RingEnd ? "UI_MAP_RING_COMPLETE" : "UI_MAP_ROUTE_HINT");
            return;
        }

        if (map.CurrentNode?.Kind == ERunNodeKind.Shop) PaintShop();
        else if (map.CurrentNode?.Kind == ERunNodeKind.VisibleEvent) PaintVisibleReward();
        else PaintEvent();
        FlushOptions();
    }

    private void WireBranchCallbacks(RunMapBranchCmp branch)
    {
        branch.BranchSelected = selected => _service?.SelectBranch(selected);
        branch.NodeOpened = (b, s) => _service?.OpenNode(b, s);
    }

    private static List<(int Branch, List<RunMapNode> Nodes)> GroupNodesByBranch(IReadOnlyList<RunMapNode> nodes)
    {
        var map = new SortedDictionary<int, List<RunMapNode>>();
        foreach (var node in nodes)
        {
            if (!map.TryGetValue(node.Branch, out var list))
            {
                list = [];
                map[node.Branch] = list;
            }
            list.Add(node);
        }

        var groups = new List<(int Branch, List<RunMapNode> Nodes)>(map.Count);
        foreach (var (branch, list) in map)
        {
            list.Sort((a, b) => a.Step.CompareTo(b.Step));
            groups.Add((branch, list));
        }
        return groups;
    }

    private string NodeName(RunMapNode node) => node.Kind == ERunNodeKind.Shop ? Localization.Tr("UI_MAP_SHOP") :
        node.VisibleReward is { } reward ? reward.Kind switch
        {
            EVisibleEventKind.Gold => Localization.Tr("UI_VISIBLE_GOLD"),
            EVisibleEventKind.RolePack => string.Format(Localization.Tr("UI_VISIBLE_ROLE_PACK"),
                KemoCard.Mod.Global.Ui.CharacterIdentityLabels.Role(reward.Role, Localization.Tr),
                reward.Prepared ? reward.CardIds.Count : _service?.RolePackSize ?? 0),
            EVisibleEventKind.AllRolesPack => string.Format(Localization.Tr("UI_VISIBLE_ALL_PACK"),
                reward.Prepared ? reward.CardIds.Count : _service?.AllRolesPackSize ?? 0),
            _ => Localization.Tr("UI_MAP_VISIBLE_EVENT"),
        } : Localization.Tr("UI_MAP_EVENT");

    private void PaintVisibleReward()
    {
        if (_service?.State.Map?.CurrentNode is not { } currentNode) return;
        var reward = _service.CurrentVisibleReward;
        if (_nodeTitle is not null) _nodeTitle.Text = NodeName(currentNode);
        if (reward is null)
        {
            if (_text is not null) _text.Text = Localization.Tr("UI_VISIBLE_UNAVAILABLE");
            return;
        }
        var ready = _service.CanClaimVisibleReward();
        if (_text is not null)
        {
            _text.Text = Localization.Tr(!ready ? "UI_VISIBLE_UNAVAILABLE" : reward.Kind == EVisibleEventKind.Gold
                ? "UI_VISIBLE_GOLD_HINT" : "UI_VISIBLE_PACK_HINT");
        }
        var preview = string.Join("\n", reward.CardIds.Select(id => Localization.Tr(_service.Store.TryGetCard(id, out var card) ? card.DisplayNameId : id)));
        AddOption(Localization.Tr("UI_VISIBLE_CLAIM"), preview, ready, () => _service.ClaimVisibleReward());
    }

    #endregion

    #region 事件与商店

    private void PaintEvent()
    {
        if (_service is null) return;
        var evt = _service.CurrentEvent;
        if (_nodeTitle is not null) _nodeTitle.Text = Localization.Tr(evt?.DisplayNameId ?? "UI_MAP_EVENT");
        if (_text is not null) _text.Text = Localization.Tr(evt?.Pages.FirstOrDefault()?.TextId ?? evt?.DescId ?? "UI_EVENT_EMPTY");
        if (evt is null) return;

        foreach (var option in evt.Options.Where(_service.IsVisibleOption))
        {
            var requirements = _service.Requirements(option);
            var details = new List<string>();
            if (option.DescId is not null) details.Add(Localization.Tr(option.DescId));
            details.AddRange(requirements.Select(requirement =>
                (requirement.Passed ? "✓ " : "○ ") + string.Format(Localization.Tr(requirement.TextKey),
                    requirement.Args.Select(arg => arg is string key ? (object)Localization.Tr(key) : arg).ToArray())));
            var enabled = _service.CanChoose(option);
            if (!enabled && requirements.All(requirement => requirement.Passed)) details.Add(Localization.Tr("UI_EVENT_UNSUPPORTED"));
            var chosen = option;
            AddOption(Localization.Tr(option.LabelId), string.Join("\n", details), enabled, () => Choose(chosen));
        }
    }

    private void Choose(EventOptionDto option)
    {
        if (_service is null) return;
        if (!_service.NeedsConsumableReplacement(option) && _service.ChooseOption(option.OptionId)) return;
        var consumableId = option.ItemRewards.FirstOrDefault(id =>
            _service.Store.TryGetItem(id, out var item) && item.Kind == EItemKind.Consumable);
        if (consumableId is null)
        {
            if (_text is not null) _text.Text = Localization.Tr("UI_ACTION_BLOCKED");
            return;
        }

        OpenConsumableReplacement(option, consumableId, []);
    }

    /// <summary>
    /// 库存放不下奖励时逐轮让玩家选择替换槽位；每换掉一个旧消耗品就腾出一个槽位，
    /// 直到整份奖励提交成功，或玩家选择「放弃新增消耗品」（金币等其它奖励照常结算）。
    /// </summary>
    private void OpenConsumableReplacement(EventOptionDto option, string consumableId, List<int> chosenSlots)
    {
        var service = _service;
        if (service is null) return;
        _ = RunUiController.OpenConsumableAsync(new RunConsumableDlgPayload
        {
            ReplacementItemId = consumableId,
            ExcludedSlots = chosenSlots,
            ReplacementChosen = slot =>
            {
                if (slot is null)
                {
                    if (!service.ChooseOption(option.OptionId, chosenSlots, declineConsumables: true) && _text is not null)
                        _text.Text = Localization.Tr("UI_ACTION_BLOCKED");
                    return;
                }

                chosenSlots.Add(slot.Value);
                if (service.ChooseOption(option.OptionId, chosenSlots)) return;
                // 还差槽位：继续替换；已无未选槽位时对话框只剩「放弃」一项。
                OpenConsumableReplacement(option, consumableId, chosenSlots);
            },
        });
    }

    private void PaintShop()
    {
        if (_service?.State.Map?.CurrentNode is not { } currentNode) return;
        var offers = currentNode.Offers;
        if (_nodeTitle is not null) _nodeTitle.Text = Localization.Tr("UI_MAP_SHOP");
        if (_text is not null) _text.Text = Localization.Tr(offers.Count == 0 ? "UI_SHOP_EMPTY" : "UI_SHOP_HINT");

        for (var i = 0; i < offers.Count; i++)
        {
            var index = i;
            var offer = offers[i];
            _service.Store.TryGetItem(offer.ItemId, out var item);
            var name = Localization.Tr(item?.DisplayNameId ?? offer.ItemId);
            var label = offer.Sold ? string.Format(Localization.Tr("UI_SHOP_SOLD"), name)
                : string.Format(Localization.Tr("UI_SHOP_PRICE"), name, offer.Price);
            var enabled = !offer.Sold && item is not null && _service.State.SharedGold >= offer.Price;
            AddOption(label, Localization.Tr(item?.DescId ?? "UI_ITEM_MISSING"), enabled, () => Buy(index));
        }
    }

    private void Buy(int index)
    {
        if (_service?.State.Map?.CurrentNode is not { } currentNode || _service.Buy(index)) return;
        var offer = currentNode.Offers[index];
        if (_service.Store.TryGetItem(offer.ItemId, out var item) && item.Kind == EItemKind.Consumable &&
            _service.State.Items.Consumables.All(id => id is not null))
        {
            _ = RunUiController.OpenConsumableAsync(new RunConsumableDlgPayload
            {
                ReplacementItemId = offer.ItemId,
                ReplacementChosen = slot =>
                {
                    if (slot.HasValue && !_service.Buy(index, slot) && _text is not null)
                        _text.Text = Localization.Tr("UI_ACTION_BLOCKED");
                },
            });
        }
    }

    private void AddOption(string text, string details, bool enabled, Action action) =>
        _pendingOptions.Add((text, details, enabled, action));

    private void FlushOptions()
    {
        if (_pendingOptions.Count == 0)
        {
            _optionPool.HideAll();
            _optionScroll?.Hide();
            return;
        }

        _optionPool.Configure(_options, _optionScene, onReset: row => row.Reset());
        _optionPool.Sync(_pendingOptions, (row, opt, _) => row.Bind(opt.Text, opt.Details, opt.Enabled, opt.Action));
        _optionScroll?.Show();
    }

    #endregion
}