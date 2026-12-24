using Jellyfin.Data.Events.Users;
using Jellyfin.Plugin.NeverFin.Channels;
using Jellyfin.Plugin.NeverFin.Storage;
using MediaBrowser.Controller.Events;

namespace Jellyfin.Plugin.NeverFin.Watching;

/// <summary>
/// Forgets a person when their Jellyfin user is deleted.
/// </summary>
/// <param name="store">Keeps the addresses and the history.</param>
/// <param name="connector">May be waiting for this person.</param>
public sealed class DeletedUsers(Store store, Connector connector) : IEventConsumer<UserDeletedEventArgs>
{
    /// <inheritdoc />
    public Task OnEvent(UserDeletedEventArgs eventArgs)
    {
        ArgumentNullException.ThrowIfNull(eventArgs);
        connector.Cancel(eventArgs.Argument.Id);
        store.Change(s => s.Forget(eventArgs.Argument.Id, eventArgs.Argument.Username));
        return Task.CompletedTask;
    }
}
