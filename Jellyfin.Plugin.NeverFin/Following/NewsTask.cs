using Jellyfin.Plugin.NeverFin.Localization;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Tasks;

namespace Jellyfin.Plugin.NeverFin.Following;

/// <summary>
/// The planned task of Jellyfin that looks for news. The admin can start it, stop it or change how often it runs.
/// </summary>
/// <param name="round">Does the work.</param>
/// <param name="localizer">The texts.</param>
/// <param name="configuration">Knows the language of the server.</param>
public sealed class NewsTask(NewsRound round, Localizer localizer, IServerConfigurationManager configuration) : IScheduledTask
{
    /// <inheritdoc />
    public string Name => Text("name");

    /// <inheritdoc />
    public string Key => "NeverFinNews";

    /// <inheritdoc />
    public string Description => Text("description");

    /// <inheritdoc />
    public string Category => "NeverFin";

    /// <inheritdoc />
    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken) => round.RunAsync(progress, cancellationToken);

    /// <inheritdoc />
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => [new TaskTriggerInfo { Type = TaskTriggerInfoType.IntervalTrigger, IntervalTicks = TimeSpan.FromHours(6).Ticks }];

    private string Text(string key) => localizer.Get(localizer.Choose(configuration.Configuration.UICulture), "task." + key);
}
