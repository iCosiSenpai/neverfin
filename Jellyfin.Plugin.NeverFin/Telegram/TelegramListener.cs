using Microsoft.Extensions.Hosting;

namespace Jellyfin.Plugin.NeverFin.Telegram;

/// <summary>
/// Makes sure that the bot listens as long as somebody may press a button: after a restart, a change of the bot or a mistake.
/// </summary>
/// <param name="linker">Listens.</param>
public sealed class TelegramListener(TelegramLinker linker) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            linker.Listen();
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
        await linker.CancelAsync().ConfigureAwait(false);
    }
}
