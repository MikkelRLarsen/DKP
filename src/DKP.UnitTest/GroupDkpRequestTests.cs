using System.Text.Json;
using DKP.Application.DkpAwardRequests;
using DKP.DiscordBot;
using DKP.Domain;
using DKP.Infrastructure.Persistence;
using DKP.Infrastructure.Queries;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace DKP.UnitTest;

public sealed class GroupDkpRequestTests : DatabaseTest
{
    private BotDkpRequestCommandService Bot()
    {
        var rig = As("member");
        return new(rig.Users, new DkpAwardRequestRepository(rig.Session), new PresetRepository(rig.Session),
            rig.Ledger, new NotificationOutboxRepository(rig.Session), rig.Session, new FixedTime());
    }

    [Fact]
    public async Task One_officer_message_single_decision_separate_events_and_balances()
    {
        var admin = As("officer");
        var preset = await admin.Presets.CreateAsync(new("Raid", 10, "Attendance", 3));
        await FundAsync(Member.Id, 5);
        var created = await Bot().CreateAsync("member", preset.Id, 2, ["other", "member", "other"], " two runs ");
        Assert.Equal(2, created.Count);
        var group = created[0].RequestGroupId!.Value;
        Assert.All(created, r => Assert.Equal(group, r.RequestGroupId));
        Assert.Equal(1, Assert.Single((await new BotDkpPresetQueries(Factory).GetAvailableSourcesAsync("other"))!).Remaining);
        await using var db = Factory.CreateDbContext();
        var post = await db.DiscordNotificationOutbox.SingleAsync(x => x.NotificationType == "DkpAwardRequestCreated");
        Assert.Equal(group, post.RequestId);
        using var payload = JsonDocument.Parse(post.Payload);
        Assert.Equal(group, payload.RootElement.GetProperty("RequestId").GetGuid());
        var text = DiscordBotWorker.FormatGroupRequest(payload.RootElement, null);
        Assert.Contains("Member Discord, Other Discord", text);
        Assert.Contains("40 DKP", text);
        Assert.Contains("two runs", text);
        post.MarkSent(DateTime.UtcNow, 123);
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => admin.AwardRequests.ApproveAsync("member", group, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => admin.AwardRequests.ApproveAsync(created[0].Id, new(null)));
        async Task<bool> Review()
        {
            try { return await As("officer").AwardRequests.ApproveAsync("officer", group, null); }
            catch (InvalidOperationException) { return false; }
        }
        Assert.Single(await Task.WhenAll(Review(), Review()), x => x);
        Assert.Equal(25, await BalanceAsync(Member.Id));
        Assert.Equal(20, await BalanceAsync(Other.Id));
        var approved = await db.DkpAwardRequests.ToListAsync();
        Assert.All(approved, r => Assert.Equal(DkpAwardRequestStatus.Approved, r.Status));
        var ids = approved.SelectMany(r => r.DkpEventIds).ToArray();
        var events = await db.DkpEvents.Where(e => ids.Contains(e.Id)).ToListAsync();
        Assert.Equal(4, events.Count);
        Assert.Single(events.Select(e => e.CorrelationId).Distinct());
        Assert.All(events, e => Assert.Equal(Officer.Id, e.ActorUserId));
        var queue = new BotNotificationQueries(Factory);
        var messages = await queue.ClaimPendingAsync(target: "dm");
        Assert.Equal(2, messages.Count);
        var balances = messages.ToDictionary(m => m.RecipientDiscordUserId!,
            m => JsonSerializer.Deserialize<JsonElement>(m.Payload).GetProperty("NewBalance").GetInt32());
        Assert.Equal(25, balances["member"]);
        Assert.Equal(20, balances["other"]);
        Assert.Contains(await queue.ClaimPendingAsync(target: "channel"), m => m.DiscordMessageId == 123 && m.Action == "delete");
    }

    [Fact]
    public async Task Invalid_participant_or_limit_blocks_whole_group_and_denial_respects_private_preferences()
    {
        var admin = As("officer");
        var preset = await admin.Presets.CreateAsync(new("Raid", 10, "Attendance", 2));
        await Assert.ThrowsAsync<ArgumentException>(() => Bot().CreateAsync("member", preset.Id, 1, ["other", "unknown"], null));
        await using var db = Factory.CreateDbContext();
        Assert.Empty(await db.DkpAwardRequests.ToListAsync());
        var created = await Bot().CreateAsync("member", preset.Id, 2, ["other"], null);
        var group = created[0].RequestGroupId!.Value;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Bot().CreateAsync("officer", preset.Id, 1, ["member"], null));
        var last = created.MaxBy(x => x.UserId)!.UserId;
        await admin.Presets.ApplyAsync(last, preset.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => admin.AwardRequests.ApproveAsync(group, new(null)));
        Assert.Equal(2, await db.DkpAwardRequests.CountAsync(x => x.Status == DkpAwardRequestStatus.Pending));
        Assert.Equal(1, await db.DkpEvents.CountAsync());
        Assert.False(await db.DiscordNotificationOutbox.AnyAsync(n => n.NotificationType == "DkpAwardRequestReviewed"));
        (await db.Users.SingleAsync(u => u.Id == Other.Id)).SetReviewNotificationsEnabled(false);
        await db.SaveChangesAsync();
        await admin.AwardRequests.RejectAsync(group, new("Already posted"));
        Assert.Equal(2, await db.DkpAwardRequests.CountAsync(x => x.Status == DkpAwardRequestStatus.Rejected));
        var dm = Assert.Single(await new BotNotificationQueries(Factory).ClaimPendingAsync(target: "dm"));
        Assert.Equal("member", dm.RecipientDiscordUserId);
        Assert.Contains("Already posted", dm.Payload);
        Assert.Equal(1, await db.DkpEvents.CountAsync());
    }

    [Fact]
    public async Task A_new_block_prevents_awards_but_officers_can_still_close_the_group()
    {
        var admin = As("officer");
        var preset = await admin.Presets.CreateAsync(new("Raid", 10, "Attendance", null));
        var group = (await Bot().CreateAsync("member", preset.Id, 1, ["other"], null))[0].RequestGroupId!.Value;
        await using var db = Factory.CreateDbContext();
        (await db.Users.SingleAsync(u => u.Id == Other.Id)).Block(Officer.Id, null, DateTime.UtcNow);
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => Bot().CreateAsync("member", preset.Id, 1, ["other"], null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => admin.AwardRequests.ApproveAsync(group, new(null)));
        await admin.AwardRequests.RejectAsync(group, new(null));
        Assert.Equal(2, await db.DkpAwardRequests.CountAsync(x => x.Status == DkpAwardRequestStatus.Rejected));
        Assert.False(await db.DkpEvents.AnyAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Reset_or_cancel_updates_the_same_post_and_only_removes_own_participation(bool reset)
    {
        var admin = As("officer");
        var preset = await admin.Presets.CreateAsync(new("Raid", 10, "Attendance", null));
        var rows = await Bot().CreateAsync("member", preset.Id, 1, ["other"], null);
        var group = rows[0].RequestGroupId!.Value;
        await using var db = Factory.CreateDbContext();
        var post = await db.DiscordNotificationOutbox.SingleAsync(x => x.RequestId == group);
        post.MarkSent(DateTime.UtcNow, 123);
        await db.SaveChangesAsync();
        var member = As("member");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Bot().CancelAsync("member", rows[1].Id));
        if (reset)
        {
            var preview = await new DkpQueries(member.Queries).GetMyResetPreviewAsync();
            Assert.True(await member.Reset.TryResetAsync(preview!, "reset"));
        }
        else await member.AwardRequests.CancelAsync(rows[0].Id);
        await db.Entry(post).ReloadAsync();
        Assert.Equal(123UL, post.DiscordMessageId);
        Assert.Null(post.SentAtUtc);
        using var payload = JsonDocument.Parse(post.Payload);
        Assert.Equal(rows[1].Id, Assert.Single(payload.RootElement.GetProperty("Participants").EnumerateArray()).GetProperty("RequestId").GetGuid());
        if (reset)
        {
            await admin.AwardRequests.ApproveAsync(group, new(null));
            Assert.Equal(10, await BalanceAsync(Other.Id));
            Assert.Equal(0, await BalanceAsync(Member.Id));
        }
        else
        {
            await Bot().CancelAsync("other", rows[1].Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() => admin.AwardRequests.ApproveAsync(group, new(null)));
        }
        var updates = await new BotNotificationQueries(Factory).ClaimPendingAsync(target: "channel");
        Assert.Contains(updates, x => x.Id == post.Id && x.Action == "delete");
    }
}
