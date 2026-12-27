using System.Text.Json;

namespace KemoCard.Frame.Condition;

public static class CondTypeHandler
{
    public delegate bool TryParseDelegate<TArgs>(
        JsonElement args,
        string sourcePath,
        out TArgs? parsed,
        out string? error);

    public static ICondTypeHandler<TContext> Create<TContext, TArgs>(
        string id,
        string shortTipKey,
        string longTipKey,
        TryParseDelegate<TArgs> tryParse,
        Func<TArgs, TContext, LeafEvalData> check,
        bool targetScoped = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(tryParse);
        ArgumentNullException.ThrowIfNull(check);

        return new Handler<TContext, TArgs>(id, shortTipKey, longTipKey, tryParse, check, targetScoped);
    }

    private sealed class Handler<TContext, TArgs> : ICondTypeHandler<TContext>
    {
        private readonly TryParseDelegate<TArgs> _tryParse;
        private readonly Func<TArgs, TContext, LeafEvalData> _check;

        public Handler(
            string id,
            string shortTipKey,
            string longTipKey,
            TryParseDelegate<TArgs> tryParse,
            Func<TArgs, TContext, LeafEvalData> check,
            bool targetScoped)
        {
            Id = id;
            ShortTipKey = shortTipKey;
            LongTipKey = longTipKey;
            _tryParse = tryParse;
            _check = check;
            TargetScoped = targetScoped;
        }

        public string Id { get; }
        public string ShortTipKey { get; }
        public string LongTipKey { get; }
        public bool TargetScoped { get; }

        public bool TryParse(JsonElement args, string sourcePath, out object? parsedArgs, out string? error)
        {
            if (!_tryParse(args, sourcePath, out var typed, out error))
            {
                parsedArgs = null;
                return false;
            }

            parsedArgs = typed;
            return true;
        }

        public LeafEvalData Check(object parsedArgs, TContext context)
        {
            if (parsedArgs is null && typeof(TArgs).IsValueType && Nullable.GetUnderlyingType(typeof(TArgs)) is null)
            {
                throw new InvalidOperationException($"CondType '{Id}' 的参数类型为值类型 {typeof(TArgs).Name}，不能为 null。");
            }
            return _check((TArgs)parsedArgs!, context);
        }
    }
}