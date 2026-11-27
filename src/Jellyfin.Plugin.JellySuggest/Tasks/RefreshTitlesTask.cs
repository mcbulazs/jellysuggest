using Jellyfin.Plugin.JellySuggest.Search;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.JellySuggest.Tasks;

/// <summary>Nightly refresh of the TMDB title list, shown under Dashboard → Scheduled Tasks.</summary>
public sealed class RefreshTitlesTask : IScheduledTask
{
    private readonly TitleCatalog _catalog;

    public RefreshTitlesTask(TitleCatalog catalog)
    {
        _catalog = catalog;
    }

    public string Name => "Refresh suggestion titles";

    public string Key => "JellySuggestRefreshTitles";

    public string Description => "Downloads TMDB's list of movies and series (and their translated titles) for JellySuggest's search suggestions.";

    public string Category => "JellySuggest";

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken) =>
        _catalog.RefreshAsync(progress, cancellationToken);

    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
    {
        // TMDB publishes the day's files around 08:00 UTC.
        yield return new TaskTriggerInfo
        {
            Type = TaskTriggerInfoType.DailyTrigger,
            TimeOfDayTicks = TimeSpan.FromHours(10).Ticks,
        };
    }
}
