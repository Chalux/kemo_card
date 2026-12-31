using Godot;
using KemoCard.Domain.Presentation;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

/// <summary>
/// 战斗舞台领域背景控制器：双缓冲交叉淡入淡出，支持无贴图领域的氛围色罩回退，
/// 并暴露 <see cref="WaitForStableAsync"/> 供重型截屏特效在换景过渡完成后安全拍快照。
/// </summary>
public sealed class DomainBackdropController
{
    private const float DefaultTransitionSeconds = 0.42f;

    private Control? _backgroundRoot;
    private TextureRect? _baseBackdrop;
    private TextureRect? _slotA;
    private TextureRect? _slotB;
    private ColorRect? _tintOverlay;
    private RunBackdropSet? _backdrops;
    private bool _usingSlotA;
    private string? _activeDomainId;
    private Tween? _transitionTween;
    private TaskCompletionSource? _stableTcs;
    private int _generation;

    public bool IsTransitioning { get; private set; }
    public string? ActiveDomainId => _activeDomainId;

    public void Bind(
        Control? backgroundRoot,
        TextureRect? baseBackdrop,
        TextureRect? slotA,
        TextureRect? slotB,
        RunBackdropSet? backdrops)
    {
        _backgroundRoot = backgroundRoot;
        _baseBackdrop = baseBackdrop;
        _slotA = slotA;
        _slotB = slotB;
        _backdrops = backdrops;

        if (_backgroundRoot is not null && _tintOverlay is null)
        {
            _tintOverlay = new ColorRect
            {
                Name = "DomainTintOverlay",
                MouseFilter = Control.MouseFilterEnum.Ignore,
                Color = Colors.Transparent,
                Visible = false,
            };
            _tintOverlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            _backgroundRoot.AddChild(_tintOverlay);
        }
    }

    public Task WaitForStableAsync(CancellationToken ct = default)
    {
        if (!IsTransitioning || _stableTcs is null)
            return Task.CompletedTask;

        if (!ct.CanBeCanceled)
            return _stableTcs.Task;

        return _stableTcs.Task.WaitAsync(ct);
    }

    public void Reset()
    {
        CancelTween();
        _activeDomainId = null;
        if (_slotA is not null && GodotObject.IsInstanceValid(_slotA))
        {
            _slotA.Visible = false;
            _slotA.Texture = null;
            _slotA.Modulate = Colors.White;
        }
        if (_slotB is not null && GodotObject.IsInstanceValid(_slotB))
        {
            _slotB.Visible = false;
            _slotB.Texture = null;
            _slotB.Modulate = Colors.White;
        }
        if (_tintOverlay is not null && GodotObject.IsInstanceValid(_tintOverlay))
        {
            _tintOverlay.Visible = false;
            _tintOverlay.Color = Colors.Transparent;
        }
    }

    public void SyncImmediate(string? domainId)
    {
        CancelTween();
        _activeDomainId = string.IsNullOrWhiteSpace(domainId) ? null : domainId;
        var tex = _backdrops?.GetDomain(_activeDomainId);
        var active = _usingSlotA ? _slotA : _slotB;
        var other = _usingSlotA ? _slotB : _slotA;

        if (other is not null && GodotObject.IsInstanceValid(other))
        {
            other.Visible = false;
            other.Texture = null;
            other.Modulate = Colors.White;
        }

        if (_activeDomainId is null)
        {
            if (active is not null && GodotObject.IsInstanceValid(active))
            {
                active.Visible = false;
                active.Texture = null;
            }
            SetTintImmediate(Colors.Transparent);
            return;
        }

        if (tex is not null && active is not null && GodotObject.IsInstanceValid(active))
        {
            active.Texture = tex;
            active.Modulate = Colors.White;
            active.Visible = true;
            SetTintImmediate(Colors.Transparent);
        }
        else
        {
            if (active is not null && GodotObject.IsInstanceValid(active))
            {
                active.Visible = false;
                active.Texture = null;
            }
            SetTintImmediate(ResolveFallbackTint(_activeDomainId));
        }
    }

    public async Task TransitionToAsync(string? domainId, CancellationToken ct = default)
    {
        var normalized = string.IsNullOrWhiteSpace(domainId) ? null : domainId;
        if (string.Equals(_activeDomainId, normalized, StringComparison.Ordinal) && !IsTransitioning)
            return;

        if (_backgroundRoot is null || !GodotObject.IsInstanceValid(_backgroundRoot) || !_backgroundRoot.IsInsideTree())
        {
            SyncImmediate(normalized);
            return;
        }

        CancelTween();
        var duration = PresentationSettings.ScaleDuration(DefaultTransitionSeconds);
        if (duration <= 0.01f)
        {
            SyncImmediate(normalized);
            return;
        }

        _activeDomainId = normalized;
        var incomingSlot = _usingSlotA ? _slotB : _slotA;
        var outgoingSlot = _usingSlotA ? _slotA : _slotB;
        var incomingTex = _backdrops?.GetDomain(normalized);
        var targetTint = normalized is not null && incomingTex is null
            ? ResolveFallbackTint(normalized)
            : Colors.Transparent;

        if (incomingSlot is not null && GodotObject.IsInstanceValid(incomingSlot))
        {
            if (incomingTex is not null)
            {
                incomingSlot.Texture = incomingTex;
                incomingSlot.Modulate = Colors.White with { A = 0f };
                incomingSlot.Visible = true;
                incomingSlot.MoveToFront();
            }
            else
            {
                incomingSlot.Visible = false;
                incomingSlot.Texture = null;
            }
        }
        _tintOverlay?.MoveToFront();

        var generation = ++_generation;
        var stableTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _stableTcs = stableTcs;
        IsTransitioning = true;

        var tween = _backgroundRoot.CreateTween().SetParallel(true);
        _transitionTween = tween;

        if (incomingTex is not null && incomingSlot is not null && GodotObject.IsInstanceValid(incomingSlot))
        {
            tween.TweenProperty(incomingSlot, CanvasItem.PropertyName.Modulate.ToString(), Colors.White, duration)
                .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.InOut);
        }
        if (outgoingSlot is not null && GodotObject.IsInstanceValid(outgoingSlot) && outgoingSlot.Visible)
        {
            tween.TweenProperty(outgoingSlot, CanvasItem.PropertyName.Modulate.ToString(), Colors.White with { A = 0f }, duration)
                .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.InOut);
        }
        if (_tintOverlay is not null && GodotObject.IsInstanceValid(_tintOverlay))
        {
            if (targetTint.A > 0.001f)
                _tintOverlay.Visible = true;
            tween.TweenProperty(_tintOverlay, ColorRect.PropertyName.Color.ToString(), targetTint, duration)
                .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.InOut);
        }

        tween.Chain().TweenCallback(Callable.From(() =>
        {
            if (generation != _generation)
                return;

            if (outgoingSlot is not null && GodotObject.IsInstanceValid(outgoingSlot))
            {
                outgoingSlot.Visible = false;
                outgoingSlot.Texture = null;
                outgoingSlot.Modulate = Colors.White;
            }
            if (_tintOverlay is not null && GodotObject.IsInstanceValid(_tintOverlay) && targetTint.A <= 0.001f)
                _tintOverlay.Visible = false;
            _usingSlotA = !_usingSlotA;
            _transitionTween = null;
            IsTransitioning = false;
            _stableTcs = null;
            stableTcs.TrySetResult();
        }));

        if (ct.CanBeCanceled)
        {
            await using var reg = ct.Register(
                static state =>
                {
                    var ctrl = (DomainBackdropController)state!;
                    ctrl.CancelTween();
                },
                this);
            await stableTcs.Task;
        }
        else
        {
            await stableTcs.Task;
        }
    }

    private void SetTintImmediate(Color color)
    {
        if (_tintOverlay is null || !GodotObject.IsInstanceValid(_tintOverlay))
            return;

        _tintOverlay.Color = color;
        _tintOverlay.Visible = color.A > 0.001f;
    }

    private void CancelTween()
    {
        _generation++;
        var tween = _transitionTween;
        _transitionTween = null;
        tween?.Kill();
        IsTransitioning = false;
        var tcs = _stableTcs;
        _stableTcs = null;
        tcs?.TrySetResult();
    }

    private static Color ResolveFallbackTint(string domainId)
    {
        var id = domainId.ToLowerInvariant();
        if (id == "season_spring_domain")
            return new Color(0.08f, 0.42f, 0.22f, 0.28f);
        if (id == "season_summer_domain" || id.Contains("frenzied") || id.Contains("crimson") || id.Contains("blood") || id.Contains("fire"))
            return new Color(0.55f, 0.08f, 0.14f, 0.30f);
        if (id.Contains("void") || id.Contains("abyss") || id.Contains("dream") || id.Contains("eclipse"))
            return new Color(0.12f, 0.06f, 0.34f, 0.34f);
        if (id == "season_winter_domain" || id.Contains("ice") || id.Contains("frost") || id.Contains("glacial") || id.Contains("water"))
            return new Color(0.08f, 0.28f, 0.48f, 0.28f);
        if (id == "season_autumn_domain" || id.Contains("solar") || id.Contains("gold") || id.Contains("star"))
            return new Color(0.48f, 0.34f, 0.08f, 0.26f);
        return new Color(0.16f, 0.10f, 0.32f, 0.26f);
    }
}