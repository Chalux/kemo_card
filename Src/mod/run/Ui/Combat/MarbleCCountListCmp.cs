using System;
using System.Collections.Generic;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.Content.Definitions;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Global.Def;
using KemoCard.Mod.Global.Ui;
using KemoCard.Mod.Global.Ui.Themes;

namespace KemoCard.Mod.Run.Ui.CombatUi;

/// <summary>C-Count 列表的一项：角色定义（缺立绘时为 null）与本回合累计的 C-Count。</summary>
public readonly record struct MarbleCCountEntry(
    CharacterDto? Definition,
    string DefinitionId,
    EElement Element,
    int CCount);

/// <summary>
/// 弹珠盘面右上角外侧的 C-Count 列表：每项是一个圆角矩形，左边是角色头部裁剪，右边是本回合 C-Count。
/// 只列出 C-Count &gt; 0 的角色——为 0 或没有数据的槽位不占位。
/// </summary>
public partial class MarbleCCountListCmp : BaseCmp
{
    private const float ItemWidth = 142f;
    private const float ItemHeight = 80f;
    private const float HeadSize = 64f;
    private const float SweepDuration = 0.52f;
    private static readonly Color RestBackground = new(KemoPalette.SurfaceSunken, 0.92f);

    private readonly List<Item> _items = [];

    protected override void OnExitTree()
    {
        foreach (var item in _items)
            item.StopGlint();
        base.OnExitTree();
    }

    /// <summary>每个队伍槽位复用自己的节点。隐藏行不占 VBox 空间，也不丢失其他行的动画。</summary>
    public void SetEntries(IReadOnlyList<MarbleCCountEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        for (var i = 0; i < entries.Count; i++)
        {
            var item = i < _items.Count ? _items[i] : CreateItem();
            if (entries[i].CCount > 0)
                item.Bind(entries[i]);
            else
                item.Hide();
        }

        for (var i = entries.Count; i < _items.Count; i++)
            _items[i].Hide();
    }

    private Item CreateItem()
    {
        var box = new StyleBoxFlat
        {
            BgColor = RestBackground,
            BorderColor = KemoPalette.PanelBorder,
            ContentMarginLeft = 8f,
            ContentMarginRight = 8f,
            ContentMarginTop = 4f,
            ContentMarginBottom = 4f,
        };
        box.SetBorderWidthAll(3);
        box.SetCornerRadiusAll(13);

        var root = new PanelContainer
        {
            CustomMinimumSize = new Vector2(ItemWidth, ItemHeight),
            MouseFilter = MouseFilterEnum.Ignore,
        };
        root.AddThemeStyleboxOverride("panel", box);
        AddChild(root);

        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 6);
        root.AddChild(row);

        var headBox = new StyleBoxFlat { BgColor = new Color(KemoPalette.SurfaceSunken, 1f) };
        headBox.SetCornerRadiusAll(8);
        var headFrame = new Panel
        {
            CustomMinimumSize = new Vector2(HeadSize, HeadSize),
            MouseFilter = MouseFilterEnum.Ignore,
            // 圆角由外框形状裁出来：立绘头部裁剪本身是方的，直接贴会破坏圆角矩形的轮廓。
            ClipChildren = CanvasItem.ClipChildrenMode.AndDraw,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        headFrame.AddThemeStyleboxOverride("panel", headBox);
        row.AddChild(headFrame);

        var head = new TextureRect
        {
            MouseFilter = MouseFilterEnum.Ignore,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        };
        head.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        headFrame.AddChild(head);

        // 立绘缺失时用名字首字占位，避免列表项塌成一块纯色。
        var initial = new Label
        {
            MouseFilter = MouseFilterEnum.Ignore,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        initial.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        initial.AddThemeFontSizeOverride("font_size", 30);
        headFrame.AddChild(initial);

        var value = new Label
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        value.AddThemeFontSizeOverride("font_size", 40);
        value.AddThemeColorOverride("font_outline_color", KemoPalette.SurfaceSunken);
        value.AddThemeConstantOverride("outline_size", 3);
        row.AddChild(value);

        var glint = new Control
        {
            Name = "CountGlint",
            MouseFilter = MouseFilterEnum.Ignore,
            ClipContents = true,
            Visible = false,
        };
        root.AddChild(glint);
        var item = new Item(root, box, headBox, head, initial, value, glint);
        glint.Draw += item.DrawGlint;
        _items.Add(item);
        return item;
    }

    private sealed class Item(
        PanelContainer root,
        StyleBoxFlat box,
        StyleBoxFlat headBox,
        TextureRect head,
        Label initial,
        Label value,
        Control glint)
    {
        private string? _characterId;
        private int _count;
        private float _progress;
        private Tween? _sweep;
        private Color _accent;

        public void Hide()
        {
            root.Visible = false;
            _count = 0;
            StopGlint();
        }

        public void StopGlint()
        {
            if (_sweep is null)
                return;
            _sweep.Kill();
            ResetGlint();
        }

        private void ResetGlint()
        {
            _sweep = null;
            glint.Visible = false;
            box.BgColor = RestBackground;
            box.BorderColor = _accent;
            box.ShadowSize = 0;
            value.Scale = Vector2.One;
            value.AddThemeColorOverride("font_color", _accent);
        }

        private void PlayGlint()
        {
            StopGlint();
            glint.Visible = true;
            box.ShadowSize = 8;
            UpdateGlint(0f);
            _sweep = root.CreateTween();
            _sweep.TweenMethod(Callable.From<float>(UpdateGlint), 0f, 1f, SweepDuration);
            _sweep.TweenCallback(Callable.From(ResetGlint));
        }

        private void UpdateGlint(float progress)
        {
            _progress = progress;
            // 起手整行提亮，随后让数字在光带经过前弹起，末尾恢复元素色。
            var fade = 1f - progress;
            box.BgColor = RestBackground.Lerp(_accent, 0.58f * fade * fade);
            box.BorderColor = _accent.Lerp(Colors.White, fade);
            box.ShadowColor = new Color(_accent, 0.78f * fade);
            value.PivotOffset = value.Size * 0.5f;
            var pop = MathF.Sin(MathF.Min(progress * 1.8f, 1f) * Mathf.Pi);
            value.Scale = Vector2.One * (1f + 0.23f * pop);
            value.AddThemeColorOverride("font_color", _accent.Lerp(Colors.White, MathF.Min(1f, fade * 2f)));
            glint.QueueRedraw();
        }

        public void DrawGlint()
        {
            var size = glint.Size;
            if (size.X < 1f || size.Y < 1f)
                return;

            var width = size.X * 0.36f;
            var slant = size.Y * 0.34f;
            var x = Mathf.Lerp(-width - slant, size.X + width, _progress);
            var top = new Vector2(x + slant, 0f);
            var bottom = new Vector2(x, size.Y);
            var band = Vector2.Right * width;
            var light = new Color(Colors.White, 0.94f);
            var edge = new Color(_accent, 0f);
            var core = band * 0.1f;
            glint.DrawPolygon([top - band, top - core, bottom - core, bottom - band], [edge, light, light, edge]);
            glint.DrawColoredPolygon([top - core, top + core, bottom + core, bottom - core], light);
            glint.DrawPolygon([top + core, top + band, bottom + band, bottom + core], [light, edge, edge, light]);
        }

        public void Bind(MarbleCCountEntry entry)
        {
            if (_characterId != entry.DefinitionId || entry.CCount < _count)
                StopGlint();
            var increased = entry.CCount > (_characterId == entry.DefinitionId ? _count : 0);
            _characterId = entry.DefinitionId;
            _count = entry.CCount;
            root.Visible = true;
            _accent = CardUiDefinitions.TryGetElementColor(entry.Element, out var elementColor)
                ? elementColor
                : KemoPalette.Accent;

            headBox.BgColor = new Color(_accent, 0.28f);
            value.Text = Localization.FormatNumber(entry.CCount);
            if (increased && root.IsVisibleInTree())
                PlayGlint();
            else if (_sweep is null)
                ResetGlint();

            var texture = entry.Definition is null ? null : CharacterHeadCrop.Resolve(entry.Definition);
            head.Texture = texture;
            head.Visible = texture is not null;
            initial.Visible = texture is null;
            initial.Text = texture is null ? InitialOf(entry) : "";
            initial.AddThemeColorOverride("font_color", _accent);
        }

        private static string InitialOf(MarbleCCountEntry entry)
        {
            var name = entry.Definition?.DisplayNameId is { Length: > 0 } nameId
                ? Localization.Tr(nameId)
                : entry.DefinitionId;
            return name.Length > 0 ? name[..1] : "?";
        }
    }
}
