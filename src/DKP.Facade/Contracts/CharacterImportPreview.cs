namespace DKP.Facade.Contracts;

public sealed record CharacterImportOption(long Id, string FirstName, string LastName, bool AlreadyRegistered);

public sealed record CharacterImportPreview(Guid RosterId, bool HasMain, IReadOnlyList<CharacterImportOption> Characters);
