using DKP.Facade.Contracts;

namespace DKP.Facade.Queries;

public interface IBotNotificationQueries
{
    Task<IReadOnlyList<DiscordNotificationDto>> ClaimPendingAsync(int limit = 10, string? target = null,
        bool includeForumEdits = false, CancellationToken cancellationToken = default);
}
