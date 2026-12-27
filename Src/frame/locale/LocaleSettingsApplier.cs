using Godot;
using KemoCard.Frame.Logging;

namespace KemoCard.Frame.Locale;

public static class LocaleSettingsApplier
{
    public static void Apply(string languageCode)
    {
        var resolved = LocaleRegistry.TryGet(languageCode, out var entry)
            ? entry.Code
            : LocaleSettingKeys.DefaultLanguage;
        if (string.IsNullOrWhiteSpace(resolved))
        {
            AppLog.Warning("LocaleRegistry 尚未配置语言列表，跳过区域设置。", "Locale");
            return;
        }

        TranslationServer.SetLocale(resolved);
    }
}