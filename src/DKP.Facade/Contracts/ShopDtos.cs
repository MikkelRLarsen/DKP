namespace DKP.Facade.Contracts;

public sealed record ShopItemAchievementRequirementDto(Guid AchievementId, string AchievementName);
public sealed record ShopPurchaseLimitDto(Guid Id, string SharedKey, int? MaxPerUser, int? MaxActivePerUser, int? MaxPerDay, int? MaxPerWeek, int? MaxPerMonth, bool IsActive);
public sealed record ShopPurchaseLimitInput(string SharedKey, int? MaxPerUser, int? MaxActivePerUser, int? MaxPerDay, int? MaxPerWeek, int? MaxPerMonth);
public sealed record ShopItemDto(Guid Id, string Key, string Name, string Description, int Price, int MaxPerUser, bool IsActive, IReadOnlyList<ShopItemAchievementRequirementDto> AchievementRequirements = null!, string? PurchaseLimitKey = null, int? MaxActivePerUser = null, int? MaxPerDay = null, int? MaxPerWeek = null, int? MaxPerMonth = null, Guid? PurchaseLimitId = null, string? PurchaseLimitSharedKey = null, bool IsHidden = false);
public sealed record ShopPurchaseDto(Guid Id, Guid UserId, string UserName, string? MainCharacterName, Guid ShopItemId, string ItemName, int Quantity, int TotalDkpCost, DateTime CreatedAtUtc, DateTime? CancelledAtUtc, bool IsUsed = false, bool IsManuallyUsed = false, string? Comment = null)
{
	public bool IsCancelled => CancelledAtUtc is not null;
	public string Status => IsCancelled ? "Cancelled" : IsUsed ? "Used" : "Active";
}
public sealed record ShopItemInput(string Key, string Name, string Description, int Price, int MaxPerUser, IReadOnlyList<Guid>? AchievementIds = null, string? PurchaseLimitKey = null, int? MaxActivePerUser = null, int? MaxPerDay = null, int? MaxPerWeek = null, int? MaxPerMonth = null, Guid? PurchaseLimitId = null);
public sealed record ShopPurchaseRequest(Guid ShopItemId, int Quantity, string? Comment = null);
public sealed record AdminShopPurchaseRequest(Guid ShopItemId, int Quantity, IReadOnlyList<Guid> TargetUserIds);
public sealed record ActivePurchaseItemDto(string Key, string Name, int Quantity, int MaxPerUser, int RemainingQuantity, int Price, int? RollBonusValue)
{
	public bool IsRollBonus => RollBonusValue is not null;
}
public sealed record ActivePurchaseOverviewDto(IReadOnlyList<ActivePurchaseItemDto> Items, int RollBonus);
public sealed record ShopItemAvailabilityDto(Guid ShopItemId, string Key, string Name, string Description, int Price, int MaxPerUser, int? RollBonusValue, int ActiveQuantity, int UsedQuantity, int CountedQuantity, int RemainingQuantity, bool IsAvailable, IReadOnlyList<ShopItemAchievementRequirementDto> AchievementRequirements, string? PurchaseLimitKey = null, int? MaxActivePerUser = null, int? MaxPerDay = null, int? MaxPerWeek = null, int? MaxPerMonth = null, int? DailyRemaining = null, int? WeeklyRemaining = null, int? MonthlyRemaining = null)
{
	public bool IsRollBonus => RollBonusValue is not null;
}
