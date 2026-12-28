using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Domain.Content.Keywords;
using KemoCard.Frame.Logging;
using KemoCard.Frame.UI;

namespace KemoCard.Mod.Global.Ui.Tip;

/// <summary>
/// 顶层词条提示服务：相对锚点显示多条堆叠 tip，支持左右偏好与贴边翻转。
/// </summary>
public partial class KeywordTipService : CanvasLayer
{
    public const string PanelScenePath = "res://Src/mod/global/Ui/Tip/KeywordTipPanel.tscn";

    public static KeywordTipService? Current { get; private set; }

    [Export] private Control? _tipRoot;
    [Export] private VBoxContainer? _tipStack;
    [Export] private RichTextLabel? _hitText;
    [Export] private PackedScene? _panelScene;
    [Export] private float _gap = 8f;
    [Export] private Vector2 _fallbackViewportSize = new(1280f, 720f);

    private static readonly string[] KeywordFonts = ["normal_font", "bold_font", "italics_font", "bold_italics_font", "mono_font"];
    private ulong _hitSource;
    private string? _hitMarkup;

    private readonly UiNodePool<KeywordTipPanel> _panelPool = new();
    private Control? _currentAnchor;

    /// <summary>按锚点动态订阅的独立账本：换锚点时只拆这一条，不影响其它订阅（见 ui-mod-binding 规格 §4.3）。</summary>
    private readonly BindingScope _anchorBinder = new();
    private TipSide _pendingPreferSide = TipSide.Right;
    private bool _pendingShow;

    public override void _EnterTree()
    {
        base._EnterTree();
        Current = this;
        EnsurePanelScene();
        _panelPool.Configure(_tipStack, _panelScene);
    }

    /// <summary>框架唯一离场入口。sealed：子类不得 override —— 请改 override OnExitTree。</summary>
    public sealed override void _ExitTree()
    {
        try { OnExitTree(); }
        finally
        {
            DetachAnchorWatcher();
            if (Current == this) Current = null;
            base._ExitTree();
        }
    }

    /// <summary>框架级离场生命周期：订阅由 _anchorBinder 负责，这里只做非订阅类清理。</summary>
    protected virtual void OnExitTree() { }

    /// <summary>用控件收到的局部鼠标坐标定位词条，不在悬浮回调里重新取系统指针位置。</summary>
    public static void BindKeywordHover(BindingScope binder, RichTextLabel? label)
    {
        if (label is null)
            return;

        var scroll = label.GetVScrollBar();
        Vector2? pointer = null;
        string? shown = null;

        void Refresh()
        {
            if (pointer is not { } pos || Current is not { } service)
                return;

            var meta = service.KeywordAt(label, pos);
            if (meta == shown && service._currentAnchor == label)
                return;

            shown = meta;
            if (CardDescBuilder.TryParseKeywordMeta(meta, out var id))
                service.ShowTips(label, [new KeywordTipRequest(id)]);
            else
                service.HideTips(label);
        }

        void OnInput(InputEvent input)
        {
            if (input is not InputEventMouseMotion motion)
                return;
            pointer = motion.Position;
            Refresh();
        }

        void OnExit()
        {
            pointer = null;
            shown = null;
            Current?.HideTips(label);
        }

        binder.Bind(() => label.GuiInput += OnInput, () => label.GuiInput -= OnInput);
        binder.Bind(() => label.MouseExited += OnExit, () => label.MouseExited -= OnExit);
        binder.OnValueChanged(scroll, _ => Refresh());
        binder.Add(OnExit);
    }

    // 共用一份不可见的富文本排版。只在查询副本中将链接转成 hint，让 Godot 按实际字形、
    // 换行和滚动量做点查询，原文保留链接和点击行为，也不会弹出第二个系统提示。
    private string KeywordAt(RichTextLabel label, Vector2 position)
    {
        if (_hitText is not { } hit)
            return "";

        var source = label.Text;
        if (_hitSource != label.GetInstanceId() || _hitMarkup != source || hit.Size != label.Size)
        {
            _hitSource = label.GetInstanceId();
            _hitMarkup = source;
            hit.Size = label.Size;
            hit.AutowrapMode = label.AutowrapMode;
            hit.ScrollActive = label.ScrollActive;
            foreach (var font in KeywordFonts)
            {
                hit.AddThemeFontOverride(font, label.GetThemeFont(font));
                hit.AddThemeFontSizeOverride(font + "_size", label.GetThemeFontSize(font + "_size"));
            }
            hit.Text = source.Replace("[url=", "[hint=", StringComparison.Ordinal)
                .Replace("[/url]", "[/hint]", StringComparison.Ordinal);
            _ = hit.GetContentHeight(); // 先排版再同步滚动条，避免首帧滚动量被钳成零。
        }

        hit.GetVScrollBar().Value = label.GetVScrollBar().Value;
        return hit.GetTooltip(position);
    }

    public void ShowTips(Control anchor, IReadOnlyList<KeywordTipRequest> tips, TipSide preferSide = TipSide.Right)
    {
        if (tips == null || tips.Count == 0)
        {
            HideTips();
            return;
        }

        var catalog = KeywordCatalog.Shared;
        var panels = new List<(string Title, string Desc)>(tips.Count);
        foreach (var request in tips)
        {
            if (!catalog.TryGet(request.KeywordId, out var entry) || entry == null)
            {
                AppLog.Warning($"KeywordTipService: 未知词条 id '{request.KeywordId}'，已跳过。", "Keyword");
                continue;
            }

            var title = Localization.Tr(entry.TitleKey);
            var desc = KeywordTextFormatter.ApplyParams(Localization.Tr(entry.DescKey), request.Parameters);
            panels.Add((title, desc));
        }

        ShowPanels(anchor, panels, preferSide);
    }

    /// <summary>
    /// 把文本里 <c>[url=kw:id]…[/url]</c> 引用的词条展开成效果块（标题 + 描述，按首次出现去重）。
    /// buff 预览等把它附加在当前内容下方，让玩家不用悬停也能看到关键词效果；词条描述保持原始 BBCode。
    /// </summary>
    public static List<(string Title, string Desc)> BuildKeywordEffectTips(
        string? text,
        KeywordCatalog catalog,
        Func<string, string> translate)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(translate);

        var tips = new List<(string Title, string Desc)>();
        foreach (var keywordId in KeywordTextFormatter.ExtractKeywordIds(text))
        {
            if (catalog.TryGet(keywordId, out var entry) && entry != null)
            {
                tips.Add((translate(entry.TitleKey), translate(entry.DescKey)));
            }
        }

        return tips;
    }

    public void ShowCustomTips(
        Control anchor,
        IReadOnlyList<(string Title, string Desc)> tips,
        TipSide preferSide = TipSide.Right)
    {
        if (tips == null || tips.Count == 0)
        {
            HideTips();
            return;
        }

        var panels = new List<(string Title, string Desc)>(tips.Count);
        foreach (var tip in tips)
        {
            if (string.IsNullOrWhiteSpace(tip.Title) && string.IsNullOrWhiteSpace(tip.Desc))
            {
                continue;
            }

            panels.Add((tip.Title ?? "", tip.Desc ?? ""));
        }

        ShowPanels(anchor, panels, preferSide);
    }

    private void ShowPanels(
        Control anchor,
        IReadOnlyList<(string Title, string Desc)> panels,
        TipSide preferSide)
    {
        if (anchor == null || !GodotObject.IsInstanceValid(anchor))
        {
            HideTips();
            return;
        }

        if (panels == null || panels.Count == 0)
        {
            HideTips();
            return;
        }

        if (_tipRoot == null || _tipStack == null)
        {
            AppLog.Warning("KeywordTipService: TipRoot/TipStack 未绑定，无法显示提示。", "Keyword");
            return;
        }

        EnsurePanelScene();
        if (_panelScene == null)
        {
            AppLog.Warning("KeywordTipService: 无法加载 KeywordTipPanel 场景。", "Keyword");
            return;
        }

        DetachAnchorWatcher();
        _currentAnchor = anchor;
        _anchorBinder.Bind(
            () => { if (GodotObject.IsInstanceValid(anchor)) anchor.TreeExited += OnAnchorTreeExited; },
            () => { if (GodotObject.IsInstanceValid(anchor)) anchor.TreeExited -= OnAnchorTreeExited; });

        _panelPool.Configure(_tipStack, _panelScene);
        _panelPool.Sync(panels, (panel, content, _) => panel.SetContent(content.Title, content.Desc));

        if (_panelPool.ActiveCount == 0)
        {
            HideTips();
            return;
        }

        // 先隐藏，等延迟布局完成后再定位并显示，避免首帧在旧坐标 / 旧尺寸上闪现。
        _tipRoot.Visible = false;
        _pendingPreferSide = preferSide;
        _pendingShow = true;
        CallDeferred(MethodName.DeferredPositionStack);
    }

    private void DeferredPositionStack()
    {
        if (!_pendingShow)
            return;

        _pendingShow = false;
        if (_tipRoot == null || !PositionStack(_pendingPreferSide))
            return;
        _tipRoot.Visible = true;
    }

    public void HideTips()
    {
        _pendingShow = false;
        DetachAnchorWatcher();
        ClearPanels();
        if (_tipRoot != null)
        {
            _tipRoot.Visible = false;
        }
    }

    public void HideTips(Control anchor)
    {
        if (_currentAnchor == null || anchor == null)
        {
            return;
        }

        if (_currentAnchor == anchor)
        {
            HideTips();
        }
    }

    #region 定位

    private bool PositionStack(TipSide preferSide)
    {
        if (_tipRoot == null || _tipStack == null || _currentAnchor == null
            || !GodotObject.IsInstanceValid(_currentAnchor))
        {
            return false;
        }

        _tipStack.ResetSize();
        var tipSize = _tipStack.GetCombinedMinimumSize();
        if (tipSize.X <= 0f || tipSize.Y <= 0f)
        {
            tipSize = _tipStack.Size;
        }

        var viewport = GetViewport()?.GetVisibleRect() ?? new Rect2(Vector2.Zero, _fallbackViewportSize);
        var anchorRect = _currentAnchor.GetGlobalRect();

        var side = preferSide;
        if (!FitsHorizontally(side, anchorRect, tipSize, viewport))
        {
            var flipped = side == TipSide.Right ? TipSide.Left : TipSide.Right;
            if (FitsHorizontally(flipped, anchorRect, tipSize, viewport))
            {
                side = flipped;
            }
        }

        var pos = ComputePosition(side, anchorRect, tipSize);
        var maxX = MathF.Max(viewport.Position.X, viewport.End.X - tipSize.X);
        var maxY = MathF.Max(viewport.Position.Y, viewport.End.Y - tipSize.Y);
        pos.X = Mathf.Clamp(pos.X, viewport.Position.X, maxX);
        pos.Y = Mathf.Clamp(pos.Y, viewport.Position.Y, maxY);

        _tipRoot.GlobalPosition = pos;
        _tipRoot.Size = tipSize;
        return true;
    }

    private bool FitsHorizontally(TipSide side, Rect2 anchorRect, Vector2 tipSize, Rect2 viewport)
    {
        var x = side == TipSide.Right
            ? anchorRect.End.X + _gap
            : anchorRect.Position.X - tipSize.X - _gap;
        return x >= viewport.Position.X && x + tipSize.X <= viewport.End.X;
    }

    private Vector2 ComputePosition(TipSide side, Rect2 anchorRect, Vector2 tipSize)
    {
        var x = side == TipSide.Right
            ? anchorRect.End.X + _gap
            : anchorRect.Position.X - tipSize.X - _gap;
        var y = anchorRect.Position.Y;
        return new Vector2(x, y);
    }

    #endregion

    #region 内部

    private void EnsurePanelScene()
    {
        if (_panelScene != null)
        {
            return;
        }

        if (ResourceLoader.Exists(PanelScenePath))
        {
            _panelScene = ResourceLoader.Load<PackedScene>(PanelScenePath);
        }
    }

    private void ClearPanels() => _panelPool.HideAll();

    private void DetachAnchorWatcher()
    {
        _pendingShow = false;
        _anchorBinder.UnbindAll();
        _currentAnchor = null;
    }

    private void OnAnchorTreeExited()
    {
        DetachAnchorWatcher();
        ClearPanels();
        if (_tipRoot != null)
        {
            _tipRoot.Visible = false;
        }
    }

    #endregion
}
