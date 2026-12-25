namespace KemoCard.Frame.Gas;

public sealed class AttributeModifier
{
    public EAttributeModifierOp Op { get; }
    public float Magnitude { get; }
    public int Order { get; }
    public object? SourceHandle { get; }

    public AttributeModifier(
        EAttributeModifierOp op,
        float magnitude,
        int order = 0,
        object? sourceHandle = null)
    {
        Op = op;
        Magnitude = magnitude;
        Order = order;
        SourceHandle = sourceHandle;
    }

    /// <summary>
    /// 按层数缩放修饰幅度：<c>Add = m × stacks</c>、<c>Multiply/Divide = m^stacks</c>、<c>Override = m</c>。
    /// 修复此前对所有操作线性乘以层数导致 Multiply/Divide/Override 叠层失真。
    /// </summary>
    public static float ScaleMagnitudeByStacks(EAttributeModifierOp op, float magnitude, int stacks)
    {
        if (!float.IsFinite(magnitude))
            return float.NaN;
        if (stacks <= 1 || op == EAttributeModifierOp.Override)
            return magnitude;

        return op switch
        {
            EAttributeModifierOp.Add => magnitude * stacks,
            EAttributeModifierOp.Multiply or EAttributeModifierOp.Divide => MathF.Pow(magnitude, stacks),
            _ => magnitude,
        };
    }
}