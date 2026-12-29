using DKP.Application.Persistence;
using DKP.Domain;
using Microsoft.EntityFrameworkCore;

namespace DKP.Infrastructure.Persistence;

public sealed class DkpAwardRequestRepository(CommandUnitOfWork session) : IDkpAwardRequestRepository
{
    public Task<DkpAwardRequest?> FindAsync(Guid id, CancellationToken ct = default) => session.Db.DkpAwardRequests.SingleOrDefaultAsync(x => x.Id == id, ct);
    // Review a group only by its explicit ID. An individual row ID must never approve other players silently.
    public async Task<IReadOnlyList<DkpAwardRequest>> GetPendingForReviewAsync(Guid reviewId, CancellationToken ct = default)
        => await session.Db.DkpAwardRequests
            .Where(x => x.Status == DkpAwardRequestStatus.Pending &&
                        (x.RequestGroupId == reviewId || (x.RequestGroupId == null && x.Id == reviewId)))
            .OrderBy(x => x.UserId).ToArrayAsync(ct);
    public Task<bool> HasPendingAsync(Guid userId, Guid? presetId, Guid? achievementId, CancellationToken ct = default) => session.Db.DkpAwardRequests.AnyAsync(x => x.UserId == userId && x.PresetId == presetId && x.AchievementId == achievementId && x.Status == DkpAwardRequestStatus.Pending, ct);
    public Task<int> GetPendingQuantityAsync(Guid userId, Guid presetId, CancellationToken ct = default) => session.Db.DkpAwardRequests.Where(x => x.UserId == userId && x.PresetId == presetId && x.Status == DkpAwardRequestStatus.Pending).SumAsync(x => x.Quantity, ct);
    public Task AddAsync(DkpAwardRequest request, CancellationToken ct = default) { session.Db.DkpAwardRequests.Add(request); return Task.CompletedTask; }
}
