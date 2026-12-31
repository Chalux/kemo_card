using Godot;
using KemoCard.Domain.Content.Definitions;

namespace KemoCard.Mod.Run.Ui.CombatUi.Presentation;

public enum CombatVfxTargetHint
{
    SingleEnemy,
    AllEnemies,
    Self,
}

public sealed record CharacterVfxRosterEntry(
    string CharacterId,
    string DisplayName,
    EElement Element,
    CombatVfxTargetHint ActiveTargetHint);

public sealed record CharacterVfxActionEntry(
    string Label,
    string? SkillId,
    bool IsActiveSkill,
    bool IsFollowUp,
    int TierIndex,
    int TierCount,
    CombatVfxTargetHint DefaultTarget);

/// <summary>
/// 战斗特效注册与三级解析表：
/// <c>AnimationId</c> → 角色专属普攻 / 主动技（含多档位递进）→ 元素默认兜底。
/// 纯 C#（仅依赖 <see cref="Color"/> 与枚举），可在无 Godot 运行时的单元测试中直接校验。
/// </summary>
public static class CombatVfxCatalog
{
    private static readonly SlashPalette Crimson = new(new("fff0f2"), new("ff4d6d"), new("9e1938"));
    private static readonly SlashPalette AbyssFrost = new(new("e8fbff"), new("469eff"), new("1e2c7a"));
    private static readonly SlashPalette PastelAzure = new(new("fffaf0"), new("74d4ff"), new("e878b5"));
    private static readonly SlashPalette SolarGold = new(new("fffbe6"), new("ffd147"), new("d96b1f"));

    public static IReadOnlyList<CharacterVfxRosterEntry> PreviewRoster { get; } =
    [
        new("chalux", "克鲁克斯 (chalux)", EElement.Blue, CombatVfxTargetHint.SingleEnemy),
        new("enigma", "恩尼格玛 (enigma)", EElement.Red, CombatVfxTargetHint.SingleEnemy),
        new("bach", "巴赫 (bach)", EElement.Green, CombatVfxTargetHint.AllEnemies),
        new("einstein", "爱因斯坦 (einstein)", EElement.Yellow, CombatVfxTargetHint.SingleEnemy),
        new("betelgeuse", "参宿四 (betelgeuse)", EElement.Red, CombatVfxTargetHint.Self),
        new("Kagi", "嘉极 (Kagi)", EElement.Red, CombatVfxTargetHint.SingleEnemy),
        new("anubis", "阿努比斯 (anubis)", EElement.Red, CombatVfxTargetHint.SingleEnemy),
        new("eta_carinae", "海山二 (eta_carinae)", EElement.Green, CombatVfxTargetHint.AllEnemies),
        new("xuanming", "玄冥 (xuanming)", EElement.Blue, CombatVfxTargetHint.SingleEnemy),
        new("fomalhaut", "北落师门 (fomalhaut)", EElement.Blue, CombatVfxTargetHint.Self),
        new("hualing", "花伶 (hualing)", EElement.Blue, CombatVfxTargetHint.AllEnemies),
        new("mother_machine", "母机 (mother_machine)", EElement.Yellow, CombatVfxTargetHint.Self),
        new("hydra", "海德拉 (hydra)", EElement.Green, CombatVfxTargetHint.Self),
        new("paganini", "帕格尼尼 (paganini)", EElement.Blue, CombatVfxTargetHint.Self),
        new("von_neumann", "冯·诺依曼 (von_neumann)", EElement.Red, CombatVfxTargetHint.Self),
        new("carter", "卡特 (carter)", EElement.Red, CombatVfxTargetHint.Self),
        new("crocell", "克罗塞尔 (crocell)", EElement.Blue, CombatVfxTargetHint.Self),
        new("morpheus", "墨菲斯 (morpheus)", EElement.Blue, CombatVfxTargetHint.Self),
        new("alpha_centauri", "南门二 (alpha_centauri)", EElement.Yellow, CombatVfxTargetHint.Self),
        new("cupid", "丘比特 (cupid)", EElement.Blue, CombatVfxTargetHint.Self),
        new("dracula", "德古拉 (dracula)", EElement.Red, CombatVfxTargetHint.Self),
        new("arion", "阿里翁 (arion)", EElement.Blue, CombatVfxTargetHint.Self),
    ];

    public static IReadOnlyList<CharacterVfxActionEntry> ListActions(string characterId)
    {
        var entry = PreviewRoster.FirstOrDefault(r => string.Equals(r.CharacterId, characterId, StringComparison.OrdinalIgnoreCase));
        var activeTarget = entry?.ActiveTargetHint ?? CombatVfxTargetHint.SingleEnemy;

        return
        [
            new("普攻", null, IsActiveSkill: false, IsFollowUp: false, TierIndex: 0, TierCount: 1, CombatVfxTargetHint.SingleEnemy),
            new("主动技", $"{characterId}_active", IsActiveSkill: true, IsFollowUp: false, TierIndex: 0, TierCount: 1, activeTarget),
        ];
    }

    private static readonly Dictionary<string, CombatVfxSpec> NamedSpecs = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, CombatVfxSpec> NormalByCharacter = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Kagi"] = Projectile("kagi.normal", Crimson, 0.16f, 0.30f),
        ["alpha_centauri"] = Projectile("alpha_centauri.normal", SolarGold, 0.18f, 0.32f),
        ["anubis"] = Slash("anubis.normal", SlashPalette.Amber, 0.14f, 0.28f),
        ["bach"] = Projectile("bach.normal", SlashPalette.Jade, 0.17f, 0.32f),
        ["betelgeuse"] = Projectile("betelgeuse.normal", Crimson, 0.18f, 0.34f),
        ["carter"] = Slash("carter.normal", Crimson, 0.14f, 0.28f),
        ["chalux"] = Slash("chalux.normal", SlashPalette.Frost, 0.14f, 0.28f),
        ["cupid"] = Projectile("cupid.normal", PastelAzure, 0.18f, 0.32f),
        ["einstein"] = Projectile("einstein.normal", SolarGold, 0.16f, 0.30f),
        ["eta_carinae"] = Projectile("eta_carinae.normal", SlashPalette.Jade, 0.17f, 0.32f),
        ["enigma"] = Slash("enigma.normal", Crimson, 0.14f, 0.28f),
        ["dracula"] = Projectile("dracula.normal", Crimson, 0.17f, 0.32f),
        ["crocell"] = Projectile("crocell.normal", SlashPalette.Frost, 0.17f, 0.32f),
        ["arion"] = Projectile("arion.normal", SlashPalette.Frost, 0.18f, 0.32f),
        ["morpheus"] = Projectile("morpheus.normal", SlashPalette.Orchid, 0.18f, 0.34f),
        ["paganini"] = Projectile("paganini.normal", SlashPalette.Frost, 0.17f, 0.32f),
        ["von_neumann"] = Projectile("von_neumann.normal", Crimson, 0.17f, 0.32f),
        ["xuanming"] = Slash("xuanming.normal", AbyssFrost, 0.15f, 0.30f),
    };

    private static readonly Dictionary<string, CombatVfxSpec> ActiveByCharacter = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Kagi"] = Screen("kagi.active", AttackVfx.DimensionSlash, Crimson, 1.35f, 1.0f, true),
        ["alpha_centauri"] = Aura("alpha_centauri.active", SolarGold, 0.26f, 0.56f, 1.15f),
        ["anubis"] = Screen("anubis.active", AttackVfx.PhantomFang, Crimson, 1.3f, 1.0f, true),
        ["bach"] = Screen("bach.active", AttackVfx.ChainRupture, SlashPalette.Jade, 1.25f, 1.0f, true),
        ["betelgeuse"] = Aura("betelgeuse.active", SolarGold, 0.26f, 0.58f, 1.20f),
        ["carter"] = Aura("carter.active", Crimson, 0.26f, 0.56f, 1.18f),
        ["chalux"] = Screen("chalux.active", AttackVfx.IceTornado, SlashPalette.Frost, 1.35f, 1.0f, true),
        ["cupid"] = Aura("cupid.active", PastelAzure, 0.24f, 0.54f, 1.12f),
        ["einstein"] = Screen("einstein.active", AttackVfx.ThunderSeal, SolarGold, 1.3f, 1.0f, true),
        ["eta_carinae"] = Screen("eta_carinae.active", AttackVfx.Meteor, SlashPalette.Jade, 1.3f, 1.0f, true),
        ["enigma"] = Screen("enigma.active", AttackVfx.DimensionSlash, SlashPalette.VoidNeon, 1.55f, 0.95f, true),
        ["dracula"] = Aura("dracula.active", Crimson, 0.26f, 0.56f, 1.15f),
        ["crocell"] = Aura("crocell.active", SlashPalette.Frost, 0.24f, 0.54f, 1.12f),
        ["arion"] = Aura("arion.active", SlashPalette.Frost, 0.24f, 0.54f, 1.12f),
        ["morpheus"] = Aura("morpheus.active", SlashPalette.Orchid, 0.26f, 0.56f, 1.14f),
        ["paganini"] = Aura("paganini.active", SlashPalette.Frost, 0.24f, 0.54f, 1.14f),
        ["von_neumann"] = Aura("von_neumann.active", Crimson, 0.26f, 0.56f, 1.16f),
        ["xuanming"] = Screen("xuanming.active", AttackVfx.Eclipse, AbyssFrost, 1.35f, 1.0f, true),
    };

    public static void Register(CombatVfxSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        NamedSpecs[spec.Id] = spec;
    }

    public static CombatVfxSpec Resolve(CombatVfxRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        CombatVfxSpec? resolved = null;
        if (!string.IsNullOrWhiteSpace(request.AnimationId))
        {
            var animId = request.AnimationId.Trim();
            if (animId.StartsWith("res://", StringComparison.OrdinalIgnoreCase) &&
                animId.EndsWith(".tres", StringComparison.OrdinalIgnoreCase))
            {
                resolved = new CombatVfxSpec(
                    animId,
                    request.IsActiveSkill ? CombatVfxLayer.Back : CombatVfxLayer.Front,
                    CombatVfxStyle.SpriteClip,
                    ElementPalette(request.Element),
                    SpriteFramesPath: animId,
                    ContactSeconds: request.IsActiveSkill ? 0.24f : 0.14f,
                    DurationSeconds: request.IsActiveSkill ? 0.52f : 0.30f,
                    PerTarget: !request.IsActiveSkill);
            }
            else if (NamedSpecs.TryGetValue(animId, out var named))
            {
                resolved = named;
            }
        }

        if (resolved is null && !string.IsNullOrWhiteSpace(request.CharacterId))
        {
            var table = request.IsActiveSkill ? ActiveByCharacter : NormalByCharacter;
            table.TryGetValue(request.CharacterId, out resolved);
        }

        resolved ??= request.IsActiveSkill
            ? Burst($"element.active.{request.Element}", ElementPalette(request.Element), 0.24f, 0.52f, 1.2f)
            : Slash($"element.normal.{request.Element}", ElementPalette(request.Element), 0.14f, 0.28f);

        return resolved;
    }

    public static SlashPalette ElementPalette(EElement element) => element switch
    {
        EElement.Red => Crimson,
        EElement.Blue => SlashPalette.Frost,
        EElement.Green => SlashPalette.Jade,
        EElement.Yellow => SolarGold,
        _ => SlashPalette.Orchid,
    };

    private static CombatVfxSpec Slash(string id, SlashPalette palette, float contact, float duration) =>
        new(id, CombatVfxLayer.Front, CombatVfxStyle.Slash, palette, ContactSeconds: contact, DurationSeconds: duration);

    private static CombatVfxSpec Projectile(string id, SlashPalette palette, float contact, float duration) =>
        new(id, CombatVfxLayer.Front, CombatVfxStyle.Projectile, palette, ContactSeconds: contact, DurationSeconds: duration);

    private static CombatVfxSpec Burst(string id, SlashPalette palette, float contact, float duration, float scale) =>
        new(id, CombatVfxLayer.Front, CombatVfxStyle.ImpactBurst, palette, ContactSeconds: contact, DurationSeconds: duration, Scale: scale);

    private static CombatVfxSpec Aura(string id, SlashPalette palette, float contact, float duration, float scale) =>
        new(id, CombatVfxLayer.Back, CombatVfxStyle.BuffAura, palette, ContactSeconds: contact, DurationSeconds: duration, PerTarget: false, Scale: scale);

    private static CombatVfxSpec Screen(string id, AttackVfx effect, SlashPalette palette, float strength, float speed, bool flash) =>
        new(id, CombatVfxLayer.Screen, CombatVfxStyle.ScreenImpact, palette, ScreenEffect: effect, Strength: strength, Speed: speed, Flash: flash, PerTarget: false);
}