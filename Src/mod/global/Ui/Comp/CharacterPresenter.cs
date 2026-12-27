using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
using KemoCard.Frame.Content;
using KemoCard.Domain.Presentation;
using KemoCard.Domain.Content;
using KemoCard.Domain.Content.Definitions;
using KemoCard.Frame.Logging;
using KemoCard.Frame.UI;

namespace KemoCard.Mod.Global.Ui.Comp;

/// <summary>
/// 角色视觉呈现：优先 SpriteFrames（AnimatedSprite2D），否则 Neutral 立绘（TextureRect）。
/// </summary>
public partial class CharacterPresenter : Control
{
    /// <summary>
    /// 已经报过「缺少 Neutral 立绘」的角色 id，保证同一角色只报一次。
    /// </summary>
    /// <remarks>
    /// 悬停预览（<c>RunTeamEditDlg</c> 的角色池）每次鼠标移入都会重新 <see cref="Bind"/>，
    /// 于是「立绘缺失」这个**内容侧的稳定事实**被反复记录：2026-09-24 的一局游戏里
    /// 5 个角色共刷出 690 条警告（每条还要跟 10 行 C# 堆栈），日志被噪声淹没、真错误反而看不见。
    /// 美术补齐前缺失不会改变，因此按 id 去重；补齐后新角色若仍缺失照样会被记下来。
    /// </remarks>
    private static readonly HashSet<string> MissingPortraitWarnedIds = new(StringComparer.Ordinal);
    private static readonly object WarnGate = new();

    [Export] private TextureRect? _portrait;
    [Export] private AnimatedSprite2D? _animSprite;
    [Export] public Texture2D? FallbackPortrait { get; set; }

    private bool _enableIdleBreath;

    [Export]
    public bool EnableIdleBreath
    {
        get => _enableIdleBreath;
        set
        {
            if (_enableIdleBreath == value)
                return;

            _enableIdleBreath = value;
            if (IsInsideTree())
                SetProcess(value);
        }
    }

    private CharacterDto? _character;
    private CharacterPresentationDto? _presentation;
    private EContentCategory _contentCategory = EContentCategory.Character;
    private SpriteFrames? _frames;
    private Vector2 _frameCanvasSize;
    private IReadOnlyList<string> _animNames = Array.Empty<string>();
    private bool _hasPresentation;
    private int _playSequence;
    private double _breathElapsed;
    private Tween? _fxTween;
    private TaskCompletionSource<bool>? _fxCompletion;
    private int _fxGeneration;

    public bool HasPresentation => _hasPresentation;

    public override void _Ready()
    {
        _breathElapsed = (GetInstanceId() % 97UL) * 0.13;
        SetProcess(EnableIdleBreath);
        FitAnimation();
    }

    public override void _ExitTree()
    {
        CancelFxTween();
        _playSequence++;
        base._ExitTree();
    }

    public override void _Process(double delta)
    {
        if (!EnableIdleBreath || _hasPresentation || _portrait is null || !_portrait.Visible
            || !GodotObject.IsInstanceValid(_portrait) || !UiJuice.CanAnimate(_portrait))
        {
            return;
        }

        _breathElapsed += delta;
        var wave = (float)Math.Sin(_breathElapsed * 2.1);
        _portrait.OffsetTransformVisualOnly = true;
        _portrait.OffsetTransformEnabled = true;
        _portrait.OffsetTransformPivot = Vector2.Zero;
        _portrait.OffsetTransformPivotRatio = new Vector2(0.5f, 0.85f);
        _portrait.OffsetTransformScale = new Vector2(1f + 0.016f * wave, 1f - 0.014f * wave);
        _portrait.OffsetTransformPosition = new Vector2(0f, -1.8f * wave);
    }

    /// <summary>重置受击闪白、预告光、剪影描边、护盾流光、封印去饱和与像素溶解等材质参数（对象池复用时必调）。</summary>
    public void ResetVisualEffects()
    {
        CancelFxTween();
        if (Material is not ShaderMaterial sm || !GodotObject.IsInstanceValid(sm))
            return;

        sm.SetShaderParameter("hit_flash", 0f);
        sm.SetShaderParameter("rim_tint", new Color(1f, 0.85f, 0.4f, 0f));
        sm.SetShaderParameter("outline_color", new Color(1f, 0.85f, 0.4f, 0f));
        sm.SetShaderParameter("shield_glow", 0f);
        sm.SetShaderParameter("desaturate", 0f);
        sm.SetShaderParameter("dissolve", 0f);
    }

    public void SetOutline(Color tint, float width = 1.5f)
    {
        if (Material is not ShaderMaterial sm || !GodotObject.IsInstanceValid(sm))
            return;

        sm.SetShaderParameter("outline_color", tint.A <= 0.001f ? Colors.Transparent : tint);
        sm.SetShaderParameter("outline_width", width);
    }

    public void SetShieldVisual(bool hasShield)
    {
        if (Material is not ShaderMaterial sm || !GodotObject.IsInstanceValid(sm))
            return;

        sm.SetShaderParameter("shield_glow", hasShield ? 1f : 0f);
    }

    public void SetSealedVisual(bool isSealed)
    {
        if (Material is ShaderMaterial sm)
            sm.SetShaderParameter("desaturate", isSealed ? 0.85f : 0f);
    }

    public Task PlayHitFlashAsync(float duration) =>
        PlayFxAsync(duration, (tween, sm) =>
        {
            sm.SetShaderParameter("hit_flash", 1f);
            tween.TweenMethod(
                    Callable.From<float>(v =>
                    {
                        if (GodotObject.IsInstanceValid(sm))
                            sm.SetShaderParameter("hit_flash", v);
                    }),
                    1f, 0f, duration)
                .SetTrans(Tween.TransitionType.Quart).SetEase(Tween.EaseType.Out);
        });

    public Task PlayTelegraphAsync(Color tint, float duration) =>
        PlayFxAsync(duration, (tween, sm) =>
        {
            var half = duration * 0.5f;
            tween.TweenMethod(
                    Callable.From<float>(v =>
                    {
                        if (GodotObject.IsInstanceValid(sm))
                            sm.SetShaderParameter("rim_tint", new Color(tint.R, tint.G, tint.B, v));
                    }),
                    0f, 0.85f, half).SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.Out);
            tween.TweenMethod(
                    Callable.From<float>(v =>
                    {
                        if (GodotObject.IsInstanceValid(sm))
                            sm.SetShaderParameter("rim_tint", new Color(tint.R, tint.G, tint.B, v));
                    }),
                    0.85f, 0f, half).SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
        });

    public Task PlayDissolveOutAsync(float duration) =>
        PlayFxAsync(duration, (tween, sm) =>
        {
            sm.SetShaderParameter("dissolve", 0f);
            tween.TweenMethod(
                    Callable.From<float>(v =>
                    {
                        if (GodotObject.IsInstanceValid(sm))
                            sm.SetShaderParameter("dissolve", v);
                    }),
                    0f, 1f, duration)
                .SetTrans(Tween.TransitionType.Quad).SetEase(Tween.EaseType.In);
        });

    private async Task PlayFxAsync(float duration, Action<Tween, ShaderMaterial> build)
    {
        if (Material is not ShaderMaterial sm || !GodotObject.IsInstanceValid(sm)
            || !IsInsideTree() || duration <= 0f)
        {
            return;
        }

        CancelFxTween();
        var generation = ++_fxGeneration;
        var tween = CreateTween();
        _fxTween = tween;
        var completion = new TaskCompletionSource<bool>();
        _fxCompletion = completion;
        build(tween, sm);
        tween.TweenCallback(Callable.From(() =>
        {
            if (generation != _fxGeneration)
                return;

            _fxTween = null;
            _fxCompletion = null;
            completion.TrySetResult(true);
        }));

        await completion.Task;

        if (generation != _fxGeneration || !GodotObject.IsInstanceValid(this) || !IsInsideTree())
            return;
    }

    /// <summary>取消当前特效 Tween 并唤醒等待方：Godot 的 <c>Tween.Kill()</c> 不会发出 <c>Finished</c>。</summary>
    private void CancelFxTween()
    {
        _fxGeneration++;
        var tween = _fxTween;
        _fxTween = null;
        tween?.Kill();
        var completion = _fxCompletion;
        _fxCompletion = null;
        completion?.TrySetResult(false);
    }

    public override void _Notification(int what)
    {
        if (what == NotificationResized)
        {
            FitAnimation();
        }
    }

    public void Bind(
        string id,
        string artPath,
        CharacterPresentationDto? presentation,
        EContentCategory category = EContentCategory.Character) =>
        Bind(new CharacterDto
        {
            Id = id,
            ArtPath = artPath,
            Presentation = presentation,
        }, category);

    public void Bind(CharacterDto character, EContentCategory category = EContentCategory.Character)
    {
        ArgumentNullException.ThrowIfNull(character);

        _character = character;
        _contentCategory = category;
        _presentation = character.Presentation;
        ClearPresentation();

        if (_presentation is { Kind: EPresentationKind.Spine })
        {
            AppLog.Warning(
                $"CharacterPresenter: Spine not implemented, fallback to portrait. id={character.Id}",
                "CharacterPresenter");
            BindPortrait(character);
            return;
        }

        if (_presentation is { Kind: EPresentationKind.SpriteFrames }
            && !string.IsNullOrWhiteSpace(_presentation.Path))
        {
            var frames = CharacterArtLoader.TryLoadSpriteFrames(_presentation.Path, character.Id, _contentCategory);
            if (frames != null)
            {
                BindSpriteFrames(character, frames, _presentation);
                return;
            }

            AppLog.Warning(
                $"CharacterPresenter: SpriteFrames load failed, fallback to portrait. id={character.Id} path={_presentation.Path}",
                "CharacterPresenter");
        }

        BindPortrait(character);
    }

    public void Play(string animName)
    {
        if (!_hasPresentation || _animSprite == null || _frames == null)
        {
            return;
        }

        var target = animName;
        if (string.IsNullOrWhiteSpace(target) || !_frames.HasAnimation(target))
        {
            target = _presentation?.DefaultAnim ?? "idle";
            if (!_frames.HasAnimation(target))
            {
                AppLog.Warning(
                    $"CharacterPresenter: anim '{animName}' missing and default unavailable. id={_character?.Id}",
                    "CharacterPresenter");
                return;
            }
        }

        _playSequence++;
        _animSprite.Stop();
        _animSprite.Play(target);
    }

    public IReadOnlyList<string> ListAnims() => _animNames;

    public bool HasAnimation(string animName) => _frames?.HasAnimation(animName) == true;

    /// <summary>包含逐帧停顿权重的完整播放时长；缺少动画时返回零。</summary>
    public double GetAnimationDuration(string animName)
    {
        if (_frames == null || !_frames.HasAnimation(animName))
            return 0;

        var speed = _frames.GetAnimationSpeed(animName);
        if (speed <= 0)
            return 0;

        double duration = 0;
        for (var i = 0; i < _frames.GetFrameCount(animName); i++)
            duration += _frames.GetFrameDuration(animName, i);
        return duration / speed;
    }

    /// <summary>播完整段原地动作；后续动作或重新绑定会取消旧动作的待机回切。</summary>
    public async Task PlayOnceAsync(string animName, bool returnToIdle = true)
    {
        var duration = GetAnimationDuration(animName);
        if (duration <= 0 || !IsInsideTree())
            return;

        Play(animName);
        var sequence = _playSequence;
        await ToSignal(GetTree().CreateTimer(duration, processAlways: false), SceneTreeTimer.SignalName.Timeout);
        if (GodotObject.IsInstanceValid(this) && IsInsideTree()
            && sequence == _playSequence && returnToIdle)
            Play(_presentation?.DefaultAnim ?? "idle");
    }

    #region 绑定分支

    private void BindSpriteFrames(
        CharacterDto character,
        SpriteFrames frames,
        CharacterPresentationDto presentation)
    {
        _frames = frames;
        _frameCanvasSize = Vector2.Zero;
        foreach (var animation in frames.GetAnimationNames())
        {
            for (var index = 0; index < frames.GetFrameCount(animation); index++)
            {
                var texture = frames.GetFrameTexture(animation, index);
                if (texture != null)
                {
                    var frameSize = texture.GetSize();
                    _frameCanvasSize = new Vector2(
                        Mathf.Max(_frameCanvasSize.X, frameSize.X),
                        Mathf.Max(_frameCanvasSize.Y, frameSize.Y));
                }
            }
        }
        _hasPresentation = true;
        _animNames = PresentationAnimList.Resolve(frames.GetAnimationNames(), presentation.Anims);

        if (_animSprite != null)
        {
            _animSprite.SpriteFrames = frames;
            // Asset-local pixels: the body's anchor can differ from the canvas
            // center when a tail or weapon occupies asymmetric transparent space.
            _animSprite.Offset = frames.GetMeta("presentation_offset", Vector2.Zero).AsVector2();
            _animSprite.Visible = true;
        }

        if (_portrait != null)
        {
            _portrait.Texture = null;
            _portrait.Visible = false;
        }

        Play(presentation.DefaultAnim);
        FitAnimation();
    }

    private void FitAnimation()
    {
        if (_animSprite == null || _frameCanvasSize.X <= 0 || _frameCanvasSize.Y <= 0
            || Size.X <= 0 || Size.Y <= 0)
        {
            return;
        }

        // Use one canvas for all frames so breathing and tail movement never
        // change the scale or root anchor inside cards, details or combat slots.
        var scale = Mathf.Min(Size.X / _frameCanvasSize.X, Size.Y / _frameCanvasSize.Y);
        _animSprite.Scale = new Vector2(scale, scale);
        _animSprite.Position = Size * 0.5f;
    }

    private void BindPortrait(CharacterDto character)
    {
        ClearPresentation();

        var path = PortraitResolver.ResolveByKey(
            character,
            nameof(EPortraitKey.Neutral),
            relative => CharacterArtLoader.PathExists(relative, character.Id, _contentCategory));

        var texture = string.IsNullOrEmpty(path)
            ? null
            : CharacterArtLoader.TryLoadTexture(path, character.Id, _contentCategory);
        if (string.IsNullOrEmpty(path))
            WarnMissingPortraitOnce(character.Id);
        else if (texture == null)
        {
            AppLog.Warning(
                $"CharacterPresenter: portrait texture load failed. id={character.Id} path={path}",
                "CharacterPresenter");
        }

        if (_portrait != null)
        {
            _portrait.Texture = texture ?? FallbackPortrait;
            _portrait.Visible = _portrait.Texture != null;
            _portrait.TextureFilter = texture is null ? TextureFilterEnum.Nearest : TextureFilterEnum.Linear;
        }
    }

    private void ClearPresentation()
    {
        _playSequence++;
        ResetVisualEffects();
        _frames = null;
        _frameCanvasSize = Vector2.Zero;
        _hasPresentation = false;
        _animNames = Array.Empty<string>();

        if (_animSprite != null)
        {
            _animSprite.Stop();
            _animSprite.SpriteFrames = null;
            _animSprite.Offset = Vector2.Zero;
            _animSprite.Visible = false;
        }
    }

    /// <summary>
    /// 立绘缺失按角色 id 只报一次（去重表见 <see cref="MissingPortraitWarnedIds"/>）。
    /// </summary>
    private static void WarnMissingPortraitOnce(string characterId)
    {
        lock (WarnGate)
        {
            if (!MissingPortraitWarnedIds.Add(characterId))
            {
                return;
            }
        }

        AppLog.Warning(
            $"CharacterPresenter: no Neutral portrait. id={characterId}（同一角色只报一次）",
            "CharacterPresenter");
    }

    #endregion
}