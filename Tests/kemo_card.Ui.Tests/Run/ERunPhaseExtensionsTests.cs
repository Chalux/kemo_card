using KemoCard.Mod.Run;
using NUnit.Framework;

namespace KemoCard.Ui.Tests.Run;

/// <summary>
/// 战斗阶段判定：它同时是 RunMain 的保存按钮与 ESC 系统菜单「保存并退出」的禁用依据——
/// 战斗态不在 Run 存档模型里，中途落盘会得到读不回来的档，因此这条规则必须只有一处定义。
/// </summary>
[TestFixture]
public sealed class ERunPhaseExtensionsTests
{
    [Test]
    public void Only_battle_phases_count_as_combat()
    {
        foreach (var phase in Enum.GetValues<ERunPhase>())
        {
            var expected = phase is ERunPhase.Battle or ERunPhase.BattleEnd;
            Assert.That(phase.IsCombatPhase(), Is.EqualTo(expected),
                $"{phase} 的战斗阶段判定与预期不一致（非战斗阶段保存入口应保持可用）");
        }
    }
}
