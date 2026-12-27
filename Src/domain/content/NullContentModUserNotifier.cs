using KemoCard.Frame.Content;
namespace KemoCard.Domain.Content;

public sealed class NullContentModUserNotifier : IContentModUserNotifier
{
    public void OnModLoadCompleted(ContentLoadReport report)
    {
    }
}