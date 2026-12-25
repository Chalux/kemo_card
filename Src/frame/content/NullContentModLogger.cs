namespace KemoCard.Frame.Content;

public sealed class NullContentModLogger : IContentModLogger
{
    public void LogSkipped(ModSkipEntry entry)
    {
    }

    public void LogConflict(ContentIdConflictEntry entry)
    {
    }

    public void LogValidationError(ContentDefinitionValidationError entry)
    {
    }

    public void LogScriptLoadError(ScriptLoadError entry)
    {
    }

    public void LogWarning(string message)
    {
    }
}
