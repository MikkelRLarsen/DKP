using DKP.Facade.Contracts;

namespace DKP.Facade.Queries;

public interface IDkpQueries
{
	Task<DkpHistoryOverviewDto> GetMyHistoryOverviewAsync(CancellationToken cancellationToken = default);
	Task<DkpResetPreviewDto?> GetMyResetPreviewAsync(CancellationToken cancellationToken = default);
	Task<DkpHistoryDto?> GetHistoryAsync(CancellationToken cancellationToken = default);
	Task<DkpHistoryDto?> GetPlayerHistoryAsync(Guid userId, CancellationToken cancellationToken = default);
	Task<IReadOnlyList<UserSummary>> GetUsersAsync(CancellationToken cancellationToken = default);
}
