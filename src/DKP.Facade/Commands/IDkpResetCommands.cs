using DKP.Facade.Contracts;

namespace DKP.Facade.Commands;

public interface IDkpResetCommands
{
    Task<bool> TryResetAsync(DkpResetPreviewDto expected, string confirmation, CancellationToken cancellationToken = default);
}
