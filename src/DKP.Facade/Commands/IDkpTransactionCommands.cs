using DKP.Facade.Contracts;

namespace DKP.Facade.Commands;

public interface IDkpTransactionCommands
{
	/// <summary>Resets only the signed-in user's positive balance. Returns false if the confirmed balance is no longer available.</summary>
	Task<bool> TryResetMyBalanceAsync(int expectedBalance, string confirmation, CancellationToken cancellationToken = default);
	Task<DkpTransactionDto> AddAsync(CreateDkpTransactionRequest request, CancellationToken cancellationToken = default);
	Task<DkpTransactionDto> RemoveAsync(CreateDkpTransactionRequest request, CancellationToken cancellationToken = default);
	Task<IReadOnlyList<DkpTransactionDto>> AddManyAsync(CreateDkpTransactionsRequest request, CancellationToken cancellationToken = default);
	Task<IReadOnlyList<DkpTransactionDto>> RemoveManyAsync(CreateDkpTransactionsRequest request, CancellationToken cancellationToken = default);
}
