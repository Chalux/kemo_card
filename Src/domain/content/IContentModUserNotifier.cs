using KemoCard.Frame.Content;
namespace KemoCard.Domain.Content;

public interface IContentModUserNotifier
{
    void OnModLoadCompleted(ContentLoadReport report);
}