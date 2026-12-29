using DKP.Domain;
using DKP.Facade.Contracts;

namespace DKP.Application.Persistence;

public sealed record DkpResetSnapshot(DkpResetPreviewDto Preview, IReadOnlyList<LedgerModifierState> ActiveModifiers);

public interface IDkpResetRepository
{
    Task<DkpResetSnapshot?> GetSnapshotAsync(Guid userId, CancellationToken ct);
    Task<IReadOnlyList<DkpAwardRequest>> GetPendingGroupRequestsAsync(Guid userId, CancellationToken ct);
    Task<IReadOnlyList<BulletinItem>> DeleteProgressAsync(User user, DateTime now, CancellationToken ct);
}
