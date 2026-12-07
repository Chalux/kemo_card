using System.Text.Json;

namespace KemoCard.Frame.Condition;

public interface ICondTypeHandler<TContext>
{
    string Id { get; }
    string ShortTipKey { get; }
    string LongTipKey { get; }

    /// <summary>
    /// 该条件是否依赖「效果目标」，需要在效果执行前逐目标过滤。
    /// 默认 false；目标限定条件在注册时显式声明，避免执行器维护第二份条件名单。
    /// </summary>
    bool TargetScoped => false;

    bool TryParse(JsonElement args, string sourcePath, out object? parsedArgs, out string? error);
    LeafEvalData Check(object parsedArgs, TContext context);
}