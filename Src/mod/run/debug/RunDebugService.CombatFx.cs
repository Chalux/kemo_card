using KemoCard.Mod.Combat.Marble;
using KemoCard.Mod.Combat.Runtime;

namespace KemoCard.Mod.Run.Debug;

public sealed partial class RunDebugService
{
    #region 战斗视觉调试

    /// <summary>
    /// 为下一颗待发弹珠附加一次性附魔：首次物理撞钉时在碰撞点生成 <paramref name="count"/> 个玉米粒。
    /// 队列为空时失败。
    /// </summary>
    public RunDebugResult AddCornOnNextBallFirstHit(int count)
    {
        var simulation = Simulation;
        if (simulation is null)
            return RunDebugResult.Failure("当前不在战斗中。");
        if (count <= 0)
            return RunDebugResult.Failure("玉米粒数量必须为正数。");

        count = Math.Clamp(count, 1, MarblePegSpawnSpec.MaxCount);
        var spawn = MarblePegSpawnSpec.Corn(count);
        if (!simulation.Marble.SetNextBallFirstHitSpawn(spawn))
            return RunDebugResult.Failure("当前没有下一颗待发弹珠。");

        return RunDebugResult.Success($"已为下一颗弹珠附加：第一次碰撞时生成 {count} 个玉米粒。");
    }

    /// <summary>在盘面随机撞钉处触发一颗指定档位的爆弹，并走表现事件。</summary>
    public RunDebugResult TriggerBomb(EMarbleBombSize size)
    {
        var simulation = Simulation;
        if (simulation is null)
            return RunDebugResult.Failure("当前不在战斗中。");

        var pegs = simulation.Marble.Pegs;
        if (pegs.Count == 0)
            return RunDebugResult.Failure("盘面上没有撞钉。");

        var center = pegs[simulation.Marble.NextRandomInt(0, pegs.Count)].Position;
        var events = new List<MarbleEvent>();
        simulation.Marble.TriggerBomb(center, size, events: events);
        EmitMarbleFx(simulation, events);
        return RunDebugResult.Success($"已触发爆弹：{size}（命中 {events.OfType<MarbleBombExplodedEvent>().FirstOrDefault()?.HitPegIds.Count ?? 0} 枚撞钉）。");
    }

    /// <summary>发射一道指定方位 / 粗细 / 颜色的镭射，并走表现事件。</summary>
    public RunDebugResult FireLaser(EMarbleLaserDirection direction, EMarbleLaserWidth width, MarbleColor color)
    {
        var simulation = Simulation;
        if (simulation is null)
            return RunDebugResult.Failure("当前不在战斗中。");

        var events = new List<MarbleEvent>();
        simulation.Marble.FireLaser(direction, width, color, events: events);
        EmitMarbleFx(simulation, events);
        return RunDebugResult.Success($"已发射镭射：方位 {(int)direction} / {width} / {color}。");
    }

    /// <summary>从盘面首枚撞钉触发一次随机连锁，并走表现事件。</summary>
    public RunDebugResult TriggerChain()
    {
        var simulation = Simulation;
        if (simulation is null)
            return RunDebugResult.Failure("当前不在战斗中。");

        var events = new List<MarbleEvent>();
        if (!simulation.Marble.TryTriggerChain(
                new MarbleChainSpec(3, 3, EMarbleChainTargetFilter.Random, MarbleColor.Blue),
                events: events))
        {
            return RunDebugResult.Failure("盘面上没有撞钉。");
        }

        EmitMarbleFx(simulation, events);
        return RunDebugResult.Success("已触发连锁表现（3 次 / 3 目标）。");
    }

    /// <summary>把盘面随机 2 枚撞钉转化为调试充能钉（3 回合，每回合最多 2 次）。</summary>
    public RunDebugResult SpawnChargePegs()
    {
        var simulation = Simulation;
        if (simulation is null)
            return RunDebugResult.Failure("当前不在战斗中。");

        var effect = new MarblePegEffect(
            "debug.charge",
            RemainingTurns: 3,
            Kind: EMarblePegEffectKind.Charge,
            MaxTriggersPerTurn: 2);
        var count = simulation.Marble.ConvertRandomPegsToEffect(2, effect);
        return count > 0
            ? RunDebugResult.Success($"已转化 {count} 枚充能撞钉。")
            : RunDebugResult.Failure("盘面上没有可转化的撞钉。");
    }

    /// <summary>直接触发盘面首枚充能撞钉的视觉表现与钩子。</summary>
    public RunDebugResult TriggerChargePeg()
    {
        var simulation = Simulation;
        if (simulation is null)
            return RunDebugResult.Failure("当前不在战斗中。");

        var peg = simulation.Marble.Pegs.FirstOrDefault(candidate =>
            candidate.AttachedEffect?.Kind == EMarblePegEffectKind.Charge);
        if (peg is null)
            return RunDebugResult.Failure("盘面上没有充能撞钉，请先生成。");

        var events = new List<MarbleEvent>();
        if (!simulation.Marble.TryTriggerChargePeg(peg.Id, events))
            return RunDebugResult.Failure("充能撞钉触发失败。");

        EmitMarbleFx(simulation, events);
        return RunDebugResult.Success($"已触发充能撞钉：{peg.Id}。");
    }

    /// <summary>给指定角色增加 C-Count（调试用）。</summary>
    public RunDebugResult AddCCount(int slotIndex, int amount)
    {
        var simulation = Simulation;
        if (simulation is null)
            return RunDebugResult.Failure("当前不在战斗中。");
        if (slotIndex < 0 || slotIndex >= simulation.PlayerTeam.Characters.Count)
            return RunDebugResult.Failure($"角色槽位 {slotIndex} 越界。");
        if (amount <= 0)
            return RunDebugResult.Failure("C-Count 增量必须为正数。");

        simulation.Marble.AddCCount(slotIndex, amount);
        return RunDebugResult.Success($"角色 {slotIndex + 1} 的 C-Count = {simulation.Marble.GetCCount(slotIndex)}。");
    }

    /// <summary>给指定角色增加技能进度（S，调试用；不超过角色上限）。</summary>
    public RunDebugResult AddSkillProgress(int slotIndex, int amount)
    {
        var simulation = Simulation;
        if (simulation is null)
            return RunDebugResult.Failure("当前不在战斗中。");
        if (slotIndex < 0 || slotIndex >= simulation.PlayerTeam.Characters.Count)
            return RunDebugResult.Failure($"角色槽位 {slotIndex} 越界。");
        if (amount <= 0)
            return RunDebugResult.Failure("技能进度增量必须为正数。");

        var character = simulation.PlayerTeam.Characters[slotIndex];
        character.GainSkillCounter(amount);
        return RunDebugResult.Success(
            $"角色 {slotIndex + 1} 的技能进度 = {character.SkillCounter}/{character.SkillCounterCap}。");
    }

    /// <summary>立即结算所有角色的 C 技（会清空各自 C-Count）。</summary>
    public RunDebugResult SettleCSkills()
    {
        var simulation = Simulation;
        if (simulation is null)
            return RunDebugResult.Failure("当前不在战斗中。");

        simulation.NormalAttacks.SettleCSkill(simulation);
        return RunDebugResult.Success("已结算当前所有角色的 C 技。");
    }

    /// <summary>直接设置队伍渐强等级（调试用，范围为 0..99）。</summary>
    public RunDebugResult SetCrescendo(int level)
    {
        var simulation = Simulation;
        if (simulation is null)
            return RunDebugResult.Failure("当前不在战斗中。");
        if (level < 0 || level > 99)
            return RunDebugResult.Failure("渐强等级必须在 0..99。");

        simulation.AdvanceCrescendo(level - simulation.CrescendoLevel);
        return RunDebugResult.Success($"渐强等级 = {simulation.CrescendoLevel}。");
    }

    private static void EmitMarbleFx(CombatSimulation simulation, IReadOnlyList<MarbleEvent> events) =>
        simulation.Presentation.EmitMarbleFx(events);

    #endregion
}