namespace KemoCard.Mod.Combat.Marble;

/// <summary>
/// 弹珠盘面撞钉预设点位池与开战随机抽样（参考《超级卷心菜轰炸》）：
/// 在靠近盘底的区域（距底部出口留出适当缓冲）预设 7 列 × 5 行共 35 个撞钉点位，
/// 每场战斗开始时按确定性种子从中无放回随机抽取固定 18 枚生成撞钉。
/// 坐标按盘面宽高比例给出，换分辨率不影响逻辑。
/// </summary>
public static class MarbleBoardLayout
{
    /// <summary>预设撞钉阵列的列数。</summary>
    public const int PresetColumns = 7;

    /// <summary>预设撞钉阵列的行数。</summary>
    public const int PresetRows = 5;

    /// <summary>每场战斗开局默认从预设点位池抽取的撞钉数量。</summary>
    public const int DefaultPegCount = 18;

    /// <summary>兼容旧名称，指向默认初始撞钉数量。</summary>
    public const int FixedPegCount = DefaultPegCount;

    /// <summary>预设撞钉的默认初始点数。</summary>
    public const int DefaultPegPoints = 1;

    /// <summary>预设撞钉点位池总数（7 × 5 = 35）。</summary>
    public static int PresetSlotCount => PresetSlots.Length;

    private readonly record struct PresetPegSlot(string SlotId, float XRatio, float YRatio, int Points);

    private static readonly PresetPegSlot[] PresetSlots = BuildPresetGrid();

    /// <summary>
    /// 构造 7 × 5 预设点位矩阵：横向 7 列按奇偶行做 ±1.5% 镜像微错位（避免正中 X=50% 垂直死循环弹跳），
    /// 纵向 46%–84% 排布 5 行，整体靠近盘底同时与底口保持约 16% 缓冲，上方留出充足的瞄准与折返空间。
    /// </summary>
    private static PresetPegSlot[] BuildPresetGrid()
    {
        ReadOnlySpan<float> baseXRatios = [0.11f, 0.24f, 0.37f, 0.50f, 0.63f, 0.76f, 0.89f];
        ReadOnlySpan<float> yRatios = [0.46f, 0.555f, 0.65f, 0.745f, 0.84f];
        const float rowStagger = 0.015f;

        var slots = new PresetPegSlot[PresetColumns * PresetRows];
        var index = 0;
        for (var row = 0; row < PresetRows; row++)
        {
            var xOffset = (row % 2 == 0) ? -rowStagger : rowStagger;
            for (var col = 0; col < PresetColumns; col++)
            {
                var points = ResolvePresetPoints(row, col);
                slots[index++] = new PresetPegSlot(
                    $"slot-r{row}-c{col}",
                    baseXRatios[col] + xOffset,
                    yRatios[row],
                    points);
            }
        }

        return slots;
    }

    private static int ResolvePresetPoints(int row, int col)
    {
        _ = row;
        _ = col;
        return DefaultPegPoints;
    }

    /// <summary>返回完整预设撞钉点位池（按当前盘面配置换算为逻辑坐标）。</summary>
    public static IReadOnlyList<MarblePegDefinition> CreatePresetSlots(MarblePhysicsConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var radius = config.PegRadius;
        var width = config.Width;
        var height = config.Height;
        var result = new MarblePegDefinition[PresetSlots.Length];
        for (var i = 0; i < PresetSlots.Length; i++)
        {
            var slot = PresetSlots[i];
            result[i] = new MarblePegDefinition(
                slot.SlotId,
                new MarbleVec(width * slot.XRatio, height * slot.YRatio),
                radius,
                slot.Points);
        }

        return result;
    }

    /// <summary>
    /// 从预设点位池中无放回随机抽取 <paramref name="count"/> 处生成撞钉（Fisher-Yates 部分洗牌）。
    /// 抽取结果按原始点位序号排序，保证同集合撞钉在物理推进中顺序稳定。
    /// </summary>
    public static IReadOnlyList<MarblePegDefinition> CreateRandomPegs(
        MarblePhysicsConfig config,
        int count,
        Func<int, int, int> nextInt)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(nextInt);

        var clamped = Math.Clamp(count, 0, PresetSlots.Length);
        if (clamped == 0)
            return [];

        var indices = new int[PresetSlots.Length];
        for (var i = 0; i < indices.Length; i++)
            indices[i] = i;

        for (var i = 0; i < clamped; i++)
        {
            var swap = nextInt(i, indices.Length);
            if (swap < i || swap >= indices.Length)
                throw new ArgumentOutOfRangeException(nameof(nextInt), $"随机索引 {swap} 越出 [{i}, {indices.Length})。");
            (indices[i], indices[swap]) = (indices[swap], indices[i]);
        }

        Array.Sort(indices, 0, clamped);

        var radius = config.PegRadius;
        var width = config.Width;
        var height = config.Height;
        var result = new MarblePegDefinition[clamped];
        for (var i = 0; i < clamped; i++)
        {
            var slot = PresetSlots[indices[i]];
            var color = MarbleColorRules.PickRandomPegColor(nextInt);
            result[i] = new MarblePegDefinition(
                $"peg-{i}",
                new MarbleVec(width * slot.XRatio, height * slot.YRatio),
                radius,
                slot.Points,
                color: color);
        }

        return result;
    }

    /// <summary>
    /// 使用确定性默认种子从预设点位池随机抽取 <see cref="MarblePhysicsConfig.InitialPegCount"/> 枚撞钉
    /// （供未显式传入随机流的独立盘面构造使用）。
    /// </summary>
    public static IReadOnlyList<MarblePegDefinition> CreateDefaultPegs(MarblePhysicsConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return CreateRandomPegs(config, config.InitialPegCount, CreateDeterministicNextInt());
    }

    /// <summary>
    /// 盘面缺省确定性随机流（xorshift32）：供 <see cref="MarbleBoard"/> 与
    /// <see cref="CreateDefaultPegs"/> 共用；非法区间（<c>maxExclusive &lt;= minInclusive</c>）
    /// 返回 <c>minInclusive</c>，避免除零或绕回。
    /// </summary>
    internal static Func<int, int, int> CreateDeterministicNextInt()
    {
        var state = 0x6D2B79F5u;
        return (minInclusive, maxExclusive) =>
        {
            if (maxExclusive <= minInclusive)
                return minInclusive;

            var span = (uint)((long)maxExclusive - minInclusive);
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return (int)(minInclusive + (long)(state % span));
        };
    }
}