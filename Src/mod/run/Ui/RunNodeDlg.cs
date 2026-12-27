using KemoCard.Domain.Presentation;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Global.Ui;
using KemoCard.Mod.Global.Ui.Themes;
using KemoCard.Mod.Run.Adventure;
using KemoCard.Mod.Run.Ui.Items;

namespace KemoCard.Mod.Run.Ui;

/// <summary>
/// 独立的事件 / 商店 / 明牌奖励弹窗，避免与地图抢占同一容器空间。
/// </summary>
public partial class RunNodeDlg : BaseDlg
{
    private static readonly Dictionary<string, Texture2D?> KindIconCache = [];

    [Export] private ColorRect? _headerGlow;
    [Export] private Control? _ribbon;
    [Export] private TextureRect? _kindIcon;
    [Export] private Label? _nodeTitle;
    [Export] private Label? _lblGold;
    [Export] private Label? _text;
    [Export] private Container? _options;
    [Export] private ScrollContainer? _optionScroll;
    [Export] private PackedScene? _optionScene;
    [Export] private Button? _leave;

    private readonly UiNodePool<RunOptionCmp> _optionPool = new();
    private readonly List<(string Text, string Details, bool Enabled, Action Action, string? Variation)> _pendingOptions = [];
    private RunAdventureService? _service;
    private int _lastGold = -1;

    public override string UIId => RunUiIds.NodeDialog;
    public override string UIDir => "Src/mod/run/Ui";

    public Button? LeaveButton => _leave;

    public RunOptionCmp[] GetActiveOptions()
    {
        var result = new List<RunOptionCmp>(_optionPool.ActiveCount);
        for (var i = 0; i < _optionPool.ActiveCount; i++)
        {
            var row = _optionPool.Items[i];
            if (row.Visible)
                result.Add(row);
        }
        return result.ToArray();
    }

    protected override void InitEvent()
    {
        if (_leave is not null)
            Binder.OnPressed(_leave, () => _service?.LeaveNode());

        var run = RunRuntime.Current;
        if (run is not null)
        {
            Binder.Add(run.State.OnRunAdventureChanged((_, _) => RefreshFromRuntime(), this).Off);
            Binder.Add(run.State.OnRunPhaseChanged((_, _) => RefreshFromRuntime(), this).Off);
        }
    }

    protected override void OnOpen()
    {
        RefreshFromRuntime();
    }

    protected override void OnExitTree()
    {
        _optionPool.ForEach(row => row.Reset());
        base.OnExitTree();
    }

    private void RefreshFromRuntime()
    {
        var service = RunRuntime.CreateAdventureService();
        if (service is null || service.State.Phase.IsCombatPhase() || service.State.Map is not { NodeOpen: true })
        {
            Close();
            return;
        }

        Bind(service);
    }

    public void Bind(RunAdventureService service)
    {
        _service = service;
        var map = service.State.Map;
        _pendingOptions.Clear();
        _optionPool.Configure(_options, _optionScene, onReset: row => row.Reset());
        _optionPool.HideAll();
        _optionScroll?.Hide();

        if (_lblGold is not null)
        {
            var gold = service.State.SharedGold;
            var goldChanged = _lastGold >= 0 && gold != _lastGold;
            _lastGold = gold;
            _lblGold.Text = gold.ToString();
            if (goldChanged && IsVisibleInTree())
                UiJuice.PlayPop(_lblGold, peakScale: 1.24f, duration: 0.24f, flashColor: KemoPalette.Accent);
        }

        var active = map is { NodeOpen: true } && service.CanNavigate;
        if (_leave is not null)
        {
            _leave.Visible = active && (map?.CurrentNode?.Kind == ERunNodeKind.Shop
                || (map?.CurrentNode?.Kind == ERunNodeKind.Event && service.CanLeaveCurrentEvent)
                || service.CanSkipVisibleReward);
            _leave.Text = Localization.Tr(map?.CurrentNode?.Kind == ERunNodeKind.Shop ? "UI_MAP_RETURN"
                : map?.CurrentNode?.Kind == ERunNodeKind.VisibleEvent ? "UI_VISIBLE_SKIP" : "UI_MAP_CONTINUE");
        }

        if (!active || map?.CurrentNode is not { } currentNode)
            return;

        ApplyKindIcon(currentNode.Kind);
        if (currentNode.Kind == ERunNodeKind.Shop)
            PaintShop();
        else if (currentNode.Kind == ERunNodeKind.VisibleEvent)
            PaintVisibleReward();
        else
            PaintEvent();
        FlushOptions();
    }

    private void ApplyKindIcon(ERunNodeKind kind)
    {
        var (moodMode, ribbonTint) = kind switch
        {
            ERunNodeKind.Shop => (1, new Color(1.35f, 0.96f, 0.42f, 1f)),
            ERunNodeKind.VisibleEvent => (2, new Color(0.55f, 1.32f, 0.86f, 1f)),
            _ => (0, new Color(1.08f, 0.78f, 1.42f, 1f)),
        };

        if (_headerGlow?.Material is ShaderMaterial glowMat)
        {
            glowMat.SetShaderParameter("mood_mode", moodMode);
            glowMat.SetShaderParameter("enable_fx", PresentationSettings.HighVisualEffectsEnabled ? 1f : 0f);
        }

        if (_ribbon is not null)
            _ribbon.SelfModulate = ribbonTint;

        if (_kindIcon is null)
            return;

        var (file, tint) = kind switch
        {
            ERunNodeKind.Shop => ("hud_shop.svg", KemoPalette.Accent),
            ERunNodeKind.VisibleEvent => ("hud_reward.svg", KemoPalette.Heal),
            _ => ("hud_event.svg", new Color("b89aff")),
        };

        if (!KindIconCache.TryGetValue(file, out var texture))
        {
            var path = $"res://Resource/Asset/Icon/Hud/{file}";
            texture = ResourceLoader.Exists(path) ? ResourceLoader.Load<Texture2D>(path) : null;
            KindIconCache[file] = texture;
        }

        _kindIcon.Texture = texture;
        _kindIcon.SelfModulate = tint;
        if (IsVisibleInTree() && texture is not null)
            UiJuice.PlayPop(_kindIcon, peakScale: 1.2f, duration: 0.22f);
    }

    private string NodeName(RunMapNode node) =>
        RunMapNodeText.Name(node, _service?.RolePackSize ?? 0, _service?.AllRolesPackSize ?? 0);

    private void PaintVisibleReward()
    {
        if (_service?.State.Map?.CurrentNode is not { } currentNode)
            return;
        var reward = _service.CurrentVisibleReward;
        if (_nodeTitle is not null)
            _nodeTitle.Text = NodeName(currentNode);
        if (reward is null)
        {
            if (_text is not null)
                _text.Text = Localization.Tr("UI_VISIBLE_UNAVAILABLE");
            return;
        }

        var ready = _service.CanClaimVisibleReward();
        if (_text is not null)
        {
            _text.Text = Localization.Tr(!ready ? "UI_VISIBLE_UNAVAILABLE" : reward.Kind == EVisibleEventKind.Gold
                ? "UI_VISIBLE_GOLD_HINT" : "UI_VISIBLE_PACK_HINT");
        }

        var preview = string.Join("\n", reward.CardIds.Select(id =>
            Localization.Tr(_service.Store.TryGetCard(id, out var card) ? card.DisplayNameId : id)));
        AddOption(Localization.Tr("UI_VISIBLE_CLAIM"), preview, ready, () => _service.ClaimVisibleReward(),
            ready ? KemoTheme.PrimaryVariation : null);
    }

    private void PaintEvent()
    {
        if (_service is null)
            return;
        var evt = _service.CurrentEvent;
        if (_nodeTitle is not null)
            _nodeTitle.Text = Localization.Tr(evt?.DisplayNameId ?? "UI_MAP_EVENT");
        if (_text is not null)
            _text.Text = Localization.Tr(evt?.Pages.FirstOrDefault()?.TextId ?? evt?.DescId ?? "UI_EVENT_EMPTY");
        if (evt is null)
            return;

        foreach (var option in evt.Options.Where(_service.IsVisibleOption))
        {
            var requirements = _service.Requirements(option);
            var details = new List<string>();
            if (option.DescId is not null)
                details.Add(Localization.Tr(option.DescId));
            details.AddRange(requirements.Select(requirement =>
                (requirement.Passed ? "✓ " : "○ ") + string.Format(Localization.Tr(requirement.TextKey),
                    requirement.Args.Select(arg => arg is string key ? (object)Localization.Tr(key) : arg).ToArray())));
            var enabled = _service.CanChoose(option);
            if (!enabled && requirements.All(requirement => requirement.Passed))
                details.Add(Localization.Tr("UI_EVENT_UNSUPPORTED"));
            var chosen = option;
            AddOption(Localization.Tr(option.LabelId), string.Join("\n", details), enabled, () => Choose(chosen));
        }
    }

    private void Choose(EventOptionDto option)
    {
        if (_service is null)
            return;
        if (!_service.NeedsConsumableReplacement(option))
        {
            if (!_service.ChooseOption(option.OptionId))
                ShowBlocked();
            return;
        }

        var consumables = ConsumableRewardIds(_service, option);
        if (consumables.Count == 0)
        {
            ShowBlocked();
            return;
        }

        OpenConsumableReplacement(option, consumables, []);
    }

    private static List<string> ConsumableRewardIds(RunAdventureService service, EventOptionDto option)
    {
        var consumables = new List<string>();
        foreach (var id in option.ItemRewards)
        {
            if (service.Store.TryGetItem(id, out var item) && item.Kind == EItemKind.Consumable)
                consumables.Add(id);
        }

        return consumables;
    }

    private void OpenConsumableReplacement(EventOptionDto option, IReadOnlyList<string> consumables, List<int> chosenSlots)
    {
        if (_service is null || !GodotObject.IsInstanceValid(this))
            return;
        if (chosenSlots.Count >= consumables.Count)
        {
            ShowBlocked();
            return;
        }

        // 第 N 次选择对应第 N 件消耗品奖励：多件奖励按顺序占位，预览必须跟着下一件切换。
        var itemId = consumables[chosenSlots.Count];
        _ = RunUiController.OpenConsumableAsync(new RunConsumableDlgPayload
        {
            ReplacementItemId = itemId,
            ExcludedSlots = chosenSlots.ToArray(),
            ReplacementChosen = slot => OnReplacementChosen(option, consumables, chosenSlots, slot),
        });
    }

    private void OnReplacementChosen(
        EventOptionDto option,
        IReadOnlyList<string> consumables,
        List<int> chosenSlots,
        int? slot)
    {
        if (_service is null || !GodotObject.IsInstanceValid(this))
            return;

        if (slot is null)
        {
            if (!_service.ChooseOption(option.OptionId, chosenSlots, declineConsumables: true))
                ShowBlocked();
            return;
        }

        chosenSlots.Add(slot.Value);
        if (_service.ChooseOption(option.OptionId, chosenSlots))
            return;

        if (chosenSlots.Count < consumables.Count)
            OpenConsumableReplacement(option, consumables, chosenSlots);
        else
            ShowBlocked();
    }

    private void ShowBlocked()
    {
        if (_text is not null && GodotObject.IsInstanceValid(_text))
            _text.Text = Localization.Tr("UI_ACTION_BLOCKED");
    }

    private void PaintShop()
    {
        if (_service?.State.Map?.CurrentNode is not { } currentNode)
            return;
        var offers = currentNode.Offers;
        if (_nodeTitle is not null)
            _nodeTitle.Text = Localization.Tr("UI_MAP_SHOP");
        if (_text is not null)
            _text.Text = Localization.Tr(offers.Count == 0 ? "UI_SHOP_EMPTY" : "UI_SHOP_HINT");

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
        var service = _service;
        if (service is null || service.State.Map?.CurrentNode is not { } currentNode || service.Buy(index))
            return;
        var offer = currentNode.Offers[index];
        if (service.Store.TryGetItem(offer.ItemId, out var item) && item.Kind == EItemKind.Consumable &&
            service.State.Items.Consumables.All(id => id is not null))
        {
            _ = RunUiController.OpenConsumableAsync(new RunConsumableDlgPayload
            {
                ReplacementItemId = offer.ItemId,
                ReplacementChosen = slot =>
                {
                    if (!slot.HasValue)
                        return;
                    if (!service.Buy(index, slot) && _text is not null && GodotObject.IsInstanceValid(_text))
                        _text.Text = Localization.Tr("UI_ACTION_BLOCKED");
                },
            });
        }
    }

    private void AddOption(string text, string details, bool enabled, Action action, string? variation = null) =>
        _pendingOptions.Add((text, details, enabled, action, variation));

    private void FlushOptions()
    {
        if (_pendingOptions.Count == 0)
        {
            _optionPool.HideAll();
            _optionScroll?.Hide();
            return;
        }

        _optionPool.Configure(_options, _optionScene, onReset: row => row.Reset());
        _optionPool.Sync(_pendingOptions, (row, opt, _) => row.Bind(opt.Text, opt.Details, opt.Enabled, opt.Action, opt.Variation));
        _optionScroll?.Show();
        if (IsVisibleInTree())
        {
            for (var i = 0; i < _optionPool.ActiveCount; i++)
                _optionPool.Items[i].PlayEnterStagger(i * 0.035f);
        }
    }
}
