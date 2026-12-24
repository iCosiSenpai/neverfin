using Jellyfin.Data.Events.Users;
using Jellyfin.Plugin.NeverFin.Storage;
using Jellyfin.Plugin.NeverFin.Telegram;
using MediaBrowser.Controller.Events;

namespace Jellyfin.Plugin.NeverFin.Watching;

/// <summary>
/// Forgets a person when their Jellyfin user is deleted.
/// </summary>
/// <param name="store">Keeps the chats and the history.</param>
/// <param name="linker">May be waiting for this person.</param>
public sealed class DeletedUsers(Store store, TelegramLinker linker) : IEventConsumer<UserDeletedEventArgs>
{
    /// <inheritdoc />
    public async Task OnEvent(UserDeletedEventArgs eventArgs)
    {
        ArgumentNullException.ThrowIfNull(eventArgs);
        await linker.CancelAsync(eventArgs.Argument.Id).ConfigureAwait(false);
        store.Change(s => s.Forget(eventArgs.Argument.Id, eventArgs.Argument.Username));
    }
}
