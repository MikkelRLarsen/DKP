using DKP.Facade.Contracts;

namespace DKP.Facade.Commands;

public interface ICharacterCommands
{
	bool IsBattleNetImportEnabled { get; }
	Task<CharacterImportPreview?> GetImportPreviewAsync(CancellationToken cancellationToken = default);
	Task<int> ImportAsync(Guid rosterId, IReadOnlyCollection<long> characterIds, long? mainCharacterId, CancellationToken cancellationToken = default);
	Task<CharacterDto> CreateAsync(CharacterInput input, CancellationToken cancellationToken = default);
	Task<CharacterDto?> UpdateAsync(Guid characterId, CharacterInput input, CancellationToken cancellationToken = default);
	Task<bool> DeleteAsync(Guid characterId, CancellationToken cancellationToken = default);
	Task<bool> SetMainCharacterAsync(Guid characterId, CancellationToken cancellationToken = default);
}
