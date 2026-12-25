using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Audio;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Global.Ui;
using KemoCard.Mod.Global.Ui.Comp;
using KemoCard.Mod.Global.Ui.Themes;
using KemoCard.Mod.Run.Adventure;

namespace KemoCard.Mod.Run.Ui;

/// <summary>
/// Run 全幅冒险地图：按 <see cref="RunMapState.Nodes"/> 实际分支与步骤动态池化
/// <see cref="RunMapBranchCmp"/>；点击节点打开独立的 <see cref="RunNodeDlg"/> 弹窗。
/// </summary>
public partial class RunAdventureCmp : BaseCmp
{
	private static readonly Dictionary<string, Texture2D?> NodeIconCache = [];

	[Export] private Control? _mapSurface;
	[Export] private Container? _routes;
	[Export] private Control? _start;
	[Export] private Container? _lanes;
	[Export] private PackedScene? _branchScene;
	[Export] private RunMapLinesCmp? _lines;
	[Export] private Label? _text;
	[Export] private Button? _boss;
	[Export] private Button? _next;
	[Export] private TextureRect? _mapBackground;
	[Export] private ColorRect? _atmosphereOverlay;
	[Export] private PointLight2D? _lanternLight;
	[Export] private RunBackdropSet? _backdrops;

	private readonly UiNodePool<RunMapBranchCmp> _branchPool = new();
	private RunAdventureService? _service;
	private ShaderMaterial? _atmosMat;
	private ShaderMaterial? _bossAuraMat;
	private Color _defaultLanternColor = new(1f, 0.80f, 0.48f, 1f);
	private Color? _hoverLanternColor;
	private double _lanternClock;
	private int _lastSelectedBranch = -1;
	private bool _bossHovered;
	private bool _fxSubscribed;

	/// <summary>打开节点成功后的外部通知（未指定且存在 UIManager 时自动打开 <see cref="RunNodeDlg"/>）。</summary>
	public Action? NodeOpened { get; set; }

	protected override void InitEvent()
	{
		_atmosMat = _atmosphereOverlay?.Material as ShaderMaterial;
		_bossAuraMat = _boss?.Material as ShaderMaterial;
		if (!_fxSubscribed)
		{
			PresentationSettings.HighVisualEffectsChanged += OnHighVisualEffectsChanged;
			_fxSubscribed = true;
		}
		SetProcess(true);

		_branchPool.Configure(_lanes, _branchScene, onCreated: WireBranchCallbacks, onReset: branch => branch.ClearCallbacks());
		_branchPool.ForEach(WireBranchCallbacks);

		if (_boss is not null)
		{
			Binder.OnPressed(_boss, () =>
			{
				if (_service is not null && !_service.StartBoss(out var error) && _text is not null)
					_text.Text = error ?? Localization.Tr("UI_ACTION_BLOCKED");
			});
			Binder.OnMouseEnterExit(
				_boss,
				() =>
				{
					_bossHovered = true;
					_hoverLanternColor = new Color(1.0f, 0.42f, 0.30f, 1f);
					_bossAuraMat?.SetShaderParameter("hover", 1f);
				},
				() =>
				{
					_bossHovered = false;
					_hoverLanternColor = null;
					_bossAuraMat?.SetShaderParameter("hover", 0f);
				});
		}
		if (_next is not null)
		{
			Binder.OnPressed(_next, () =>
			{
				ScreenTransitionService.PlayReveal(EScreenTransitionStyle.MistIris, 0.42f);
				RunRuntime.Current?.NextRing();
				if (_service is not null)
				{
					_service.EnsureMap();
					Bind(_service);
				}
			});
		}

		ApplyHighVisualEffects();
	}

	protected override void OnExitTree()
	{
		if (_fxSubscribed)
		{
			PresentationSettings.HighVisualEffectsChanged -= OnHighVisualEffectsChanged;
			_fxSubscribed = false;
		}
		SetProcess(false);
		_branchPool.ForEach(branch => branch.ClearCallbacks());
	}

	public override void _Process(double delta)
	{
		if (_mapSurface is null || !GodotObject.IsInstanceValid(_mapSurface) || !IsVisibleInTree())
			return;

		var size = _mapSurface.Size;
		if (size.X < 1f || size.Y < 1f)
			return;

		var dt = (float)Math.Clamp(delta, 0d, 0.05d);
		_lanternClock += dt;
		var highFx = PresentationSettings.HighVisualEffectsEnabled && UiJuice.CanAnimate(this);

		var localMouse = _mapSurface.GetLocalMousePosition();
		var norm = new Vector2(
			Math.Clamp(localMouse.X / size.X, 0f, 1f),
			Math.Clamp(localMouse.Y / size.Y, 0f, 1f));
		var inside = localMouse.X >= 0f && localMouse.Y >= 0f && localMouse.X <= size.X && localMouse.Y <= size.Y;

		if (_lanternLight is not null && GodotObject.IsInstanceValid(_lanternLight))
		{
			var targetPos = inside ? localMouse : size * new Vector2(0.5f, 0.56f);
			var followT = 1f - MathF.Exp(-7.5f * dt);
			_lanternLight.Position = _lanternLight.Position.Lerp(targetPos, followT);

			var targetColor = _hoverLanternColor ?? _defaultLanternColor;
			_lanternLight.Color = _lanternLight.Color.Lerp(targetColor, followT);

			var flicker = highFx
				? 1f + 0.07f * MathF.Sin((float)_lanternClock * 5.2f) + 0.04f * MathF.Sin((float)_lanternClock * 9.7f + 1.3f)
				: 1f;
			var baseEnergy = inside ? 0.95f : 0.65f;
			_lanternLight.Energy = (highFx ? baseEnergy : baseEnergy * 0.5f) * flicker;
			_lanternLight.TextureScale = _hoverLanternColor.HasValue ? 1.85f : 2.15f;
		}

		if (_mapBackground is not null && GodotObject.IsInstanceValid(_mapBackground))
		{
			if (highFx)
			{
				UiJuice.EnsureVisualOffset(_mapBackground);
				_mapBackground.OffsetTransformScale = new Vector2(1.03f, 1.03f);
				var targetOffset = (new Vector2(0.5f, 0.5f) - norm) * 12f;
				_mapBackground.OffsetTransformPosition = _mapBackground.OffsetTransformPosition.Lerp(targetOffset, 1f - MathF.Exp(-6f * dt));
			}
			else if (_mapBackground.OffsetTransformEnabled)
			{
				_mapBackground.OffsetTransformScale = Vector2.One;
				_mapBackground.OffsetTransformPosition = Vector2.Zero;
			}
		}
	}

	private void OnHighVisualEffectsChanged() => ApplyHighVisualEffects();

	private void ApplyHighVisualEffects()
	{
		var fx = PresentationSettings.HighVisualEffectsEnabled ? 1f : 0f;
		_atmosMat?.SetShaderParameter("enable_fx", fx);
		_bossAuraMat?.SetShaderParameter("enable_fx", fx);
	}

	public RunMapBranchCmp? GetBranch(int branchIndex) =>
		_branchPool.FindActive(branch => branch.BranchIndex == branchIndex);

	public BaseKemoButton? GetNodeButton(int branchIndex, int step) =>
		GetBranch(branchIndex)?.FindNodeButton(step);

	public void Bind(RunAdventureService service)
	{
		_service = service;
		service.EnsureMap();
		var map = service.State.Map;
		if (map is null) return;

		_atmosMat ??= _atmosphereOverlay?.Material as ShaderMaterial;
		_bossAuraMat ??= _boss?.Material as ShaderMaterial;
		ApplyHighVisualEffects();
		ApplyBiomeAtmosphere(service.State.CurrentRing, service.State.Phase);

		if (_mapBackground is not null)
			_mapBackground.Texture = _backdrops?.GetMap(service.State.CurrentRing);

		var branchGroups = GroupNodesByBranch(map.Nodes);
		var highestCompletedStep = -1;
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
				var completed = node.Kind != ERunNodeKind.Shop && node.Completed;
				var isActive = map.NodeOpen && node.Branch == map.SelectedBranch && node.Step == map.Position;
				if (node.Branch == map.SelectedBranch && node.Completed && node.Step > highestCompletedStep)
					highestCompletedStep = node.Step;

				var caption = (completed ? "✓ " : "") + NodeCaption(node);
				var tooltip = (completed ? "✓ " : "") + name;
				var disabled = !service.CanNavigate
					|| map.NodeOpen
					|| (node.Kind != ERunNodeKind.Shop && node.Completed)
					|| node.Branch != map.SelectedBranch;
				var variation = isActive
					? KemoTheme.SelectedVariation
					: KemoTheme.MapNodeVariation;
				nodeViews.Add(new RunMapNodeView(
					node.Step, caption, tooltip, disabled, variation, NodeIcon(node),
					Completed: completed,
					IsActive: isActive,
					AccentColor: NodeAccentColor(node)));
			}

			branchCmp.Bind(branchIndex, selectText, selectDisabled, selectVariation, nodeViews);
		});

		var activeBranches = new List<RunMapBranchCmp>(_branchPool.ActiveCount);
		for (var i = 0; i < _branchPool.ActiveCount; i++)
			activeBranches.Add(_branchPool.Items[i]);
		var activeStep = map.NodeOpen ? map.Position : highestCompletedStep;
		_lines?.Bind(_start, _boss, _routes, _lanes, activeBranches, map.SelectedBranch, activeStep);

		if (_lastSelectedBranch < 0 && map.SelectedBranch >= 0 && UiJuice.CanAnimate(this))
		{
			var chosen = GetBranch(map.SelectedBranch);
			if (chosen is not null)
			{
				for (var i = 0; i < chosen.ActiveNodeCount; i++)
				{
					var nodeBtn = chosen.GetActiveNodeAt(i);
					if (nodeBtn is not null)
						UiJuice.PlayPop(nodeBtn, 1.12f, 0.24f);
				}
			}
		}
		_lastSelectedBranch = map.SelectedBranch;

		if (_boss is not null)
			_boss.Disabled = !service.CanStartBoss;
		if (_bossAuraMat is not null && GodotObject.IsInstanceValid(_bossAuraMat))
		{
			_bossAuraMat.SetShaderParameter("awake", service.CanStartBoss ? 1f : 0f);
			_bossAuraMat.SetShaderParameter("hover", _bossHovered ? 1f : 0f);
		}

		if (_next is not null)
		{
			_next.Visible = service.State.Phase == ERunPhase.RingEnd;
			_next.Disabled = RunRuntime.Current?.HasNextRing() != true;
			_next.Text = Localization.Tr(_next.Visible && _next.Disabled ? "UI_MAP_FINISHED" : "UI_MAP_NEXT_RING");
		}

		if (_text is not null)
		{
			_text.Text = Localization.Tr(service.State.Phase == ERunPhase.RingEnd
				? "UI_MAP_RING_COMPLETE"
				: "UI_MAP_ROUTE_HINT");
		}
	}

	private void ApplyBiomeAtmosphere(int ring, ERunPhase phase)
	{
		if (phase == ERunPhase.RingEnd)
		{
			_defaultLanternColor = new Color(1.0f, 0.88f, 0.56f, 1f);
			_atmosMat?.SetShaderParameter("fog_color", new Color(0.95f, 0.84f, 0.58f, 0.14f));
			_atmosMat?.SetShaderParameter("ray_color", new Color(1.32f, 1.12f, 0.68f, 0.26f));
			_atmosMat?.SetShaderParameter("fog_density", 0.30f);
			_atmosMat?.SetShaderParameter("ray_strength", 0.85f);
			return;
		}

		if (ring <= 1)
		{
			_defaultLanternColor = new Color(1.0f, 0.80f, 0.48f, 1f);
			_atmosMat?.SetShaderParameter("fog_color", new Color(0.68f, 0.58f, 0.80f, 0.20f));
			_atmosMat?.SetShaderParameter("ray_color", new Color(1.18f, 0.90f, 0.52f, 0.18f));
			_atmosMat?.SetShaderParameter("fog_density", 0.50f);
			_atmosMat?.SetShaderParameter("ray_strength", 0.62f);
		}
		else
		{
			_defaultLanternColor = new Color(0.56f, 0.95f, 0.84f, 1f);
			_atmosMat?.SetShaderParameter("fog_color", new Color(0.28f, 0.64f, 0.60f, 0.28f));
			_atmosMat?.SetShaderParameter("ray_color", new Color(0.62f, 1.12f, 0.92f, 0.16f));
			_atmosMat?.SetShaderParameter("fog_density", 0.72f);
			_atmosMat?.SetShaderParameter("ray_strength", 0.45f);
		}
	}

	private static Color NodeAccentColor(RunMapNode node) => node.Kind switch
	{
		ERunNodeKind.Shop => new Color(1.0f, 0.74f, 0.30f, 1f),
		ERunNodeKind.VisibleEvent => node.VisibleReward?.Kind == EVisibleEventKind.Gold
			? new Color(1.0f, 0.86f, 0.34f, 1f)
			: new Color(0.46f, 0.94f, 0.70f, 1f),
		_ => new Color(0.76f, 0.58f, 1.0f, 1f),
	};

	private void WireBranchCallbacks(RunMapBranchCmp branch)
	{
		branch.BranchSelected = selected =>
		{
			Sound.PlayCue(SoundCues.MapStep, pitchScale: 0.96f);
			_service?.SelectBranch(selected);
		};
		branch.NodeOpened = (b, s) =>
		{
			Sound.PlayCue(SoundCues.MapStep, pitchScale: 1.08f);
			if (_service is null)
				return;
			_service.OpenNode(b, s);
			if (_service.State.Map is { NodeOpen: true })
			{
				if (NodeOpened is not null)
					NodeOpened.Invoke();
				else if (UIManager.Instance is not null)
					_ = RunUiController.OpenNodeDialogAsync();
			}
		};
		branch.HoverChanged = (index, hovered) => _lines?.SetHoveredBranch(hovered ? index : -1);
		branch.NodeHoverTintChanged = tint => _hoverLanternColor = tint;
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

	private string NodeCaption(RunMapNode node) => node.Kind switch
	{
		ERunNodeKind.Shop => Localization.Tr("UI_MAP_SHOP"),
		ERunNodeKind.VisibleEvent => node.VisibleReward?.Kind switch
		{
			EVisibleEventKind.Gold => Localization.Tr("UI_MAP_NODE_GOLD"),
			EVisibleEventKind.RolePack => Localization.Tr("UI_MAP_NODE_ROLE_PACK"),
			EVisibleEventKind.AllRolesPack => Localization.Tr("UI_MAP_NODE_ALL_PACK"),
			EVisibleEventKind.RelicChoice => Localization.Tr("UI_MAP_NODE_RELIC"),
			_ => Localization.Tr("UI_MAP_EVENT"),
		},
		_ => Localization.Tr("UI_MAP_EVENT"),
	};

	private static Texture2D? NodeIcon(RunMapNode node)
	{
		var key = node.Kind switch
		{
			ERunNodeKind.Shop => "shop",
			ERunNodeKind.VisibleEvent => node.VisibleReward?.Kind switch
			{
				EVisibleEventKind.Gold => "gold",
				EVisibleEventKind.RolePack => "rolepack",
				EVisibleEventKind.AllRolesPack => "allpack",
				EVisibleEventKind.RelicChoice => "relic",
				_ => "event",
			},
			_ => "event",
		};

		if (NodeIconCache.TryGetValue(key, out var cached))
			return cached;

		var texture = GD.Load<Texture2D>($"res://Resource/Asset/Ui/Arcade/MapIcons/{key}.png");
		NodeIconCache[key] = texture;
		return texture;
	}

	private string NodeName(RunMapNode node) => node.Kind == ERunNodeKind.Shop ? Localization.Tr("UI_MAP_SHOP") :
		node.VisibleReward is { } reward ? reward.Kind switch
		{
			EVisibleEventKind.Gold => Localization.Tr("UI_VISIBLE_GOLD"),
			EVisibleEventKind.RolePack => string.Format(Localization.Tr("UI_VISIBLE_ROLE_PACK"),
				CharacterIdentityLabels.Role(reward.Role, Localization.Tr),
				reward.Prepared ? reward.CardIds.Count : _service?.RolePackSize ?? 0),
			EVisibleEventKind.AllRolesPack => string.Format(Localization.Tr("UI_VISIBLE_ALL_PACK"),
				reward.Prepared ? reward.CardIds.Count : _service?.AllRolesPackSize ?? 0),
			_ => Localization.Tr("UI_MAP_VISIBLE_EVENT"),
		} : Localization.Tr("UI_MAP_EVENT");
}
