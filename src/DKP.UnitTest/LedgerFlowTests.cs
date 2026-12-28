using DKP.Application.DkpTransactions;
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
    public async Task Member_reset_posts_one_debit_for_self_and_preserves_history_purchases_and_preset_usage()
    {
        var member = As("member");
        var admin = As("officer");
        await FundAsync(Member.Id, 80);
        await FundAsync(Other.Id, 30);
        var preset = await admin.Presets.CreateAsync(new("Dungeon", 5, "Completion", 1));
        await admin.Presets.ApplyAsync(Member.Id, preset.Id);
        var purchase = Assert.Single(await member.Shop.PurchaseAsync(new(SoftReserveId, 1)));
        var queries = new DkpQueries(member.Queries);
        var before = await queries.GetMyHistoryOverviewAsync();

        var results = await Task.WhenAll(member.Dkp.TryResetMyBalanceAsync(75, "reset"),
            As("member").Dkp.TryResetMyBalanceAsync(75, "reset"));
        Assert.Single(results, success => success);

        var after = await queries.GetMyHistoryOverviewAsync();
        Assert.Equal(0, after.History.Balance.Amount);
        Assert.Equal(30, await BalanceAsync(Other.Id));
        Assert.Equal(before.PresetSummary, after.PresetSummary);
        Assert.Equal(purchase.Id, Assert.Single(await new ShopQueries(member.Queries).GetPurchasesAsync()).Id);
        Assert.All(before.History.Transactions, entry => Assert.Contains(entry, after.History.Transactions));
        var debit = Assert.Single(after.History.Transactions.Except(before.History.Transactions));
        Assert.Equal(-75, debit.Amount);
        Assert.Equal(Member.DiscordName, debit.CreatedByDiscordName);
        Assert.Equal("DKP balance reset by member", debit.Reason);
    }

    [Fact]
    public async Task Reset_requires_exact_confirmation_and_current_positive_balance()
    {
        var member = As("member");
        Assert.False(await member.Dkp.TryResetMyBalanceAsync(0, "reset"));
        await As("officer").Dkp.RemoveAsync(new(Member.Id, 10, "Correction"));
        Assert.False(await member.Dkp.TryResetMyBalanceAsync(-10, "reset"));
        await FundAsync(Member.Id, 50);
        foreach (var invalid in new[] { "", "RESET", "reset ", "res" })
            await Assert.ThrowsAsync<ArgumentException>(() => member.Dkp.TryResetMyBalanceAsync(40, invalid));
        await FundAsync(Member.Id, 5);
        Assert.False(await member.Dkp.TryResetMyBalanceAsync(40, "reset"));
        Assert.Equal(45, await BalanceAsync(Member.Id));
        await using var db = Factory.CreateDbContext();
        Assert.Equal(3, await db.DkpEvents.CountAsync());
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
        Assert.Equal(1, replay.PresetUsage.Count);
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
