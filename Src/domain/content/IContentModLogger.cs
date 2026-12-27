using KemoCard.Frame.Content;

namespace KemoCard.Domain.Content;

public interface IContentModLogger
{
    void LogSkipped(ModSkipEntry entry);

    void LogConflict(ContentIdConflictEntry entry);

    void LogValidationError(ContentDefinitionValidationError entry);

    void LogScriptLoadError(ScriptLoadError entry);

    void LogWarning(string message);
}
