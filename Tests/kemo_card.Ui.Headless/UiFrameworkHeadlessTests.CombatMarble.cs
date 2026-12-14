using System.Reflection;
using Godot;
using KemoCard.Frame.Content;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.Gas;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Rules;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Run;
using KemoCard.Mod.Run.Ui;
using KemoCard.Mod.Run.Ui.CombatUi;

namespace KemoCard.Ui.Headless;

public partial class UiFrameworkHeadlessTests
{
    private Task LocalizedHpBarAsync()
    {
        var bar = GD.Load<PackedScene>("res://Src/mod/run/Ui/Combat/HpBarCmp.tscn").Instantiate<HpBarCmp>();
        var previous = TranslationServer.GetLocale();
        try
        {
            var label = bar.GetNode<Label>("Value");
            TranslationServer.SetLocale("zh_CN");
            bar.SetValue(100_000_000, 100_000_000);
            Require(label.Text == "1亿 / 1亿", $"unexpected Chinese HP: {label.Text}");
            TranslationServer.SetLocale("en");
            bar.SetMarbleForecast(12_500_000);
            Require(label.Text == "100m → 12.5m / 100m", $"unexpected English forecast: {label.Text}");
            Require(bar.Current == 100_000_000 && bar.Max == 100_000_000, "formatting must not change HP");
        }
        finally
        {
            TranslationServer.SetLocale(previous);
            bar.Free();
        }
        return Task.CompletedTask;
    }

    private async Task MarbleCCountGlintAsync()
    {
        var panel = GD.Load<PackedScene>("res://Src/mod/run/Ui/Combat/MarblePanelCmp.tscn")
            .Instantiate<MarblePanelCmp>();
        panel.ShowCCountList = true;
        AddChild(panel);
        try
        {
            var list = panel.GetNode<MarbleCCountListCmp>("CCountList");
            list.Visible = true;
            void Counts(int first, int second) => list.SetEntries([
                new MarbleCCountEntry(null, "A", default, first),
                new MarbleCCountEntry(null, "B", default, second),
            ]);
            Counts(0, 1);
            var a = list.GetChild<PanelContainer>(0);
            var b = list.GetChild<PanelContainer>(1);
            var lightA = a.GetNode<Control>("CountGlint");
            var lightB = b.GetNode<Control>("CountGlint");
            Require(!a.Visible && lightB.IsVisibleInTree(), "first positive count must light the new row");
            var box = (StyleBoxFlat)b.GetThemeStylebox("panel");
            var count = b.GetChild<HBoxContainer>(0).GetChild<Label>(1);
            Require(box.ShadowSize > 0 && box.BorderColor == Colors.White, "the full row must light immediately");
            await ToSignal(GetTree().CreateTimer(0.64), SceneTreeTimer.SignalName.Timeout);
            Require(!lightB.Visible && b.Size.X >= 142 && b.Size.Y >= 80, "glint must end on an enlarged row");
            Require(box.ShadowSize == 0 && count.Scale == Vector2.One && count.GetThemeFontSize("font_size") == 40,
                "count must return to the enlarged resting size");
            Counts(1, 1);
            Require(lightA.Visible && !lightB.Visible, "inserting a row must not flash the unchanged character");
            Counts(0, 3);
            Counts(0, 3);
            Require(!lightA.Visible && lightB.Visible, "a repeated sync must preserve the current sweep");
            Counts(0, 2);
            Require(!lightB.Visible && box.ShadowSize == 0 && count.Scale == Vector2.One,
                "decreasing a count must cancel the active flash and pop");
        }
        finally
        {
            panel.QueueFree();
            await NextFramesAsync();
        }
    }

    /// <summary>
    /// 战斗界面场景接线：右栏常驻缩略盘面 + 队列顺序 / 属性、放大预览开关、Esc 关闭、
    /// 状态同步后的队列刷新。使用游戏加载的英文翻译检查最终显示内容。
    /// </summary>
    private async Task CombatMarblePreviewAsync()
    {
        var definitions = new GameDefinitionRegistry();
        var attributes = new Dictionary<string, float>
        {
            [AttributeIds.MaxHealth] = 20,
            [AttributeIds.MaxEnergy] = 5,
            [AttributeIds.InitialEnergy] = 5,
        };
        var party = Enumerable.Range(0, 3)
            .Select(index => CharacterBattleInstance.CreateForTests($"owner{index}", attributes))
            .ToArray();
        using var run = new RunController(new RunMod());
        var simulation = new CombatSimulation(
            new PlayerTeamState(party, 50),
            new EnemyTeamState([new EnemyUnit("e0", "enemy", 20)]),
            new CombatRuleEngine([]),
            definitions,
            initialPhase: ECombatPhase.Player);
        simulation.Marble.BeginTurn(1, 3);
        simulation.Marble.EnqueueBall(new MarbleBallSpec(7, 12f));

        var current = typeof(RunRuntime).GetField("_current", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previous = current.GetValue(null);
        typeof(RunController)
            .GetField("_simulation", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(run, simulation);

        var window = GD.Load<PackedScene>("res://Src/mod/run/Ui/Combat/CombatWin.tscn")
            .Instantiate<CombatWin>();
        var viewport = new SubViewport { Size = new Vector2I(1280, 720) };
        AddChild(viewport);
        var previousLocale = TranslationServer.GetLocale();
        try
        {
            TranslationServer.SetLocale("en");
            current.SetValue(null, run);
            viewport.AddChild(window);
            var lifecycle = (IUILifecycleInvoker)window;
            lifecycle.InvokeInitEvent();
            lifecycle.InvokeOpen();
            await NextFramesAsync();

            var backdrop = window.GetNode<TextureRect>("FitScale/Root/Middle/Arena/Backdrop");
            Require(backdrop.MouseFilter == Control.MouseFilterEnum.Ignore
                && backdrop.Texture?.ResourcePath.EndsWith("/battle-ruins.png") == true,
                "the real battle scene must bind its fallback texture on a non-interactive layer");
            var panel = window.GetNode<MarblePanelCmp>("FitScale/Root/Middle/RightRail/Marble");
            var stats = panel.GetNode<Label>("Margin/VBox/Stats");
            var queue = panel.GetNode<Label>("Margin/VBox/QueueScroll/Queue");
            var board = panel.GetNode<MarbleBoardCmp>("Margin/VBox/Board");
            Require(panel.GetNode<Label>("Margin/VBox/Header/Title").Text == "Marble Board",
                "thumbnail title key was not resolved");
            Require(stats.Text == "Count 0 · Heal 0 · Queue 3 · Live 0 / 20", $"marble stats mismatch: {stats.Text}");
            Require(
                queue.Text == "1. White · Points 1 · Radius 8\n2. White · Points 1 · Radius 8\n3. White · Points 7 · Radius 12",
                $"queue order / attributes mismatch: {queue.Text}");
            Require(board.Runtime == simulation.Marble && board.Size.Y >= 100, "thumbnail board was not bound or laid out");
            Require(panel.GetNode<Button>("Margin/VBox/Header/BtnToggle").Text == "Enlarge",
                "thumbnail toggle text was not localized");

            var toggle = panel.GetNode<Button>("Margin/VBox/Header/BtnToggle");
            toggle.EmitSignal(BaseButton.SignalName.Pressed);
            await NextFramesAsync();
            var preview = window.GetNode<Control>("MarblePreview");
            var large = window.GetNode<MarblePanelCmp>("MarblePreview/Center/Panel");
            Require(preview.Visible, "thumbnail toggle did not open the large preview");
            var endTurn = window.GetNode<Button>("FitScale/Root/BottomBar/Actions/BtnConfirm");
            Require(endTurn.GetFocusModeWithOverride() == Control.FocusModeEnum.None,
                "keyboard navigation must stay inside the large preview");
            Require(large.GetNode<Label>("Margin/VBox/Header/Title").Text == "Marble Board Preview",
                "large preview title key was not resolved");
            Require(large.GetNode<Label>("Margin/VBox/QueueScroll/Queue").Text == queue.Text,
                "large preview must list the same FIFO queue");
            Require(large.GetNode<Label>("Margin/VBox/QueueScroll/Queue").MaxLinesVisible == -1,
                "large preview must not clip the queue");
            var previewBoard = large.GetNode<MarbleBoardCmp>("Margin/VBox/Board");
            var queuedBeforePreviewClick = simulation.Marble.Queue.Count;
            previewBoard._GuiInput(new InputEventMouseButton
            {
                ButtonIndex = MouseButton.Left, Pressed = true, Position = previewBoard.Size / 2f,
            });
            Require(simulation.Marble.Queue.Count == queuedBeforePreviewClick &&
                simulation.Marble.ActiveBalls.Count == 0,
                "clicking the read-only preview must not launch a marble");

            var close = large.GetNode<Button>("Margin/VBox/Header/BtnToggle");
            close.EmitSignal(BaseButton.SignalName.Pressed);
            await NextFramesAsync();
            Require(!preview.Visible, "large preview toggle did not close the overlay");

            simulation.Marble.EnqueueBall(new MarbleBallSpec(4, 9f));
            typeof(CombatWin)
                .GetMethod("SyncFromState", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, null);
            await NextFramesAsync();
            Require(queue.Text.Split('\n').Length == 4, "state sync did not append the queued ball");

            toggle.EmitSignal(BaseButton.SignalName.Pressed);
            await NextFramesAsync();
            Require(preview.Visible, "preview did not reopen");
            for (var i = 0; i < 50; i++)
                simulation.Marble.EnqueueBall(new MarbleBallSpec(i, 8));
            large.Bind(simulation.Marble);
            await NextFramesAsync();
            Require(large.GetNode<ScrollContainer>("Margin/VBox/QueueScroll").GetVScrollBar().Visible,
                "long queues must scroll inside the preview");
            Require(viewport.GetVisibleRect().Encloses(close.GetGlobalRect()), "long queues pushed the close button offscreen");
            viewport.PushInput(new InputEventKey { Keycode = Key.Escape, Pressed = true }, true);
            await NextFramesAsync();
            Require(!preview.Visible, "Escape must close the large preview before other cancel handling");
        }
        finally
        {
            viewport.GuiCancelDrag();
            viewport.QueueFree();
            await NextFramesAsync();
            current.SetValue(null, previous);
            TranslationServer.SetLocale(previousLocale);
        }
    }

    /// <summary>
    /// 弹珠阶段接线：结束回合进入 Marble 后自动展开主盘 / 收起手牌，点击盘面按指针方向发射，
    /// 两颗球打完自动换回下一玩家回合；提前结束按钮常驻但只在合规时可用；敌方标记可点击切换。
    /// </summary>
    private async Task CombatMarblePhaseAsync()
    {
        var definitions = new GameDefinitionRegistry();
        var attributes = new Dictionary<string, float>
        {
            [AttributeIds.MaxHealth] = 20,
            [AttributeIds.MaxEnergy] = 5,
            [AttributeIds.InitialEnergy] = 5,
        };
        var party = Enumerable.Range(0, 3)
            .Select(index => CharacterBattleInstance.CreateForTests($"owner{index}", attributes))
            .ToArray();
        using var run = new RunController(new RunMod());
        var simulation = new CombatSimulation(
            new PlayerTeamState(party, 50),
            new EnemyTeamState([new EnemyUnit("e0", "enemy", 20), new EnemyUnit("e1", "enemy", 20)]),
            new CombatRuleEngine([]),
            definitions,
            initialPhase: ECombatPhase.Player);

        // 玩家阶段开局即发放基础 2 颗弹珠（CombatSimulation 构造时 BeginTurn）。
        Require(simulation.Marble.Queue.Count == 2, "player phase did not seed the base marble queue");

        var current = typeof(RunRuntime).GetField("_current", BindingFlags.Static | BindingFlags.NonPublic)!;
        var previous = current.GetValue(null);
        typeof(RunController)
            .GetField("_simulation", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(run, simulation);

        var window = GD.Load<PackedScene>("res://Src/mod/run/Ui/Combat/CombatWin.tscn")
            .Instantiate<CombatWin>();
        var viewport = new SubViewport { Size = new Vector2I(1280, 720) };
        AddChild(viewport);
        var previousLocale = TranslationServer.GetLocale();
        try
        {
            TranslationServer.SetLocale("en");
            current.SetValue(null, run);
            viewport.AddChild(window);
            var lifecycle = (IUILifecycleInvoker)window;
            lifecycle.InvokeInitEvent();
            lifecycle.InvokeOpen();
            await NextFramesAsync();

            var rootBox = window.GetNode<Control>("FitScale/Root");
            var baseScale = rootBox.Scale;
            var basePos = rootBox.Position;
            var baseSize = rootBox.Size;
            var hand = window.GetNode<Control>("FitScale/Root/BottomBar/Hand");
            var main = window.GetNode<MarblePanelCmp>("MarbleMainLayer/MarbleMain");
            var endTurn = window.GetNode<Button>("FitScale/Root/BottomBar/Actions/BtnConfirm");
            var pause = window.GetNode<Button>("FitScale/Root/Header/Row/BtnPause");
            Require(!main.Visible && hand.Visible, "marble main board must stay hidden during card play");
            Require(!main.GetNode<Button>("Margin/VBox/Header/BtnToggle").Visible,
                "main board must not offer the enlarge toggle");

            // 1) 点击结束回合：进入弹珠阶段，主盘在全局浮层展开且不影响战斗界面排版，敌人 / 技能 / 道具 / 暂停仍在。
            void Click(Control control)
            {
                var point = control.GetGlobalTransformWithCanvas() * (control.Size / 2f);
                viewport.PushInput(new InputEventMouseMotion { Position = point, GlobalPosition = point }, true);
                foreach (var down in new[] { true, false })
                    viewport.PushInput(new InputEventMouseButton { Position = point, GlobalPosition = point, ButtonIndex = MouseButton.Left, Pressed = down, ButtonMask = down ? MouseButtonMask.Left : 0 }, true);
            }
            Click(endTurn);
            await NextFramesAsync();
            Require(simulation.Phase == ECombatPhase.Marble, "end turn did not enter the marble phase");
            Require(main.Visible && !hand.Visible, "marble phase did not expand the main board / collapse the hand");
            Require(rootBox.Scale.IsEqualApprox(baseScale) && rootBox.Position.IsEqualApprox(basePos) && rootBox.Size.IsEqualApprox(baseSize),
                $"floating marble board shifted CombatWin layout: scale={rootBox.Scale} vs {baseScale}, pos={rootBox.Position} vs {basePos}, size={rootBox.Size} vs {baseSize}");
            var mainBoard = main.Board;
            Require(mainBoard is not null && mainBoard.Runtime == simulation.Marble && mainBoard.Interactive && mainBoard.Size.Y >= 360f,
                $"main board was not bound interactively or too small: {mainBoard?.Size}");
            Require(window.GetEnemyUnit(0) is { Visible: true } && window.GetEnemyUnit(1) is { Visible: true },
                "enemies must stay visible during the marble phase");
            Require(!pause.Disabled, "pause entry must stay available during the marble phase");
            Require(endTurn.Text == "End Marbles", $"early end button was not localized: {endTurn.Text}");
            Require(!endTurn.Disabled, "early end must stay available during the marble phase");
            Require(simulation.MarbleFocusedEnemyIndex == 0, "marble phase did not default the focus target");

            // 2) 三行同时亮起时，敌人中心仍可见并可以点选。
            main.SetCCountEntries([
                new MarbleCCountEntry(null, "A", default, 1),
                new MarbleCCountEntry(null, "B", default, 12),
                new MarbleCCountEntry(null, "C", default, 32),
            ]);
            await NextFramesAsync();
            var counts = main.GetNode<MarbleCCountListCmp>("CCountList");
            var bounds = counts.GetGlobalRect();
            Require(bounds.Size.Y >= 240f && bounds.End.X <= viewport.Size.X, $"counts outside the board area: {bounds}");
            for (var i = 0; i < 2; i++)
            {
                var enemy = window.GetEnemyUnit(i)!.GetGlobalRect();
                Require(!bounds.HasPoint(enemy.GetCenter()), $"C-Count list {bounds} covers enemy {i} at {enemy}");
            }
            Click(window.GetEnemyUnit(1)!);
            await NextFramesAsync();
            Require(simulation.MarbleFocusedEnemyIndex == 1, "clicking an enemy did not switch the focus target");
            main.SetCCountEntries([]);

            // 3) 点击盘面发射第一颗：队列 -1、场上出现 1 颗活跃球。
            var board = mainBoard!;
            Click(board);
            Require(simulation.Marble.Queue.Count == 1 && simulation.Marble.ActiveBalls.Count == 1,
                "clicking the main board did not launch the first marble");

            var speed = window.GetNode<Button>("FitScale/Root/BottomBar/Actions/BtnPlayConfirm");
            Click(speed);
            var step = simulation.Marble.StepIndex;
            window._Process(1d / MarblePhysicsConfig.StepsPerSecond);
            Require(simulation.Marble.StepIndex == step + 2, "2× speed must run two fixed physics steps per frame");
            DriveMarble(window, () => simulation.Marble.ActiveBalls.Count > 0);
            Require(simulation.Phase == ECombatPhase.Marble && simulation.Marble.Queue.Count == 1,
                "the first marble did not leave the board while the second stayed queued");

            // 4) 第二颗手动发射；两颗都离盘后自动结算并轮换到下一玩家回合。
            Click(board);
            Require(simulation.Marble.Queue.Count == 0 && simulation.Marble.ActiveBalls.Count == 1,
                "second marble was not launched");

            DriveMarble(window, () => simulation.Phase == ECombatPhase.Marble);
            Require(simulation.Phase == ECombatPhase.Player && simulation.TurnNumber == 2,
                $"two launched marbles did not advance the turn: {simulation.Phase} turn {simulation.TurnNumber}");
            Require(simulation.Marble.Queue.Count == 2, "the next player turn did not seed a fresh marble queue");
            Require(main.Visible && !hand.Visible,
                "the marble board must stay up while the settlement reveal is playing");
            await WaitUntilAsync(() => !main.Visible);
            Require(hand.Visible, "the board did not restore the card-play layout after the settlement reveal");
        }
        finally
        {
            viewport.GuiCancelDrag();
            viewport.QueueFree();
            await NextFramesAsync();
            current.SetValue(null, previous);
            TranslationServer.SetLocale(previousLocale);
        }
    }

    /// <summary>按固定 1/60s 步长驱动战斗界面的弹珠累加器，直到 <paramref name="keepGoing"/> 变 false 或步数耗尽。</summary>
    private static void DriveMarble(CombatWin window, Func<bool> keepGoing)
    {
        for (var i = 0; i < 1800 && keepGoing(); i++)
            window._Process(1.0 / MarblePhysicsConfig.StepsPerSecond);
        var sim = RunRuntime.Current!.Simulation!;
        Require(!keepGoing(), $"marble stepping timed out at step {sim.Marble.StepIndex}, position {sim.Marble.ActiveBalls.FirstOrDefault()?.Position}, paused {RunUiController.IsPauseMenuOpen()}, visible {window.IsVisibleInTree()}");
    }

    /// <summary>按真实帧等待界面条件成立；超时视为失败（结算过场依赖 SceneTreeTimer 推进）。</summary>
    private async Task WaitUntilAsync(Func<bool> condition, double timeoutSeconds = 8d)
    {
        var deadline = Time.GetTicksMsec() + (ulong)(timeoutSeconds * 1000d);
        while (!condition() && Time.GetTicksMsec() < deadline)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        Require(condition(), "timed out waiting for the UI condition");
    }
}
