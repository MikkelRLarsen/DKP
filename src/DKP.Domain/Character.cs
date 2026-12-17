namespace DKP.Domain;

public sealed class Character
{
	public const int BattleNetRetentionDays = 30;

	private Character()
	{
	}

	public Character(Guid userId, string firstName, string lastName)
	{
		Id = Guid.NewGuid();
		UserId = userId;
		FirstName = firstName;
		LastName = lastName;
		IsMain = false;
	}

	public Guid Id { get; private set; }
	public Guid UserId { get; private set; }
	public string FirstName { get; private set; } = string.Empty;
	public string LastName { get; private set; } = string.Empty;
	public bool IsMain { get; private set; }
	public long? BattleNetCharacterId { get; private set; }
	public string? BattleNetRegion { get; private set; }
	public DateTime? BattleNetVerifiedAtUtc { get; private set; }
	public User User { get; private set; } = null!;

	public void Update(string firstName, string lastName)
	{
		if (BattleNetCharacterId.HasValue)
			throw new ArgumentException("Battle.net character names come from the WoW Forever roster.");
		FirstName = firstName;
		LastName = lastName;
	}

	public void SetAsMain() => IsMain = true;

	public void ClearMain() => IsMain = false;

	public void VerifyBattleNetCharacter(long id, string region, DateTime verifiedAtUtc)
	{
		BattleNetCharacterId = id;
		BattleNetRegion = region;
		BattleNetVerifiedAtUtc = verifiedAtUtc;
	}
}
