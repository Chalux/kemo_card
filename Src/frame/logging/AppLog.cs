using System;

namespace KemoCard.Frame.Logging;

public static class AppLog
{
    private static volatile IAppLog _implementation = NullAppLog.Instance;

    public static void Configure(IAppLog implementation)
    {
        ArgumentNullException.ThrowIfNull(implementation);
        if (implementation is StaticAppLogBridge)
        {
            throw new ArgumentException(
                "不能将 StaticAppLogBridge 注入 AppLog.Configure（会导致无限递归 StackOverflowException）。",
                nameof(implementation));
        }
        _implementation = implementation;
    }

    public static void Debug(string message, string? category = null) =>
        _implementation.Debug(message, category);

    public static void Info(string message, string? category = null) =>
        _implementation.Info(message, category);

    public static void Warning(string message, string? category = null) =>
        _implementation.Warning(message, category);

    public static void Error(string message, string? category = null) =>
        _implementation.Error(message, category);
}