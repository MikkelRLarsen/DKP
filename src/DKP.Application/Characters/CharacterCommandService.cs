using DKP.Application.Authentication;
using DKP.Application.Persistence;
using DKP.Domain;
using DKP.Facade.Commands;
using DKP.Facade.Contracts;
namespace DKP.Application.Characters;

public sealed class CharacterCommandService(
    CommandContext context, ICharacterRepository characters, IBattleNetRosterStore rosters, TimeProvider time) : ICharacterCommands
{
    public bool IsBattleNetImportEnabled => rosters.IsEnabled;

    public Task<CharacterDto> CreateAsync(CharacterInput input, CancellationToken ct = default)
        => context.ExecuteAsync([], false, async actor =>
        {
            await characters.DeleteExpiredImportsAsync(UtcNow, ct, actor.Id);
            return ToDto(await AddCharacterAsync(actor.Id, input, ct));
        }, ct);

    public Task<CharacterDto?> UpdateAsync(Guid characterId, CharacterInput input, CancellationToken ct = default)
        => context.ExecuteAsync<CharacterDto?>([], false, async actor =>
        {
            CharacterRules.Validate(input);
            await characters.DeleteExpiredImportsAsync(UtcNow, ct, actor.Id);
            var character = await characters.FindForUserAsync(characterId, actor.Id, ct);
            if (character is null) return null;
            character.Update(input.FirstName.Trim(), input.LastName.Trim());
            return ToDto(character);
        }, ct);

    public Task<bool> DeleteAsync(Guid characterId, CancellationToken ct = default)
        => context.ExecuteAsync([], false, async actor =>
        {
            var character = await characters.FindForUserAsync(characterId, actor.Id, ct);
            if (character is null) return false;
            characters.Remove(character);
            return true;
        }, ct);

    public Task<bool> SetMainCharacterAsync(Guid characterId, CancellationToken ct = default)
        => context.ExecuteAsync([], false, async actor =>
        {
            await characters.DeleteExpiredImportsAsync(UtcNow, ct, actor.Id);
            var owned = await characters.FindAllForUserAsync(actor.Id, ct);
            var selected = owned.SingleOrDefault(x => x.Id == characterId);
            if (selected is null) return false;
            await SetMainAsync(selected, owned.SingleOrDefault(x => x.IsMain), ct);
            return true;
        }, ct);

    public async Task StoreBattleNetRosterAsync(string discordId, string region, IReadOnlyList<BattleNetCharacter> roster, CancellationToken ct)
    {
        var source = roster.Select(x => (x.Id, NameKey(x.FirstName, x.LastName))).ToHashSet();
        await context.ExecuteAsDiscordUserAsync(discordId, [], false, async actor =>
        {
            var owned = await characters.FindAllForUserAsync(actor.Id, ct);
            foreach (var character in owned)
            {
                if (character.BattleNetRegion == region && character.BattleNetCharacterId is long id &&
                    source.Contains((id, NameKey(character.FirstName, character.LastName))))
                    character.VerifyBattleNetCharacter(id, region, UtcNow);
            }
            return true;
        }, ct);
        rosters.Set(discordId, new(Guid.NewGuid(), region, roster));
    }

    public Task<CharacterImportPreview?> GetImportPreviewAsync(CancellationToken ct = default)
        => context.ExecuteAsync<CharacterImportPreview?>([], false, async actor =>
        {
            var roster = rosters.Get(actor.DiscordId);
            if (roster is null) return null;

            var owned = await characters.FindAllForUserAsync(actor.Id, ct);
            return new(roster.Id, owned.Any(x => x.IsMain), CompareRoster(roster, owned));
        }, ct);

    public Task<int> ImportAsync(Guid rosterId, IReadOnlyCollection<long> characterIds, long? mainCharacterId, CancellationToken ct = default)
        => context.ExecuteAsync([], false, async actor =>
        {
            var roster = rosters.Get(actor.DiscordId);
            if (roster is null || roster.Id != rosterId)
                throw new InvalidOperationException("The Battle.net character list has expired. Check for new characters and try again.");
            var selected = characterIds.ToHashSet();
            if (selected.Count == 0 || (mainCharacterId is long mainId && !selected.Contains(mainId)))
                throw new InvalidOperationException("Select characters to import and choose a main from that selection.");

            var now = UtcNow;
            await characters.DeleteExpiredImportsAsync(now, ct, actor.Id);
            var owned = await characters.FindAllForUserAsync(actor.Id, ct);
            var candidates = CompareRoster(roster, owned)
                .Where(x => selected.Contains(x.Id) && !x.AlreadyRegistered).ToArray();
            if (candidates.Length != selected.Count)
                throw new InvalidOperationException("Some selected characters are already registered or unavailable. Review the refreshed list and try again.");

            Character? newMain = null;
            foreach (var candidate in candidates)
            {
                var character = await AddCharacterAsync(actor.Id, new(candidate.FirstName, candidate.LastName), ct);
                character.VerifyBattleNetCharacter(candidate.Id, roster.Region, now);
                if (candidate.Id == mainCharacterId) newMain = character;
            }
            if (newMain is not null)
                await SetMainAsync(newMain, owned.SingleOrDefault(x => x.IsMain), ct);
            return candidates.Length;
        }, ct);

    private static CharacterImportOption[] CompareRoster(BattleNetRoster roster, IReadOnlyList<Character> owned)
    {
        var names = owned.Select(x => NameKey(x.FirstName, x.LastName)).ToHashSet();
        var importedIds = owned.Where(x => x.BattleNetRegion == roster.Region).Select(x => x.BattleNetCharacterId).ToHashSet();
        return roster.Characters.Select(x => new CharacterImportOption(x.Id, x.FirstName, x.LastName,
            names.Contains(NameKey(x.FirstName, x.LastName)) || importedIds.Contains(x.Id))).ToArray();
    }

    private async Task<Character> AddCharacterAsync(Guid userId, CharacterInput input, CancellationToken ct)
    {
        CharacterRules.Validate(input);
        var character = new Character(userId, input.FirstName.Trim(), input.LastName.Trim());
        await characters.AddAsync(character, ct);
        return character;
    }

    private async Task SetMainAsync(Character selected, Character? oldMain, CancellationToken ct)
    {
        if (selected.IsMain) return;
        if (oldMain is not null)
        {
            oldMain.ClearMain();
            // Release the filtered unique index inside the current transaction.
            await characters.SaveChangesAsync(ct);
        }
        selected.SetAsMain();
    }

    private DateTime UtcNow => time.GetUtcNow().UtcDateTime;
    private static (string First, string Last) NameKey(string first, string last)
        => (first.Trim().ToUpperInvariant(), last.Trim().ToUpperInvariant());

    private static CharacterDto ToDto(Character c) => new(c.Id, c.FirstName, c.LastName, c.IsMain, c.BattleNetCharacterId.HasValue);
}
