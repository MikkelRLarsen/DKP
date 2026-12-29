using DKP.Application.Persistence;
using DKP.Domain;
using DKP.Facade.Contracts;
using DKP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
namespace DKP.Infrastructure.Queries;

internal static class ReadModels
{
    public static async Task<DkpResetSnapshot?> ResetSnapshotAsync(DkpDbContext db, Guid userId, CancellationToken ct)
    {
        var events = await db.DkpEvents.AsNoTracking().Where(e => e.UserId == userId)
            .OrderBy(e => e.Sequence).ToArrayAsync(ct);
        var requests = await db.DkpAwardRequests.Where(r => r.UserId == userId)
            .OrderBy(r => r.Id).Select(r => new { r.Id, r.Status }).ToArrayAsync(ct);
        var claims = await db.BulletinClaims.Where(c => c.UserId == userId)
            .OrderBy(c => c.Id).Select(c => new { c.Id, c.Status }).ToArrayAsync(ct);
        var achievements = await db.UserAchievements.CountAsync(a => a.UserId == userId, ct);
        if (requests.Length == 0 && claims.Length == 0 && achievements == 0 &&
            events.All(e => e.EventType == nameof(LootReserveModifierGranted))) return null;

        var state = LedgerReplayState.Replay(events);
        // The last immutable event identifies the stream. Pending/rejected requests can change without an event.
        var snapshot = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            userId, lastEvent = events.LastOrDefault()?.Id, requests, claims
        });
        var version = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(snapshot));
        var penalties = state.Modifiers.Values.Where(m => m.IsActive).ToArray();
        var preview = new DkpResetPreviewDto(state.Balance, state.Purchases.Count, state.PresetUsage.Values.Sum(),
            achievements, requests.Length, claims.Length, penalties.Length, version);
        return new(preview, penalties);
    }

    public static async Task<LedgerReplayState> StateAsync(DkpDbContext db, Guid? userId, CancellationToken ct)
    {
        var query = db.DkpEvents.AsNoTracking();
        if (userId is Guid id) query = query.Where(x => x.UserId == id);
        return LedgerReplayState.Replay(await query.ToArrayAsync(ct));
    }
    public static IQueryable<CharacterDto> Characters(DkpDbContext db, Guid id) => db.Characters.Where(x => x.UserId == id).OrderByDescending(x => x.IsMain).ThenBy(x => x.LastName).ThenBy(x => x.FirstName).ThenBy(x => x.Id).Select(x => new CharacterDto(x.Id, x.FirstName, x.LastName, x.IsMain, x.BattleNetCharacterId.HasValue));
    public static IQueryable<UserSummary> Users(DkpDbContext db) => db.Users.OrderBy(x => x.DiscordName).ThenBy(x => x.Id).Select(x => new UserSummary(x.Id, x.DiscordId, x.DiscordName, x.AvatarUrl, Role(x.Role), x.Characters.Where(c => c.IsMain).Select(c => c.FirstName + " " + c.LastName).FirstOrDefault(), x.IsBlocked, x.BlockedAtUtc, x.BlockReason));
    public static async Task<IReadOnlyList<ShopItemDto>> ItemsAsync(DkpDbContext db, bool activeOnly, CancellationToken ct)
    {
        var items = await db.ShopItems.AsNoTracking().Where(x => !activeOnly || x.IsActive).OrderBy(x => x.Name).ThenBy(x => x.Id).ToArrayAsync(ct);
        var requirements = await db.ShopItemAchievementRequirements.AsNoTracking().Join(db.AchievementDefinitions.AsNoTracking(), r => r.AchievementId, a => a.Id, (r, a) => new { r.ShopItemId, Dto = new ShopItemAchievementRequirementDto(a.Id, a.Name) }).ToArrayAsync(ct);
        var limits = await db.ShopPurchaseLimits.AsNoTracking().ToDictionaryAsync(x => x.Id, ct);
        return items.Select(x =>
        {
            var inherited = x.PurchaseLimitId is Guid limitId && limits.TryGetValue(limitId, out var configured) ? configured : null;
            return new ShopItemDto(
                x.Id,
                x.Key,
                x.Name,
                x.Description,
                x.Price,
                inherited?.MaxPerUser ?? x.MaxPerUser,
                x.IsActive,
                requirements.Where(r => r.ShopItemId == x.Id).Select(r => r.Dto).ToArray(),
                x.PurchaseLimitKey,
                inherited?.MaxActivePerUser ?? x.MaxActivePerUser,
                inherited?.MaxPerDay ?? x.MaxPerDay,
                inherited?.MaxPerWeek ?? x.MaxPerWeek,
                inherited?.MaxPerMonth ?? x.MaxPerMonth,
                x.PurchaseLimitId,
                inherited?.SharedKey, x.IsHidden);
        }).ToArray();
    }
    public static async Task<DkpHistoryDto> HistoryAsync(DkpDbContext db, Guid id, CancellationToken ct)
        => await HistoryAsync(db, await StateAsync(db, id, ct), ct);

    public static async Task<DkpHistoryOverviewDto> HistoryOverviewAsync(DkpDbContext db, Guid id, CancellationToken ct)
    {
        var state = await StateAsync(db, id, ct);
        return new(await HistoryAsync(db, state, ct), await PresetSummaryAsync(db, state, ct));
    }

    private static async Task<IReadOnlyList<DkpPresetSummaryDto>> PresetSummaryAsync(
        DkpDbContext db, LedgerReplayState state, CancellationToken ct)
    {
        if (state.PresetUsage.Count == 0) return [];

        // Include inactive presets. Only the name comes from the current definition.
        var ids = state.PresetUsage.Keys.ToArray();
        var names = await db.DkpAwardPresets.Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.Name }).ToDictionaryAsync(p => p.Id, p => p.Name, ct);

        return state.Activities
            .Where(a => a.PresetId.HasValue)
            .GroupBy(a => a.PresetId!.Value)
            .Select(g => new DkpPresetSummaryDto(g.Key, names.GetValueOrDefault(g.Key, g.Last().Reason),
                g.Count(), g.Sum(a => (long)a.Amount)))
            .OrderByDescending(p => p.TotalDkp)
            .ThenBy(p => p.PresetName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.PresetId)
            .ToArray();
    }

    private static async Task<DkpHistoryDto> HistoryAsync(DkpDbContext db, LedgerReplayState state, CancellationToken ct)
    {
        var actorNames = await db.Users.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.DiscordName, ct);
        var entries = state.Activities.OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.EventId).Select(x => new DkpTransactionDto(x.EventId, x.Amount, x.Reason, x.CreatedAtUtc, actorNames.GetValueOrDefault(x.ActorUserId, "Unknown"))).ToArray();
        return new(new(state.Balance), entries);
    }
    public static async Task<IReadOnlyList<ShopPurchaseDto>> PurchasesAsync(DkpDbContext db, Guid? userId, CancellationToken ct)
    {
        var users = await db.Users.AsNoTracking().Include(x => x.Characters).ToDictionaryAsync(x => x.Id, ct);
        var events = await db.DkpEvents.AsNoTracking().Where(x => userId == null || x.UserId == userId).ToArrayAsync(ct);
        var state = LedgerReplayState.Replay(events);
        return state.Purchases.Values.OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.PurchaseId).Select(p => { var user = users[p.UserId]; var main = user.Characters.FirstOrDefault(x => x.IsMain); return new ShopPurchaseDto(p.PurchaseId, p.UserId, user.DiscordName, main is null ? null : $"{main.FirstName} {main.LastName}", p.ShopItemId, p.ItemName, p.Quantity, p.TotalDkpCost, p.CreatedAtUtc, p.CancelledAtUtc, p.IsConsumed, p.IsManuallyUsed, p.Comment); }).ToArray();
    }
    public static Facade.Contracts.UserRole Role(Domain.UserRole role) => role switch { Domain.UserRole.Member => Facade.Contracts.UserRole.Member, Domain.UserRole.Officer => Facade.Contracts.UserRole.Officer, _ => throw new InvalidOperationException("Unknown user role.") };
}
