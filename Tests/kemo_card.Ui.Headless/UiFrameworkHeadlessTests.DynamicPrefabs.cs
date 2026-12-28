using System.Reflection;
using Godot;
using KemoCard.Frame.Content;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Domain.Content.Keywords;
using KemoCard.Frame.Gas;
using KemoCard.Domain.Gas;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Orbs;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Global.Ui;
using KemoCard.Mod.Global.Ui.Comp;
using KemoCard.Mod.Global.Ui.Tip;
using KemoCard.Mod.Global.Ui.Toast;
using KemoCard.Mod.Run;
using KemoCard.Mod.Run.Adventure;
using KemoCard.Mod.Run.Ui;
using KemoCard.Mod.Run.Ui.CombatUi;
using KemoCard.Mod.Run.Ui.Items;

namespace KemoCard.Ui.Headless;

public partial class UiFrameworkHeadlessTests
{
    private async Task CharacterKeywordHoverAsync()
    {
        var dialog = GD.Load<PackedScene>("res://Src/mod/global/Ui/CharacterDetailsDlg.tscn").Instantiate<BaseDlg>();
        var layer = GD.Load<PackedScene>("res://Src/mod/global/Ui/Tip/KeywordTipLayer.tscn").Instantiate<KeywordTipService>();
        var viewport = GetViewport();
        var catalog = KeywordCatalog.Shared;
        catalog.TryRegister(new KeywordEntry("test_skill_kw", "HoverSkill", "Skill description"));
        catalog.TryRegister(new KeywordEntry("test_passive_kw", "HoverPassive", "Passive description"));
        try
        {
            AddChild(dialog);
            dialog.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
            dialog.Size = new Vector2(1280, 720);
            dialog.GetNode<Control>("BaseDlgComp").Scale = new Vector2(0.9f, 0.9f);
            ((IWindowLifecycleInvoker)dialog).InvokeInitEvent();
            AddChild(layer);
            var tip = layer.GetNode<Control>("TipRoot");
            var skill = dialog.GetNode<RichTextLabel>("BaseDlgComp/RightCol/SkillRow/RTSkills");
            var passive = skill.GetParent().GetNode<RichTextLabel>("RTPassives");
            skill.Text = "[b]主动技[/b]\n[font_size=16]冰霜剑[/font_size]（技能 6）\n自身获得1层[url=kw:test_skill_kw][极寒龙威][/url]，2回合[普攻伤害+50%]。\n更多说明\n更多说明\n更多说明\n更多说明\n更多说明";
            passive.Text = "[b]被动[/b]\n每回合结束时，自身获得1层[url=kw:test_passive_kw][极寒龙威][/url]。";
            await NextFramesAsync();

            string Title() => tip.GetNode<Control>("TipStack").GetChild<Control>(0).GetNode<Label>("Margin/VBox/Title").Text;
            async Task Move(RichTextLabel label, Vector2 local)
            {
                var point = label.GetGlobalTransformWithCanvas() * local;
                viewport.PushInput(new InputEventMouseMotion { Position = point, GlobalPosition = point, Relative = Vector2.Right }, true);
                await NextFramesAsync();
            }

            var keyword = new Vector2(120, 52);
            var passiveKeyword = new Vector2(220, 31);
            Require(skill.GetCursorShape(keyword) == Control.CursorShape.PointingHand, "skill probe must be on the actual link");
            Require(passive.GetCursorShape(passiveKeyword) == Control.CursorShape.PointingHand, "passive probe must be on the actual link");
            await Move(skill, keyword);
            Require(tip.Visible && Title() == "HoverSkill", "hovering the skill link must show its tooltip");
            await Move(passive, passiveKeyword);
            Require(tip.Visible && Title() == "HoverPassive", "crossing columns must switch keyword tips");
            await Move(skill, keyword);
            skill.GetVScrollBar().Value = 22;
            await NextFramesAsync();
            Require(!tip.Visible, "scrolling the keyword away from a stationary cursor must hide the tip");
            await Move(skill, keyword - new Vector2(0, (float)skill.GetVScrollBar().Value));
            Require(tip.Visible && Title() == "HoverSkill", "hover must follow the scrolled text");
            await Move(skill, new Vector2(10, 30));
            Require(!tip.Visible, "plain text beside the keyword must not show a tip");
            await Move(passive, passiveKeyword);
            await Move(passive, new Vector2(-10, -10));
            Require(!tip.Visible, "leaving the description must hide its tooltip");
        }
        finally
        {
            dialog.Free();
            layer.Free();
            catalog.Unregister("test_skill_kw");
            catalog.Unregister("test_passive_kw");
        }
    }

    private void DialogOpenMovesContentWithBackground()
    {
        (string Scene, string Body, string Content)[] cases =
        [
            ("global/Ui/CardDetailsDlg", "BaseDlgComp", "BaseCardItem"),
            ("global/Ui/AlertDlg", "BaseDlgComp", "BtnRow/BtnOk"),
            ("global/Ui/SettingDlg", "Window", "Margin/VBox/TopBar"),
            ("run/Ui/Items/RunConsumableDlg", "Panel", "Margin/VBox/Title"),
        ];
        foreach (var (scene, bodyPath, contentPath) in cases)
        {
            var dialog = GD.Load<PackedScene>($"res://Src/mod/{scene}.tscn").Instantiate<BaseDlg>();
            var presentation = new KemoCard.Domain.Presentation.DialogPresentation(dialog);
            _stage.AddChild(dialog);
            try
            {
                dialog.Size = new Vector2(720, 540);
                presentation.Enter();
                presentation.Ready();
                var body = dialog.GetNode<Control>(bodyPath);
                var content = body.GetNode<Control>(contentPath);
                var surface = body.GetNodeOrNull<Control>("DlgBg") ?? body;
                var scrim = dialog.GetNode<Control>("Scrim");
                var scale = body.Scale;
                var position = content.Position;
                var cancel = presentation.Open(() => { });
                Require(cancel is not null && body.OffsetTransformEnabled && !body.OffsetTransformVisualOnly &&
                    body.OffsetTransformScale.X < 1f && body.OffsetTransformPosition.Y > 0f && body.Modulate.A == 0f,
                    $"{scene}: the common dialog root must animate from the first frame");
                Require(content.OffsetTransformScale == Vector2.One && content.Position == position &&
                    (surface == body || (surface.OffsetTransformScale == Vector2.One &&
                     surface.OffsetTransformPosition == Vector2.Zero && surface.Modulate == Colors.White)),
                    $"{scene}: dialog children must inherit the animation only once");
                Require(scrim.OffsetTransformPosition == Vector2.Zero && scrim.OffsetTransformScale == Vector2.One &&
                    dialog.Scale == Vector2.One && dialog.OffsetTransformPosition == Vector2.Zero && dialog.Modulate == Colors.White,
                    $"{scene}: the full-screen scrim must stay in place");

                cancel!();
                Require(body.OffsetTransformPosition == Vector2.Zero && body.OffsetTransformScale == Vector2.One &&
                    body.Modulate == Colors.White && body.Scale == scale, $"{scene}: cancelled opening must keep fitted size");
                presentation.Open(() => { });
                presentation.Exit();
                Require(body.OffsetTransformPosition == Vector2.Zero && body.OffsetTransformScale == Vector2.One &&
                    body.Modulate == Colors.White && body.Scale == scale, $"{scene}: cached dialog must not retain animation offsets");
            }
            finally
            {
                presentation.Exit();
                dialog.Free();
            }
        }
    }

    private async Task CardDetailsLayoutAsync()
    {
        var dialog = GD.Load<PackedScene>("res://Src/mod/global/Ui/CardDetailsDlg.tscn").Instantiate<Control>();
        _stage.AddChild(dialog);
        try
        {
            var panel = dialog.GetNode<Control>("BaseDlgComp");
            var card = panel.GetNode<BaseCardItem>("BaseCardItem");
            var body = card.GetNode<Control>("CardBody");
            var stats = body.GetNode<RichTextLabel>("Footer/Stats");
            card.SetData(new CardDto
            {
                CardType = ECardType.Support,
                Stats = new CardStatBlockDto { HpCap = 20, Attack = 2 },
            });
            await NextFramesAsync();
            var initial = body.GetGlobalRect();
            var text = stats.GetParsedText();
            Require(stats.Visible && text.Split(' ', StringSplitOptions.RemoveEmptyEntries).SequenceEqual(["+20", "+2"]),
                "mapped bonuses must show icons and ordered signed values instead of printed names");
            Require(panel.GetGlobalRect().Encloses(initial) &&
                initial.End.X < panel.GetNode<Control>("RTCardDesc").GetGlobalRect().Position.X,
                "detail card must fit inside the left column");

            card.EmitSignal(Control.SignalName.MouseEntered);
            card.EmitSignal(Control.SignalName.MouseExited);
            await NextFramesAsync();
            Require(body.GetGlobalRect().IsEqualApprox(initial), "hover pivot must not shift the detail card");

            card.SetData(new CardDto
            {
                CardType = ECardType.Support,
                Stats = new CardStatBlockDto { HpCap = 20, Defense = 1, HealPower = 1 },
            });
            await NextFramesAsync();
            Require(stats.GetContentWidth() <= stats.Size.X && stats.GetContentHeight() <= stats.Size.Y,
                "three attribute icons and values must fit the footer");
            AttributeIcons.BindContributions(stats, new Dictionary<string, float> { ["CustomStat"] = -3 }, compact: true);
            Require(stats.GetParsedText().Contains("CustomStat-3"), "unknown stat must keep its name and sign");
            card.SetData(new CardDto());
            Require(!stats.Visible && stats.GetParsedText().Length == 0, "pooled card must clear missing stats");
            card.SetData(new CardDto { Stats = new CardStatBlockDto { Defense = 1 } });
            card.SetData(null);
            Require(!stats.Visible && stats.GetParsedText().Length == 0, "empty slot must clear the previous bonus");
        }
        finally
        {
            dialog.QueueFree();
            await NextFramesAsync();
        }
    }

    /// <summary>
    /// 动态预制体扩展性回归：战斗界面在非默认规模下（4 名出战角色、12 张手牌、9 容量充能球、
    /// 动态消耗品槽位）应全部通过池化预制体正常渲染，不越界也不截断。
    /// </summary>
    private async Task DynamicCombatExtensibleCountsAsync()
    {
        var definitions = new GameDefinitionRegistry();
        definitions.Store.CardsMutable["strike"] = new CardDto
        {
            Id = "strike",
            TargetSide = ETargetSide.Enemy,
            TargetScope = ETargetScope.Single,
            CostType = ECostType.Energy,
            Cost = 1,
        };
        var attributes = new Dictionary<string, float>
        {
            [AttributeIds.MaxHealth] = 20,
            [AttributeIds.MaxEnergy] = 5,
            [AttributeIds.InitialEnergy] = 5,
        };

        // 4 名角色，每人抽 3 张手牌 = 共 12 张手牌（突破原静态 3 人 / 2 替补 / 10 手牌硬编码）。
        var party = Enumerable.Range(0, 4).Select(i =>
        {
            var character = CharacterBattleInstance.CreateForTests($"hero{i}", attributes,
                Enumerable.Range(0, 4).Select(j => new CardRuntimeEntry("strike", $"{i}-{j}")));
            character.DrawCards(3);
            character.RefillAvailableEnergy();
            return character;
        }).ToArray();

        using var run = new RunController(new RunMod());
        var simulation = new CombatSimulation(
            new PlayerTeamState(party, 80),
            new EnemyTeamState([new EnemyUnit("e0", "enemy", 30)]),
            new CombatRuleEngine([]),
            definitions,
            initialPhase: ECombatPhase.Player);

        var current = typeof(RunRuntime).GetField("_current", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previous = current.GetValue(null);
        typeof(RunController).GetField("_simulation", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(run, simulation);

        var window = GD.Load<PackedScene>("res://Src/mod/run/Ui/Combat/CombatWin.tscn").Instantiate<CombatWin>();
        var orbQueueCmp = GD.Load<PackedScene>("res://Src/mod/run/Ui/Combat/OrbQueueCmp.tscn").Instantiate<OrbQueueCmp>();
        var viewport = new SubViewport { Size = new Vector2I(1280, 720) };
        AddChild(viewport);
        try
        {
            current.SetValue(null, run);
            viewport.AddChild(window);
            viewport.AddChild(orbQueueCmp);
            var lifecycle = (IWindowLifecycleInvoker)window;
            lifecycle.InvokeInitEvent();
            lifecycle.InvokeOpen();
            await NextFramesAsync();

            for (var i = 0; i < 4; i++)
                Require(window.GetAllyUnit(i) is { Visible: true }, $"ally {i} must be dynamically instantiated");
            var bench = window.GetNode<Container>("FitScale/Root/Middle/PartyRail/BenchScroll/Bench");
            var activeBench = bench.GetChildren().OfType<PartyMemberCmp>().Count(m => m.Visible);
            Require(activeBench == 3, $"4-member party must show 3 bench cards, got {activeBench}");

            var handContainer = window.GetNode<Container>("FitScale/Root/BottomBar/Hand");
            var openingHands = handContainer.GetChildren().OfType<HandSlotCmp>().Count(h => h.Visible && h.HasCard);
            Require(openingHands == 10, $"opening team hand must dynamically instantiate 10 cards, got {openingHands}");

            // 突破原静态 Hand0..Hand9 上限：再动态展示 2 张新抽牌，验证手牌池可无上限平滑扩容至 12。
            window.ShowDrawnCard(3, new KemoCard.Mod.Combat.Presentation.DrawnCard(4, "strike", "extra-1"));
            window.ShowDrawnCard(3, new KemoCard.Mod.Combat.Presentation.DrawnCard(5, "strike", "extra-2"));
            var expandedHands = handContainer.GetChildren().OfType<HandSlotCmp>().Count(h => h.Visible && h.HasCard);
            Require(expandedHands == 12, $"hand pool must dynamically grow past 10 to 12 cards, got {expandedHands}");
            Require(window.GetHandSlot(3, 5) is { Visible: true }, "12th dynamically pooled hand card must be reachable");

            // 9 容量充能球队列（突破原 Orb0..Orb6 静态 7 槽）。
            var expandedOrbs = new OrbQueue(maxCapacity: 9, triggerThreshold: 4);
            orbQueueCmp.Bind(expandedOrbs, _ => null, _ => "Hero");
            var visibleOrbs = orbQueueCmp.GetNode<Container>("Margin/VBox/Slots")
                .GetChildren().OfType<OrbSlotCmp>().Count(s => s.Visible);
            Require(visibleOrbs == 9, $"expanded OrbQueue must instantiate 9 OrbSlotCmp nodes, got {visibleOrbs}");
            orbQueueCmp.PaintOrb(0, "red", 0, 1, _ => null, _ => "Hero");
            orbQueueCmp.PaintOrb(1, "blue", 1, 2, _ => null, _ => "Hero", isEternal: true);
            await orbQueueCmp.FlashSlotAsync(1, 0.05f);
            await orbQueueCmp.FlashAllAsync(0.1f);
            orbQueueCmp.Clear();
            Require(!orbQueueCmp.GetNode<Container>("Margin/VBox/Slots").GetChildren()
                .OfType<OrbSlotCmp>().Any(slot => slot.Occupied), "cleared slots must not retain released orbs");
        }
        finally
        {
            viewport.QueueFree();
            await NextFramesAsync();
            current.SetValue(null, previous);
        }
    }

    /// <summary>
    /// 冒险地图任意拓扑扩展性回归：3 分支 × 4 节点应完整实例化分支与节点预制体并完成连线计算。
    /// </summary>
    private async Task DynamicMapArbitraryTopologyAsync()
    {
        var registry = new GameDefinitionRegistry();
        var map = ResourceLoader.Load<PackedScene>("res://Src/mod/run/Ui/RunAdventureCmp.tscn").Instantiate<RunAdventureCmp>();
        _stage.AddChild(map);
        try
        {
            var nodes = Enumerable.Range(0, 3).SelectMany(branch => Enumerable.Range(0, 4).Select(step => new RunMapNode
            {
                Branch = branch,
                Step = step,
                Kind = step == 1 ? ERunNodeKind.Shop : ERunNodeKind.Event,
            })).ToList();
            var controller = new RunController(new RunMod { Map = new() { Ring = 1, Nodes = nodes } });
            var service = new RunAdventureService(controller, registry);
            map.Size = new Vector2(1000, 520);
            map.Bind(service);
            await NextFramesAsync();

            for (var b = 0; b < 3; b++)
            {
                var branch = map.GetBranch(b);
                Require(branch is { Visible: true } && branch.ActiveNodeCount == 4,
                    $"branch {b} must dynamically create 4 step buttons");
                for (var s = 0; s < 4; s++)
                    Require(map.GetNodeButton(b, s) is { Visible: true }, $"node ({b},{s}) missing");
            }

            var lines = map.GetNode<RunMapLinesCmp>("Map/Lines");
            var wiring2 = lines.ComputeWiring(2);
            Require(wiring2.Frame.Size.X > 0f && wiring2.Frame.Size.Y > 0f,
                "3rd branch must have valid computed wiring frame");

            // 任意拓扑（3 分支 × 4 步）也必须能被服务接受：旧实现把分支边界与
            // Boss 解锁条件写死为 2×3（branch <= 1、恰好 2 个完成节点）。
            Require(service.SelectBranch(2), "third branch must be selectable");
            foreach (var step in new[] { 0, 2, 3 })
            {
                Require(service.OpenNode(2, step), $"third branch step {step} must open");
                Require(service.LeaveNode(), $"third branch step {step} must complete");
            }
            Require(service.CanStartBoss,
                "boss must unlock after all non-shop nodes of the selected branch complete");
        }
        finally
        {
            map.QueueFree();
            await NextFramesAsync();
        }
    }

    /// <summary>
    /// Global 动态预制体回归：ToastLayer 存盘预制体池化、KeywordTipLayer 池化、MenuCardDisplay 任意数量徽章、
    /// SettingDlg 预制体动态生成与 CodexDlg 零静态格子验证。
    /// </summary>
    private async Task DynamicGlobalPrefabsAsync()
    {
        var toastLayer = ResourceLoader.Load<PackedScene>("res://Src/mod/global/Ui/Toast/ToastLayer.tscn").Instantiate<ToastLayer>();
        var tipLayer = ResourceLoader.Load<PackedScene>("res://Src/mod/global/Ui/Tip/KeywordTipLayer.tscn").Instantiate<KeywordTipService>();
        var display = ResourceLoader.Load<PackedScene>("res://Src/mod/global/Ui/Comp/MenuCardDisplay.tscn").Instantiate<MenuCardDisplay>();
        var codexScene = ResourceLoader.Load<PackedScene>("res://Src/mod/global/Ui/CodexDlg.tscn");
        var codex = codexScene.Instantiate();
        var settingScene = ResourceLoader.Load<PackedScene>("res://Src/mod/global/Ui/SettingDlg.tscn");
        var setting = settingScene.Instantiate();
        var alertScene = ResourceLoader.Load<PackedScene>("res://Src/mod/global/Ui/AlertDlg.tscn");
        var alert = alertScene.Instantiate();
        _stage.AddChild(toastLayer);
        _stage.AddChild(tipLayer);
        _stage.AddChild(display);
        _stage.AddChild(codex);
        _stage.AddChild(setting);
        try
        {
            await NextFramesAsync();

            // CodexDlg 场景内不得预摆静态格子。
            var cardGrid = codex.GetNode<Container>("Window/Margin/VBox/TabContainer/UI_CARD/Results/Scroll/Center/GridContainerCardList");
            var charGrid = codex.GetNode<Container>("Window/Margin/VBox/TabContainer/UI_CHARACTER/Results/Scroll/Center/GridContainerCharList");
            Require(cardGrid.GetChildCount() == 0 && charGrid.GetChildCount() == 0,
                "CodexDlg scene must not contain pre-placed static item slots");

            // SettingDlg 场景内不得预摆静态设置行。
            var settingBox = setting.GetNode<Container>("Window/Margin/VBox/TabContainer/UI_MENU_MAIN_SETTING/ScrollContainer/Sheet/SettingVBoxContainer");
            Require(settingBox.GetChildCount() == 0,
                "SettingDlg scene must start empty and instantiate rows dynamically in InitEvent/OnOpen");

            // AlertDlg 的附加勾选默认隐藏，避免影响既有确认框。
            var alertCheck = alert.GetNode<CheckBox>("BaseDlgComp/BtnRow/ChkDontRemind");
            Require(!alertCheck.Visible, "AlertDlg optional checkbox must start hidden");
            alert.Free();

            // MenuCardDisplay 按配置动态生成 3 张展示牌，且可动态改成 5 张。
            var initialProps = display.GetChildren().OfType<BaseCardItem>().Count(p => p.Visible);
            Require(initialProps == 3, $"MenuCardDisplay default emblems should spawn 3 props, got {initialProps}");
            var tex = ResourceLoader.Load<Texture2D>("res://Resource/Asset/Ui/Arcade/CardEmblems/sword.png");
            display.SetEmblems([tex, tex, tex, tex, tex]);
            var expandedProps = display.GetChildren().OfType<BaseCardItem>().Count(p => p.Visible);
            Require(expandedProps == 5, $"MenuCardDisplay should scale dynamically to 5 props, got {expandedProps}");

            // ToastLayer 通过存盘预制体池化显示，且节点留在容器树内不离树泄漏。
            toastLayer.ShowFormatted("Hello Toast 1");
            toastLayer.ShowFormatted("Hello Toast 2");
            var toastContainer = toastLayer.GetNode<VBoxContainer>("ToastContainer");
            Require(toastContainer.GetChildren().OfType<ToastItem>().Count(t => t.Visible) == 2,
                "ToastLayer must pool and show 2 active ToastItem prefabs");

            // KeywordTipLayer 复用池化 KeywordTipPanel。
            tipLayer.ShowCustomTips(display, [("A", "Desc A"), ("B", "Desc B")]);
            var tipStack = tipLayer.GetNode<VBoxContainer>("TipRoot/TipStack");
            Require(tipStack.GetChildren().OfType<KeywordTipPanel>().Count(p => p.Visible) == 2,
                "KeywordTipLayer must pool and show 2 active tip panels");
            tipLayer.HideTips();
            Require(tipStack.GetChildren().OfType<KeywordTipPanel>().Count(p => p.Visible) == 0
                && tipStack.GetChildCount() == 2,
                "HideTips must keep pooled KeywordTipPanel nodes parented and hidden");
        }
        finally
        {
            toastLayer.QueueFree();
            tipLayer.QueueFree();
            display.QueueFree();
            codex.QueueFree();
            setting.QueueFree();
            await NextFramesAsync();
        }
    }
}
