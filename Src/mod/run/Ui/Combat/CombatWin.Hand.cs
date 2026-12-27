using Godot;
using KemoCard.Frame.Audio;
using KemoCard.Domain.Audio;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Mod.Combat;
using KemoCard.Mod.Combat.Commands;
using KemoCard.Mod.Combat.Runtime;
using KemoCard.Mod.Combat.StateMachine;
using KemoCard.Mod.Global.Ui.Themes;

namespace KemoCard.Mod.Run.Ui.CombatUi;

public partial class CombatWin
{
    private sealed record CardDrag(HandSlotCmp Hand, int SlotIndex, HandCardChoice Choice, CardDto Card, bool Aimed);
    private CardDrag? _drag;
    private Vector2 _aimPoint;
    private bool _dropValid;
    private float _aimFlowTime;
    private CombatTargetRef? _aimTarget;

    #region 手牌拖放

    private Variant BeginCardDrag(HandSlotCmp hand, int owner, CardDto card)
    {
        var simulation = Simulation;
        if (_dropSurface is null || _ui is null || simulation?.Phase != ECombatPhase.Player ||
            _ui.PendingMode is ECombatPendingMode.PickDiscard or ECombatPendingMode.PickActiveTarget ||
            !_ui.CanControl(owner) || !CombatCommandValidator.TryGetCharacter(simulation, owner, out var character, out _) ||
            !_ui.CanSelectHandCard(character.IsSealed, false) || hand.RuntimeInstanceId is not { } id ||
            character.HandSlots[hand.SlotIndex].RuntimeInstanceId != id)
            return default;

        var choice = new HandCardChoice(owner, id);
        _ui.TrySelectSlot(owner);
        var aimed = CombatTargeting.RequiresExplicitTarget(card);
        if (aimed)
            _ui.TogglePending(choice, ECombatPendingMode.PickTarget);
        SyncFromState();
        _drag = new CardDrag(hand, hand.SlotIndex, choice, card, aimed);
        hand.BeginDrag();
        UpdateAllyEnergyPreviews(simulation);
        _aimPoint = _dropSurface.GetLocalMousePosition();
        _dropValid = false;
        _dropSurface.Show();
        return id;
    }

    private bool PreviewDrop(Vector2 point, Variant data)
    {
        if (_drag is not { } drag || _dropSurface is null)
            return false;
        var canvasPoint = _dropSurface.GetGlobalTransformWithCanvas() * point;
        if (!drag.Aimed)
            drag.Hand.FollowPointer(canvasPoint);
        _aimPoint = point;
        var wasValid = _dropValid;
        _dropValid = TryResolveDrop(canvasPoint, data, out var target);
        _aimTarget = _dropValid ? target : null;
        if (!wasValid && _dropValid)
            Sound.PlayCue(SoundCues.AimLock);
        drag.Hand.SetPreviewTarget(_aimTarget);
        _dropSurface.QueueRedraw();
        return _dropValid;
    }

    private bool TryResolveDrop(Vector2 canvasPoint, Variant data, out CombatTargetRef? target)
    {
        target = null;
        var simulation = Simulation;
        if (_drag is not { } drag || data.VariantType != Variant.Type.String ||
            data.AsString() != drag.Choice.RuntimeInstanceId || simulation?.Phase != ECombatPhase.Player ||
            _ui is not { InputLocked: false } || !ContainsPoint(_battlefield, canvasPoint))
            return false;

        var owner = drag.Choice.CharacterIndex;
        var character = simulation.PlayerTeam.Characters[owner];
        if (character.IsSealed || drag.Hand.RuntimeInstanceId != drag.Choice.RuntimeInstanceId ||
            character.HandSlots[drag.SlotIndex].RuntimeInstanceId != drag.Choice.RuntimeInstanceId)
            return false;
        if (!drag.Aimed)
            return true;

        for (var i = 0; i < _allyPool.ActiveCount; i++)
        {
            var ally = _allyPool.Items[i];
            if (ContainsPoint(ally, canvasPoint))
                target = new CombatTargetRef(ECombatSide.Player, ally.SlotIndex);
        }
        for (var i = 0; i < _enemyPool.ActiveCount; i++)
        {
            var enemy = _enemyPool.Items[i];
            if (ContainsPoint(enemy, canvasPoint))
                target = new CombatTargetRef(ECombatSide.Enemy, enemy.EnemyIndex);
        }
        return target is { } unit && CombatTargeting.IsLegalTarget(simulation, drag.Card, owner, unit);
    }

    private static bool ContainsPoint(Control? control, Vector2 canvasPoint) =>
        control is not null && control.IsVisibleInTree() &&
        new Rect2(Vector2.Zero, control.Size).HasPoint(control.GetGlobalTransformWithCanvas().AffineInverse() * canvasPoint);

    private void DropCard(Vector2 point, Variant data)
    {
        if (_drag is not { } drag || _dropSurface is null ||
            !TryResolveDrop(_dropSurface.GetGlobalTransformWithCanvas() * point, data, out var target))
            return;

        // 成功时保留释放位置，交给结算表现从这里把原牌飞向墓地。
        FinishCardDrag(returnToHand: false);
        if (!ApplyCommand(new PlayCardCommand(drag.Choice.CharacterIndex, drag.SlotIndex,
            target is { } unit ? [unit] : [], drag.Choice.RuntimeInstanceId)))
            drag.Hand.EndDrag();
    }

    private void FinishCardDrag(bool returnToHand = true)
    {
        if (_drag is not { } drag)
            return;
        _drag = null;
        drag.Hand.SetPreviewTarget(null);
        _dropSurface?.Hide();
        if (returnToHand)
            drag.Hand.EndDrag();
        ClearPendingState();
        UpdateAllyEnergyPreviews(Simulation);
    }

    private static int ComputeCardEnergyPreviewCost(CombatSimulation simulation, int owner, int handSlotIndex, CardDto card)
    {
        if (owner < 0 || owner >= simulation.PlayerTeam.Characters.Count)
            return 0;

        var character = simulation.PlayerTeam.Characters[owner];
        if (card.CostType == ECostType.X)
            return Math.Max(0, character.AvailableEnergy);

        if (card.CostType != ECostType.Energy)
            return 0;

        if (handSlotIndex >= 0 && handSlotIndex < character.HandSlots.Count)
            return CardCostCalculator.Compute(simulation, owner, character.HandSlots[handSlotIndex], card);

        return CardCostCalculator.Compute(card);
    }

    /// <summary>根据当前拖拽或待选目标卡牌，刷新对应友方角色头顶能量条的预计扣除高亮。</summary>
    private void UpdateAllyEnergyPreviews(CombatSimulation? simulation)
    {
        var previewOwner = -1;
        var previewCost = 0;

        if (simulation is not null && _drag is { } drag)
        {
            previewOwner = drag.Choice.CharacterIndex;
            previewCost = ComputeCardEnergyPreviewCost(simulation, previewOwner, drag.SlotIndex, drag.Card);
        }
        else if (simulation is not null && _ui?.PendingMode == ECombatPendingMode.PickTarget
            && _ui.PendingCard is { } pending
            && TryGetPendingCard(simulation, out var pendingCard, out var pendingSlot))
        {
            previewOwner = pending.CharacterIndex;
            previewCost = ComputeCardEnergyPreviewCost(simulation, previewOwner, pendingSlot, pendingCard);
        }

        for (var i = 0; i < _allyPool.ActiveCount; i++)
        {
            var ally = _allyPool.Items[i];
            ally.SetEnergyPreview(ally.SlotIndex == previewOwner ? previewCost : 0);
        }
    }

    private void CancelCardDrag()
    {
        if (_drag is null)
            return;
        Sound.PlayCue(SoundCues.UiCancel);
        GetViewport().GuiCancelDrag();
        // 引擎通常同步发 DragEnd；窗口失焦时也可能已先清掉原生拖放。
        if (_drag is not null)
        {
            FinishCardDrag();
            SyncFromState();
        }
    }

    public override void _Notification(int what)
    {
        if (_drag is null)
            return;
        if (what == NotificationDragEnd)
        {
            FinishCardDrag();
            SyncFromState();
        }
        else if (what == NotificationWMWindowFocusOut || (what == NotificationVisibilityChanged && !IsVisibleInTree()))
            CancelCardDrag();
    }

    public override void _Input(InputEvent @event)
    {
        var isCancel = @event.IsActionPressed("ui_cancel") ||
            @event is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true };
        if (!isCancel)
            return;

        if (_drag is not null)
        {
            GetViewport().SetInputAsHandled();
            CancelCardDrag();
            return;
        }

        // 右键取消「待选目标 / 待弃牌」必须挂在 _Input：整屏都被容器铺满，
        // 鼠标事件在 GUI 阶段就被 mouse_filter 吃掉，永远到不了 _UnhandledInput。
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Right, Pressed: true })
            CancelPendingByRightClick();
    }

    private void DrawCardAim()
    {
        if (_drag is not { } drag || _dropSurface is not { } surface || _battlefield is null)
            return;
        var toLocal = surface.GetGlobalTransformWithCanvas().AffineInverse();
        var color = _dropValid
            ? _aimTarget is { Side: ECombatSide.Enemy } ? KemoPalette.Danger : KemoPalette.Accent
            : KemoPalette.TextSecondary;
        if (!drag.Aimed)
        {
            var rect = (toLocal * _battlefield.GetGlobalTransformWithCanvas()) * new Rect2(Vector2.Zero, _battlefield.Size);
            var pulse = 0.5f + 0.5f * MathF.Sin(_aimFlowTime * 5.2f);
            surface.DrawRect(rect, color with { A = _dropValid ? 0.08f + 0.04f * pulse : 0.025f }, true);
            surface.DrawRect(rect, color with { A = _dropValid ? 0.42f + 0.18f * pulse : 0.28f }, false, 1.5f);

            var inset = _dropValid ? 2f * (1f - pulse) : 0f;
            var r = rect.Grow(-inset);
            const float leg = 22f;
            var bracketColor = color with { A = _dropValid ? 0.95f : 0.55f };
            var bw = _dropValid ? 3.5f : 2.5f;
            // 四角 L 型能量框。
            surface.DrawLine(r.Position, r.Position + new Vector2(leg, 0f), bracketColor, bw);
            surface.DrawLine(r.Position, r.Position + new Vector2(0f, leg), bracketColor, bw);
            var tr = new Vector2(r.End.X, r.Position.Y);
            surface.DrawLine(tr, tr + new Vector2(-leg, 0f), bracketColor, bw);
            surface.DrawLine(tr, tr + new Vector2(0f, leg), bracketColor, bw);
            var bl = new Vector2(r.Position.X, r.End.Y);
            surface.DrawLine(bl, bl + new Vector2(leg, 0f), bracketColor, bw);
            surface.DrawLine(bl, bl + new Vector2(0f, -leg), bracketColor, bw);
            surface.DrawLine(r.End, r.End + new Vector2(-leg, 0f), bracketColor, bw);
            surface.DrawLine(r.End, r.End + new Vector2(0f, -leg), bracketColor, bw);

            if (_dropValid)
            {
                const float dash = 14f;
                const float gap = 14f;
                const float stride = dash + gap;
                var travel = (_aimFlowTime * 48f) % stride;
                var dashCol = color with { A = 0.7f };
                for (var x = r.Position.X + leg + travel; x < r.End.X - leg; x += stride)
                {
                    var xEnd = MathF.Min(x + dash, r.End.X - leg);
                    surface.DrawLine(new Vector2(x, r.Position.Y), new Vector2(xEnd, r.Position.Y), dashCol, 2f);
                    var bx = r.End.X - (x - r.Position.X);
                    var bxEnd = MathF.Max(bx - dash, r.Position.X + leg);
                    surface.DrawLine(new Vector2(bx, r.End.Y), new Vector2(bxEnd, r.End.Y), dashCol, 2f);
                }
            }
            return;
        }

        var start = toLocal * drag.Hand.GetGlobalTransformWithCanvas() * new Vector2(drag.Hand.Size.X * 0.5f, 0f);
        var bend = Mathf.Clamp(start.DistanceTo(_aimPoint) * 0.36f, 28f, 105f);
        var control = start + Vector2.Up * bend;
        var direction = control.DirectionTo(_aimPoint);
        if (direction.IsZeroApprox())
            direction = Vector2.Up;
        var basePoint = _aimPoint - direction * 13f;
        var dotCount = Mathf.Clamp((int)(start.DistanceTo(basePoint) / 18f), 4, 36);
        var phase = (_aimFlowTime * 2.2f) % 1f;
        for (var i = 0; i < dotCount; i++)
        {
            var t = (i + phase) / dotCount;
            if (t >= 0.99f)
                continue;
            var center = start.Lerp(control, t).Lerp(control.Lerp(basePoint, t), t);
            var radius = Mathf.Lerp(2.4f, 4.4f, t);
            surface.DrawCircle(center, radius * 1.75f, color with { A = 0.24f }, antialiased: true);
            surface.DrawCircle(center, radius, color, antialiased: true);
        }

        var wing = direction.Orthogonal() * 7.5f;
        surface.DrawColoredPolygon([_aimPoint, basePoint + wing, basePoint - wing], color);

        if (_dropValid)
        {
            var ringRadius = 15f + 2f * MathF.Sin(_aimFlowTime * 8f);
            surface.DrawArc(_aimPoint, ringRadius, 0f, MathF.Tau, 24, color with { A = 0.72f }, 2f, antialiased: true);
            var spin = _aimFlowTime * 2.8f;
            for (var k = 0; k < 4; k++)
            {
                var ang = spin + k * (MathF.PI * 0.5f);
                var dir = new Vector2(MathF.Cos(ang), MathF.Sin(ang));
                surface.DrawLine(_aimPoint + dir * (ringRadius - 4f), _aimPoint + dir * (ringRadius + 5f), color, 2f, antialiased: true);
            }
        }
    }

    #endregion
}