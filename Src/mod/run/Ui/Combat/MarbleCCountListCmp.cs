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
    private const float ItemWidth = 78f;
    private const float ItemHeight = 46f;
    private const float HeadSize = 36f;

    private readonly List<Item> _items = [];

    /// <summary>按给定顺序列出条目；<see cref="MarbleCCountEntry.CCount"/> ≤ 0 的条目直接跳过。</summary>
    public void SetEntries(IReadOnlyList<MarbleCCountEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var shown = 0;
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i].CCount <= 0)
                continue;

            var item = shown < _items.Count ? _items[shown] : CreateItem();
            item.Bind(entries[i]);
            item.Root.Visible = true;
            shown++;
        }

        for (var i = shown; i < _items.Count; i++)
            _items[i].Root.Visible = false;
    }

    private Item CreateItem()
    {
        var box = new StyleBoxFlat
        {
            BgColor = new Color(KemoPalette.SurfaceSunken, 0.92f),
            BorderColor = KemoPalette.PanelBorder,
            ContentMarginLeft = 5f,
            ContentMarginRight = 8f,
            ContentMarginTop = 4f,
            ContentMarginBottom = 4f,
        };
        box.SetBorderWidthAll(2);
        box.SetCornerRadiusAll(10);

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
        initial.AddThemeFontSizeOverride("font_size", 18);
        headFrame.AddChild(initial);

        var value = new Label
        {
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        value.AddThemeFontSizeOverride("font_size", 22);
        row.AddChild(value);

        var item = new Item(root, box, headBox, head, initial, value);
        _items.Add(item);
        return item;
    }

    private sealed class Item(
        PanelContainer root,
        StyleBoxFlat box,
        StyleBoxFlat headBox,
        TextureRect head,
        Label initial,
        Label value)
    {
        public PanelContainer Root { get; } = root;

        public void Bind(MarbleCCountEntry entry)
        {
            var accent = CardUiDefinitions.TryGetElementColor(entry.Element, out var elementColor)
                ? elementColor
                : KemoPalette.Accent;

            box.BorderColor = accent;
            headBox.BgColor = new Color(accent, 0.28f);
            value.Text = entry.CCount.ToString();
            value.AddThemeColorOverride("font_color", accent);

            var texture = entry.Definition is null ? null : CharacterHeadCrop.Resolve(entry.Definition);
            head.Texture = texture;
            head.Visible = texture is not null;
            initial.Visible = texture is null;
            initial.Text = texture is null ? InitialOf(entry) : "";
            initial.AddThemeColorOverride("font_color", accent);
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