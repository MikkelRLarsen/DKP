namespace DKP.Application.Characters;

public sealed record BattleNetCharacter(long Id, string FirstName, string LastName);
public sealed record BattleNetRoster(Guid Id, string Region, IReadOnlyList<BattleNetCharacter> Characters);

public interface IBattleNetRosterStore
{
    bool IsEnabled { get; }
    BattleNetRoster? Get(string discordId);
    void Set(string discordId, BattleNetRoster roster);
}
