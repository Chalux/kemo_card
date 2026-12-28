using Godot;
using KemoCard.Domain.Gas;
using KemoCard.Fixed.Godot;
using KemoCard.Mod.Global.Ui.Themes;

namespace KemoCard.Mod.Global.Ui;

/// <summary>卡面与详情共用的属性图例。只映射面板属性，不把倍率或临时属性当作基础加成。</summary>
public static class AttributeIcons
{
    private const string Root = "res://Resource/Asset/Icon/";

    public sealed class Icon(string path, Color tint, bool separateSign = false)
    {
        public string Path { get; } = path;
        public Color Tint { get; } = tint;
        internal bool SeparateSign { get; } = separateSign;

        // 图鉴和手牌会反复绑定同一组图标，首次使用才加载纹理。
        private readonly Lazy<Texture2D?> _texture = new(() =>
            ResourceLoader.Exists(path) ? ResourceLoader.Load<Texture2D>(path) : null);
        public Texture2D? Texture => _texture.Value;
    }

    private static readonly Dictionary<string, Icon> Icons = new(StringComparer.Ordinal)
    {
        [AttributeIds.MaxHealth] = new(Root + "Hud/hud_heart.svg", KemoPalette.Danger),
        [AttributeIds.Attack] = new(Root + "Intent/intent_attack.svg", KemoPalette.Accent),
        [AttributeIds.Defense] = new(Root + "Intent/intent_defend.svg", new Color("6ec6ff")),
        [AttributeIds.HealPower] = new(Root + "Intent/intent_heal.svg", KemoPalette.Heal, separateSign: true),
    };

    public static Icon? Resolve(string attributeId) => Icons.GetValueOrDefault(attributeId);

    /// <summary>卡底仅显示图标和数值，详情保留全名作图例。缺图时退回本地化名称。</summary>
    public static void BindContributions(RichTextLabel label, IReadOnlyDictionary<string, float>? values, bool compact)
    {
        label.Clear();
        label.Visible = values is { Count: > 0 };
        if (values is not { Count: > 0 })
            return;

        var size = compact ? 13f : 17f;
        var entries = AttributeLabels.Order(values);
        for (var i = 0; i < entries.Count; i++)
        {
            if (i > 0)
                label.AddText(compact ? "  " : AttributeLabels.Separator);

            var (id, value) = entries[i];
            var name = AttributeLabels.Name(id, Localization.Tr);
            if (Resolve(id) is { Texture: { } texture } icon)
            {
                label.AddImage(texture, size, size, icon.Tint, InlineAlignment.Center, altText: compact ? name : "");
                if (!compact)
                    label.AddText(" " + name + " ");
                else if (icon.SeparateSign)
                    label.AddText(" ");
            }
            else
            {
                label.AddText(compact ? AttributeLabels.CardStatName(id, Localization.Tr) : name + " ");
            }
            label.AddText(AttributeLabels.SignedValue(value));
        }
    }
}
