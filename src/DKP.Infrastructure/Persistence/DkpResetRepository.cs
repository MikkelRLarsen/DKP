using DKP.Application.Persistence;
using DKP.Domain;
using DKP.Infrastructure.Queries;
using Microsoft.EntityFrameworkCore;

namespace DKP.Infrastructure.Persistence;

public sealed class DkpResetRepository(CommandUnitOfWork session) : IDkpResetRepository
{
    public Task<DkpResetSnapshot?> GetSnapshotAsync(Guid userId, CancellationToken ct)
        => ReadModels.ResetSnapshotAsync(session.Db, userId, ct);

    public async Task<IReadOnlyList<DkpAwardRequest>> GetPendingGroupRequestsAsync(Guid userId, CancellationToken ct)
        => await session.Db.DkpAwardRequests.AsNoTracking()
            .Where(r => r.UserId == userId && r.RequestGroupId != null && r.Status == DkpAwardRequestStatus.Pending)
            .ToArrayAsync(ct);

    public async Task<IReadOnlyList<BulletinItem>> DeleteProgressAsync(User user, DateTime now, CancellationToken ct)
    {
        var db = session.Db;
        var requests = db.DkpAwardRequests.Where(r => r.UserId == user.Id);
        var claims = db.BulletinClaims.Where(c => c.UserId == user.Id);
        var affectedItems = await db.BulletinItems.Where(item => claims.Any(c => c.BulletinItemId == item.Id &&
            (c.Status == BulletinClaimStatus.Approved || c.Status == BulletinClaimStatus.Pending)))
            .ToArrayAsync(ct);

        // Keep delivery IDs until the bot has removed outstanding officer posts.
        var notifications = await db.DiscordNotificationOutbox.Where(n =>
            n.DeleteRequestedAtUtc == null &&
            ((n.NotificationType == "DkpAwardRequestCreated" && requests.Any(r => r.Id == n.RequestId)) ||
             (n.NotificationType == "BulletinClaimCreated" && claims.Any(c => c.Id == n.RequestId)) ||
             (n.RecipientDiscordUserId == user.DiscordId && n.SentAtUtc == null &&
                (n.NotificationType == "DkpAwardRequestReviewed" || n.NotificationType == "ShopPurchaseRefunded"))))
            .ToArrayAsync(ct);
        foreach (var notification in notifications) notification.RequestDeletion(now);

        // Execute immediately inside the command transaction so the bulletin recount sees the new quantities.
        await claims.ExecuteDeleteAsync(ct);
        await requests.ExecuteDeleteAsync(ct);
        await db.UserAchievements.Where(a => a.UserId == user.Id).ExecuteDeleteAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT reset_member_ledger({user.Id})", ct);
        return affectedItems;
    }
}
