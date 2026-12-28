using DKP.Application.DkpTransactions;
using DKP.Application.LootReserve;
using DKP.Application.Persistence;
using DKP.Domain;
using DKP.Infrastructure.Persistence;
using DKP.Infrastructure.Queries;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace DKP.UnitTest;

public sealed class LedgerFlowTests : DatabaseTest
{
    [Fact]
    public async Task Member_reset_physically_removes_only_own_progress_and_allows_earning_again()
    {
        var member = As("member");
        var admin = As("officer");
        await FundAsync(Member.Id, 80);
        await FundAsync(Other.Id, 30);
        var preset = await admin.Presets.CreateAsync(new("Dungeon", 5, "Completion", 1));
        var award = await member.AwardRequests.CreateAsync(new(preset.Id, 1, null));
        await admin.AwardRequests.ApproveAsync(award.Id, new(null));
        await admin.Presets.ApplyAsync(Other.Id, preset.Id);
        var achievement = await admin.Achievements.CreateAsync(new("first", "First", "First run", 10));
        var request = await member.AwardRequests.CreateAsync(new(null, 1, null, achievement.Id));
        await admin.AwardRequests.ApproveAsync(request.Id, new(null));
        await admin.Achievements.GrantAsync(achievement.Id, [Other.Id]);
        await member.Characters.CreateAsync(new("First", "Last"));
        var purchase = Assert.Single(await member.Shop.PurchaseAsync(new(SoftReserveId, 1)));
        await member.Shop.PurchaseAsync(new(BonusId(10), 1));
        var queries = new DkpQueries(member.Queries);
        var preview = await queries.GetMyResetPreviewAsync();
        Assert.NotNull(preview);
        Assert.Equal(75, preview.Balance);
        Assert.Equal(2, preview.Purchases);
        Assert.Equal(2, preview.AwardRequests);
        Assert.Equal(1, preview.PresetApplications);
        Assert.Equal(1, preview.Achievements);
        Assert.False(await As("other").Reset.TryResetAsync(preview, "reset"));

        var results = await Task.WhenAll(member.Reset.TryResetAsync(preview, "reset"),
            As("member").Reset.TryResetAsync(preview, "reset"));
        Assert.Single(results, success => success);

        var after = await queries.GetMyHistoryOverviewAsync();
        Assert.Equal(0, after.History.Balance.Amount);
        Assert.Equal(45, await BalanceAsync(Other.Id));
        Assert.Empty(after.PresetSummary);
        Assert.Empty(after.History.Transactions);
        Assert.Null(await queries.GetMyResetPreviewAsync());
        Assert.Empty(await new ShopQueries(member.Queries).GetPurchasesAsync());
        Assert.Empty((await new BotAchievementQueries(Factory).GetOverviewAsync("member"))!.UserAchievements);
        Assert.Equal(1, Assert.Single((await new BotDkpPresetQueries(Factory).GetAvailableSourcesAsync("member"))!).Remaining);
        Assert.Empty((await new PlayerDetailsQueries(admin.Queries).GetAsync(Member.Id))!.PresetSummary);
        Assert.Empty((await new GuildActivityQueries(member.Queries).GetAsync(new(UserId: Member.Id))).Items);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => member.Shop.CancelAsync(purchase.Id));
        await using var db = Factory.CreateDbContext();
        Assert.False(await db.DkpEvents.AnyAsync(e => e.UserId == Member.Id));
        Assert.False(await db.DkpAwardRequests.AnyAsync(r => r.UserId == Member.Id));
        Assert.False(await db.UserAchievements.AnyAsync(a => a.UserId == Member.Id));
        Assert.True(await db.UserAchievements.AnyAsync(a => a.UserId == Other.Id));
        Assert.True(await db.Characters.AnyAsync(c => c.UserId == Member.Id));

        await admin.Presets.ApplyAsync(Member.Id, preset.Id);
        await admin.Achievements.GrantAsync(achievement.Id, [Member.Id]);
        Assert.Equal(15, await BalanceAsync(Member.Id));
        Assert.Equal(new long[] { 1, 2 }, await db.DkpEvents.Where(e => e.UserId == Member.Id).OrderBy(e => e.Sequence).Select(e => e.Sequence).ToArrayAsync());
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.DkpEvents.Where(e => e.UserId == Member.Id).ExecuteDeleteAsync());
    }

    [Fact]
    public async Task Reset_requires_exact_confirmation_and_unchanged_progress_and_cannot_clear_debt()
    {
        var member = As("member");
        var queries = new DkpQueries(member.Queries);
        Assert.Null(await queries.GetMyResetPreviewAsync());
        await As("officer").Dkp.RemoveAsync(new(Member.Id, 10, "Correction"));
        Assert.False(await member.Reset.TryResetAsync((await queries.GetMyResetPreviewAsync())!, "reset"));
        await FundAsync(Member.Id, 50);
        var preview = (await queries.GetMyResetPreviewAsync())!;
        foreach (var invalid in new[] { "", "RESET", "reset ", "res" })
            await Assert.ThrowsAsync<ArgumentException>(() => member.Reset.TryResetAsync(preview, invalid));
        await FundAsync(Member.Id, 5);
        Assert.False(await member.Reset.TryResetAsync(preview, "reset"));
        await As("officer").Dkp.RemoveAsync(new(Member.Id, 5, "Correction"));
        Assert.False(await member.Reset.TryResetAsync(preview, "reset"));
        Assert.Equal(40, await BalanceAsync(Member.Id));
        await using var db = Factory.CreateDbContext();
        Assert.Equal(4, await db.DkpEvents.CountAsync());
    }

    [Fact]
    public async Task Reset_at_zero_clears_pending_requests_and_claims_and_recounts_shared_item()
    {
        var member = As("member");
        var admin = As("officer");
        var preset = await admin.Presets.CreateAsync(new("Once", 5, "Completion", 1));
        var request = await member.AwardRequests.CreateAsync(new(preset.Id, 1, null));
        var item = await admin.Bulletins.CreateItemAsync(new("Run", "Guild run", 5, 3, true, null));
        var claim = await member.Bulletins.ClaimAsync(new(item.Id, 1, null));
        var other = await As("other").Bulletins.ClaimAsync(new(item.Id, 1, null));
        var queries = new DkpQueries(member.Queries);
        var preview = (await queries.GetMyResetPreviewAsync())!;
        Assert.Equal(0, preview.Balance);
        Assert.Equal(1, preview.AwardRequests);
        Assert.Equal(1, preview.BulletinClaims);
        await member.AwardRequests.CancelAsync(request.Id);
        Assert.False(await member.Reset.TryResetAsync(preview, "reset"));
        var pending = await member.AwardRequests.CreateAsync(new(preset.Id, 1, null));
        Assert.True(await member.Reset.TryResetAsync((await queries.GetMyResetPreviewAsync())!, "reset"));
        Assert.Null(await queries.GetMyResetPreviewAsync());
        await using var db = Factory.CreateDbContext();
        Assert.Equal(other.Id, (await db.BulletinClaims.SingleAsync()).Id);
        Assert.Empty(await db.DkpAwardRequests.ToListAsync());
        Assert.Empty(await db.DkpEvents.ToListAsync());
        Assert.NotNull((await db.DiscordNotificationOutbox.SingleAsync(x => x.RequestId == pending.Id)).DeleteRequestedAtUtc);
        Assert.NotNull((await db.DiscordNotificationOutbox.SingleAsync(x => x.RequestId == claim.Id)).DeleteRequestedAtUtc);
        Assert.Null((await db.DiscordNotificationOutbox.SingleAsync(x => x.RequestId == other.Id)).DeleteRequestedAtUtc);
        var post = await db.DiscordNotificationOutbox.SingleAsync(x => x.RequestId == item.Id);
        using var payload = System.Text.Json.JsonDocument.Parse(post.Payload);
        Assert.Equal(2, payload.RootElement.GetProperty("RemainingQuantity").GetInt32());
        Assert.Equal(1, payload.RootElement.GetProperty("PendingQuantity").GetInt32());
        await member.Bulletins.ClaimAsync(new(item.Id, 1, null));
        await member.AwardRequests.CreateAsync(new(preset.Id, 1, null));
    }

    [Fact]
    public async Task Reset_releases_approved_claims_without_reopening_manually_closed_items()
    {
        var member = As("member");
        var admin = As("officer");
        var full = await admin.Bulletins.CreateItemAsync(new("Run", "Guild run", 5, 1, true, null));
        var closed = await admin.Bulletins.CreateItemAsync(new("Closed", "Guild run", 5, 1, true, null));
        foreach (var item in new[] { full, closed })
        {
            var claim = await member.Bulletins.ClaimAsync(new(item.Id, 1, null));
            await admin.Bulletins.ApproveClaimAsync(claim.Id, new(null));
        }
        await admin.Bulletins.SetItemActiveAsync(closed.Id, false);
        await member.Shop.PurchaseAsync(new(SoftReserveId, 1));
        var preview = (await new DkpQueries(member.Queries).GetMyResetPreviewAsync())!;
        Assert.Equal(0, preview.Balance);
        Assert.True(await member.Reset.TryResetAsync(preview, "reset"));
        var board = new BulletinQueries(member.Queries, new FixedTime());
        Assert.Empty(await board.GetMyClaimsAsync());
        Assert.Equal(full.Id, Assert.Single(await board.GetAvailableItemsAsync()).Id);
        await member.Bulletins.ClaimAsync(new(full.Id, 1, null));
    }

    [Fact]
    public async Task Reset_carries_only_unserved_penalties_forward_without_restoring_old_purchases()
    {
        var member = As("member");
        var admin = As("officer");
        var penalties = new LootReserveModifierCommandService(admin.Context, admin.Ledger, new FixedTime());
        var consumption = new LootReserveConsumptionCommandService(admin.Context, admin.Ledger, new FixedTime());
        var penaltyQueries = new LootReserveModifierQueries(admin.Queries);
        var queries = new DkpQueries(member.Queries);
        await FundAsync(Member.Id);
        await member.Shop.PurchaseAsync(new(SoftReserveId, 1));
        await member.Shop.PurchaseAsync(new(BonusId(10), 1));
        var soft = Assert.Single(await penalties.GrantAsync([Member.Id],
            new(Facade.Contracts.LootReserveModifierKind.SoftReserve, 1, 3, "Missed raid")));
        var bonus = Assert.Single(await penalties.GrantAsync([Member.Id],
            new(Facade.Contracts.LootReserveModifierKind.RollBonus, 5, 2, "Late")));
        await penalties.GrantAsync([Member.Id], new(Facade.Contracts.LootReserveModifierKind.SoftReserve, 1, 1, "Expired"));
        var revoked = Assert.Single(await penalties.GrantAsync([Member.Id],
            new(Facade.Contracts.LootReserveModifierKind.RollBonus, 5, 3, "Revoked")));
        await penalties.RevokeAsync(revoked.ModifierId);
        await consumption.ConsumeAsync([Member.Id]);
        var preview = (await queries.GetMyResetPreviewAsync())!;
        Assert.Equal(2, preview.ActiveModifiers);
        Assert.True(await member.Reset.TryResetAsync(preview, "reset"));
        Assert.Null(await queries.GetMyResetPreviewAsync());
        var remaining = await penaltyQueries.GetActiveAsync();
        Assert.Equal(2, remaining.Count);
        Assert.Contains(soft with { RemainingExports = 2 }, remaining);
        Assert.Contains(bonus with { RemainingExports = 1 }, remaining);
        await using var db = Factory.CreateDbContext();
        var events = await db.DkpEvents.OrderBy(x => x.Sequence).ToArrayAsync();
        Assert.Equal(2, events.Length);
        Assert.All(events, e => Assert.Equal(Officer.Id, e.ActorUserId));
        var replay = LedgerReplayState.Replay(events);
        Assert.Empty(replay.Purchases);
        Assert.Empty(replay.Activities);
        Assert.Equal(0, replay.Balance);
        await Assert.ThrowsAsync<InvalidOperationException>(() => consumption.RevertLatestAsync());
        await consumption.ConsumeAsync([Member.Id]);
        Assert.Contains(soft with { RemainingExports = 1 }, await penaltyQueries.GetActiveAsync());
        await penalties.RevokeAsync(bonus.ModifierId);
        Assert.Single(await penaltyQueries.GetActiveAsync());
    }

    [Fact]
    public async Task Failed_reset_rolls_back_all_deletes_and_restores_ledger_protection()
    {
        var member = As("member");
        var admin = As("officer");
        var item = await admin.Bulletins.CreateItemAsync(new("Run", "Guild run", 5, 3, true, null));
        await member.Bulletins.ClaimAsync(new(item.Id, 1, null));
        var achievement = await admin.Achievements.CreateAsync(new("first", "First", "First run", 10));
        var request = await member.AwardRequests.CreateAsync(new(null, 1, null, achievement.Id));
        await admin.AwardRequests.ApproveAsync(request.Id, new(null));
        var queries = new DkpQueries(member.Queries);
        var preview = await queries.GetMyResetPreviewAsync();
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => member.Session.ExecuteAsync([], async () =>
        {
            await new DkpResetRepository(member.Session).DeleteProgressAsync(Member, DateTime.UtcNow, default);
            Assert.False(await member.Session.Db.DkpEvents.AnyAsync());
            // Even in this transaction a subsequent ordinary delete must still be rejected.
            await member.Ledger.PostAsync(Member.Id, Officer.Id, Guid.NewGuid(), DateTime.UtcNow, new DkpPosted(1, "Test"), default);
            await member.Session.Db.SaveChangesAsync();
            return await member.Session.Db.DkpEvents.ExecuteDeleteAsync();
        }));
        Assert.Equal(preview, await queries.GetMyResetPreviewAsync());
        Assert.True(await member.Reset.TryResetAsync(preview!, "reset"));
    }

    [Fact]
    public async Task Player_summary_counts_awards_by_preset_id_and_sums_the_amounts_actually_posted()
    {
        var admin = As("officer");
        var member = As("member");
        var details = new PlayerDetailsQueries(As("other").Queries);
        var dungeon = await admin.Presets.CreateAsync(new("Dungeon", 5, "Completion", null));
        var raid = await admin.Presets.CreateAsync(new("Raid", 12, "Completion", null));
        await admin.Dkp.AddAsync(new(Member.Id, 100, "Completion"));
        await admin.Presets.ApplyAsync(Other.Id, dungeon.Id);
        Assert.Empty((await details.GetAsync(Member.Id))!.PresetSummary);

        await admin.Presets.ApplyAsync(Member.Id, dungeon.Id);
        await admin.Presets.UpdateAsync(dungeon.Id, new("Dungeon run", 10, "New reason", null));
        var request = await member.AwardRequests.CreateAsync(new(dungeon.Id, 2, null));
        await admin.AwardRequests.ApproveAsync(request.Id, new(null));
        await admin.Presets.SetActiveAsync(dungeon.Id, false);
        await admin.Presets.ApplyAsync(Member.Id, raid.Id);
        await member.AwardRequests.CreateAsync(new(raid.Id, 3, null));

        var player = await details.GetAsync(Member.Id);
        Assert.NotNull(player);
        Assert.Equal(137, player.DkpHistory.Balance.Amount);
        Assert.Equal(5, player.DkpHistory.Transactions.Count);
        Assert.Collection(player.PresetSummary,
            row => Assert.Equal(new DKP.Facade.Contracts.DkpPresetSummaryDto(dungeon.Id, "Dungeon run", 3, 25), row),
            row => Assert.Equal(new DKP.Facade.Contracts.DkpPresetSummaryDto(raid.Id, "Raid", 1, 12), row));

        var own = await new DkpQueries(member.Queries).GetMyHistoryOverviewAsync();
        Assert.Equal(player.PresetSummary, own.PresetSummary);
        Assert.Equal(player.DkpHistory.Balance, own.History.Balance);
        Assert.Equal(player.DkpHistory.Transactions, own.History.Transactions);
    }

    [Fact]
    public async Task All_views_use_same_balance_and_actual_event_ids()
    {
        var admin = As("officer");
        var member = As("member");
        var credit = await admin.Dkp.AddAsync(new(Member.Id, 100, "Credit"));
        await admin.Dkp.RemoveAsync(new(Member.Id, 20, "Debit"));
        var preset = await admin.Presets.CreateAsync(new("Attendance", 5, "Attended", 2));
        var award = await admin.Presets.ApplyAsync(Member.Id, preset.Id);
        var purchase = Assert.Single(await member.Shop.PurchaseAsync(new(SoftReserveId, 2)));
        await member.Shop.CancelAsync(purchase.Id);
        var own = await new DkpQueries(member.Queries).GetHistoryAsync();
        Assert.NotNull(own);
        Assert.Equal(85, own.Balance.Amount);
        Assert.Equal(5, own.Transactions.Count);
        Assert.Equal(85, own.Transactions.Sum(x => x.Amount));
        Assert.Contains(own.Transactions, x => x.Id == credit.Id);
        Assert.Equal(85, (await new AccountQueries(member.Queries).GetDashboardAsync())!.DkpBalance);
        Assert.Equal(85, (await new GuildMemberQueries(member.Queries).GetAllAsync()).Single(x => x.UserId == Member.Id).DkpBalance);
        Assert.Equal(85, (await new PlayerDetailsQueries(member.Queries).GetAsync(Member.Id))!.DkpHistory.Balance.Amount);
        Assert.Equal(own.Transactions, (await new DkpQueries(member.Queries).GetPlayerHistoryAsync(Member.Id))!.Transactions);
        await using var db = Factory.CreateDbContext();
        Assert.True(await db.DkpEvents.AnyAsync(x => x.Id == award.Id));
        var replay = LedgerReplayState.Replay(await db.DkpEvents.Where(x => x.UserId == Member.Id).ToArrayAsync());
        Assert.Single(replay.PresetUsage);
        Assert.Equal(1, replay.PresetUsage[preset.Id]);
    }

    [Fact]
    public async Task Bulk_deduplicates_users_and_shares_operation_not_event_id()
    {
        var result = await As("officer").Dkp.AddManyAsync(new([Member.Id, Other.Id, Member.Id], 7, "Bulk"));
        Assert.Equal(2, result.Count);
        Assert.Equal(7, await BalanceAsync(Member.Id));
        Assert.Equal(7, await BalanceAsync(Other.Id));
        await using var db = Factory.CreateDbContext();
        var events = await db.DkpEvents.ToArrayAsync();
        Assert.Single(events.Select(x => x.CorrelationId).Distinct());
        Assert.Equal(2, events.Select(x => x.Id).Distinct().Count());
        Assert.All(events, x => Assert.Contains(result, r => r.Id == x.Id));
    }

    [Fact]
    public async Task Invalid_bulk_has_no_partial_postings()
    {
        await Assert.ThrowsAsync<KeyNotFoundException>(() => As("officer").Dkp.AddManyAsync(new([Member.Id, Guid.NewGuid()], 9, "Invalid target")));
        Assert.Equal(0, await BalanceAsync(Member.Id));
        await As("officer").Blocks.BlockAsync(new(Other.Id, "test"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => As("officer").Dkp.AddManyAsync(new([Member.Id, Other.Id], 9, "Blocked target")));
        Assert.Contains(Other.DiscordName, error.Message);
        Assert.Equal(0, await BalanceAsync(Member.Id));
    }

    [Fact]
    public async Task Failure_after_first_post_rolls_back_and_same_service_can_be_reused()
    {
        var rig = As("officer");
        var fault = new FailSecondPost(rig.Ledger);
        var service = new DkpTransactionCommandService(rig.Context, fault, new FixedTime());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AddManyAsync(new([Member.Id, Other.Id], 3, "atomic")));
        Assert.Equal(0, await BalanceAsync(Member.Id));
        Assert.Equal(0, await BalanceAsync(Other.Id));
        await using (var db = Factory.CreateDbContext()) Assert.Equal(0, await db.DkpEvents.CountAsync());
        await service.AddAsync(new(Member.Id, 4, "retry as complete operation"));
        Assert.Equal(4, await BalanceAsync(Member.Id));
    }

    [Theory]
    [InlineData(0, "Reason")]
    [InlineData(-1, "Reason")]
    [InlineData(1, " ")]
    public async Task Invalid_manual_inputs_rejected(int amount, string reason)
        => await Assert.ThrowsAsync<ArgumentException>(() => As("officer").Dkp.AddAsync(new(Member.Id, amount, reason)));

    [Fact]
    public async Task Officer_can_make_negative_balance_and_reason_is_trimmed()
    {
        var entry = await As("officer").Dkp.RemoveAsync(new(Member.Id, 50, "  correction  "));
        Assert.Equal(-50, await BalanceAsync(Member.Id));
        Assert.Equal("correction", entry.Reason);
        await Assert.ThrowsAsync<ArgumentException>(() => As("officer").Dkp.AddAsync(new(Member.Id, 1, new string('x', 501))));
    }

    [Fact]
    public async Task Own_history_does_not_include_other_players_and_missing_player_is_null()
    {
        await FundAsync(Other.Id);
        var query = new DkpQueries(As("member").Queries);
        Assert.Empty((await query.GetHistoryAsync())!.Transactions);
        Assert.Equal(0, (await query.GetHistoryAsync())!.Balance.Amount);
        Assert.Single((await query.GetPlayerHistoryAsync(Other.Id))!.Transactions);
        Assert.Null(await query.GetPlayerHistoryAsync(Guid.NewGuid()));
        Assert.Null(await new PlayerDetailsQueries(As("member").Queries).GetAsync(Guid.NewGuid()));
    }

    private sealed class FailSecondPost(IEventLedgerRepository inner) : IEventLedgerRepository
    {
        private int calls;
        public Task<LedgerReplayState> GetStateAsync(Guid? id = null, CancellationToken ct = default) => inner.GetStateAsync(id, ct);
        public Task<IReadOnlyList<DkpEvent>> GetAllEventsAsync(CancellationToken ct = default) => inner.GetAllEventsAsync(ct);
        public Task<DkpEvent> PostAsync(Guid user, Guid actor, Guid operation, DateTime now, ILedgerPayload payload, CancellationToken ct = default)
        {
            if (++calls == 2) throw new InvalidOperationException("Injected mid-operation failure");
            return inner.PostAsync(user, actor, operation, now, payload, ct);
        }
    }
}
