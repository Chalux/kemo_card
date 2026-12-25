using KemoCard.Fixed.Godot;
using KemoCard.Mod.Global.Ui;
using KemoCard.Mod.Run.Adventure;

namespace KemoCard.Mod.Run.Ui;

/// <summary>地图节点 / 弹窗共用的节点名称文案（按节点类型与明文奖励形式展开）。</summary>
internal static class RunMapNodeText
{
    public static string Name(RunMapNode node, int rolePackSize, int allRolesPackSize) =>
        node.Kind == ERunNodeKind.Shop ? Localization.Tr("UI_MAP_SHOP") :
        node.VisibleReward is { } reward ? reward.Kind switch
        {
            EVisibleEventKind.Gold => Localization.Tr("UI_VISIBLE_GOLD"),
            EVisibleEventKind.RolePack => string.Format(Localization.Tr("UI_VISIBLE_ROLE_PACK"),
                CharacterIdentityLabels.Role(reward.Role, Localization.Tr),
                reward.Prepared ? reward.CardIds.Count : rolePackSize),
            EVisibleEventKind.AllRolesPack => string.Format(Localization.Tr("UI_VISIBLE_ALL_PACK"),
                reward.Prepared ? reward.CardIds.Count : allRolesPackSize),
            _ => Localization.Tr("UI_MAP_VISIBLE_EVENT"),
        } : Localization.Tr("UI_MAP_EVENT");
}
