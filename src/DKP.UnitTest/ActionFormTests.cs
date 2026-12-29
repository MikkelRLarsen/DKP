using System.Text.Json;
using Discord;
using DKP.DiscordBot;
using DKP.DiscordBot.modules;
using DKP.Infrastructure.Queries;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using Xunit;
using Stub = DKP.UnitTest.DkpRequestModalTests.Stub;

namespace DKP.UnitTest;

public sealed class BotHelpTests
{
    [Fact]
    public void Help_with_popup_instructions_fits_one_discord_message()
    {
        Assert.Contains("optional comments", HelpModule.HelpMessage);
        Assert.InRange(HelpModule.HelpMessage.Length, 1, 2000);
    }
}

public sealed partial class HostSmokeTests
{
    private static DkpApiClient BotClient(HttpClient client)
        => new(client, new DiscordBotSettings("", 1, 2, client.BaseAddress!, "test-bot-secret", null, null, "forum", null, null, null, null, null),
            NullLogger<DkpApiClient>.Instance);

    private static IModalInteractionData Input(Modal form, string? choice, string? comment)
    {
        var components = new List<IComponentInteractionData>();
        if (choice != null)
            components.Add(Stub.Of<IComponentInteractionData>(new
            {
                CustomId = choice is "approve" or "deny" ? "decision" : "quantity", Values = new[] { choice }
            }));
        if (comment != null) components.Add(Stub.Of<IComponentInteractionData>(new { CustomId = "comment", Value = comment }));
        return Stub.Of<IModalInteractionData>(new { form.CustomId, Components = components });
    }

    private static SelectMenuComponent Menu(Modal form)
        => Assert.Single(form.Component.Components.OfType<LabelComponent>().Select(x => x.Component).OfType<SelectMenuComponent>());

    [Fact]
    public async Task Shop_form_limits_quantity_saves_comment_and_rejects_stale_submissions()
    {
        await FundAsync(Member.Id);
        await using var host = new SmokeHost(ConnectionString);
        using var http = host.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var api = BotClient(http);
        async Task<Modal?> Load() => (await ActionForms.LoadAsync(api, "member", ActionForms.Shop, SoftReserveId, default)).Form;
        var form = (await Load())!;
        Assert.Equal(new[] { "1", "2" }, Menu(form).Options.Select(x => x.Value));
        Assert.Contains("20 DKP", Menu(form).Options.Last().Label);
        Assert.Contains("Purchased", await ActionForms.SubmitAsync(Input(form, "1", " Raid night "), "member", api));
        Assert.Single(Menu((await Load())!).Options);
        Assert.DoesNotContain("Purchased", await ActionForms.SubmitAsync(Input(form, "2", null), "member", api));
        var purchase = Assert.Single(await new ShopQueries(As("member").Queries).GetPurchasesAsync());
        Assert.Equal("Raid night", purchase.Comment);
        Assert.Equal(purchase.Comment, Assert.Single(await new ShopQueries(As("officer").Queries).GetAllPurchasesAsync()).Comment);
        Assert.Contains("Purchased", await ActionForms.SubmitAsync(Input(form, "1", null), "member", api));
        Assert.Null(await Load());
        Assert.Equal(80, await BalanceAsync(Member.Id));
    }

    [Theory]
    [InlineData(true, "approve")]
    [InlineData(true, "deny")]
    [InlineData(false, "approve")]
    [InlineData(false, "deny")]
    public async Task Member_and_officer_forms_preserve_comments_and_notify_once(bool bulletin, string decision)
    {
        var admin = As("officer");
        var id = bulletin
            ? (await admin.Bulletins.CreateItemAsync(new("Run", "Raid", 10, 4, false, null))).Id
            : (await admin.Achievements.CreateAsync(new("run", "Run", "Raid", 10))).Id;
        await using var host = new SmokeHost(ConnectionString);
        using var http = host.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var api = BotClient(http);
        var form = (await ActionForms.LoadAsync(api, "member", bulletin ? ActionForms.Bulletin : ActionForms.Achievement, id, default)).Form!;
        if (bulletin) Assert.Equal(4, Menu(form).Options.Count);
        else Assert.Single(form.Component.Components.OfType<LabelComponent>());
        Assert.Contains("Awaiting Officer", await ActionForms.SubmitAsync(Input(form, bulletin ? "2" : null, "two runs"), "member", api));
        await using var db = Factory.CreateDbContext();
        var post = await db.DiscordNotificationOutbox.SingleAsync(x => x.NotificationType == (bulletin ? "BulletinClaimCreated" : "DkpAwardRequestCreated"));
        Assert.Contains("two runs", post.Payload);
        var kind = bulletin ? ActionForms.ClaimReview : ActionForms.AwardReview;
        Assert.Null((await ActionForms.LoadAsync(api, "member", kind, post.RequestId!.Value, default)).Form);
        var review = (await ActionForms.LoadAsync(api, "officer", kind, post.RequestId.Value, default)).Form!;
        Assert.Equal(new[] { "approve", "deny" }, Menu(review).Options.Select(x => x.Value));
        Assert.DoesNotContain(Menu(review).Options, o => o.IsDefault == true);
        Assert.Contains("Choose", await ActionForms.SubmitAsync(Input(review, null, null), "officer", api));
        var input = Input(review, decision, "Reviewed");
        Assert.Contains("Unable", await ActionForms.SubmitAsync(input, "member", api));
        Assert.Equal(decision == "approve" ? "Approved." : "Denied.", await ActionForms.SubmitAsync(input, "officer", api));
        Assert.Contains("Unable", await ActionForms.SubmitAsync(input, "officer", api));
        var notification = Assert.Single(await new BotNotificationQueries(Factory).ClaimPendingAsync(target: "dm"));
        var payload = JsonSerializer.Deserialize<JsonElement>(notification.Payload);
        Assert.Equal("Reviewed", payload.GetProperty("ReviewComment").GetString());
        var message = DiscordBotWorker.FormatPrivateNotification(notification.Payload);
        Assert.Contains("Comment: Reviewed", message);
        Assert.Equal(decision == "approve", message.Contains("New balance:"));
        Assert.Equal(decision == "approve" ? "approved" : "rejected", payload.GetProperty("Action").GetString());
        Assert.Equal("member", notification.RecipientDiscordUserId);
        Assert.Equal(decision == "approve" ? (bulletin ? 20 : 10) : 0, await BalanceAsync(Member.Id));
        await db.Entry(post).ReloadAsync();
        Assert.NotNull(post.DeleteRequestedAtUtc);
    }

    [Theory]
    [InlineData("approve")]
    [InlineData("deny")]
    public async Task Group_review_shares_one_decision_and_sends_each_member_the_comment(string decision)
    {
        var preset = await As("officer").Presets.CreateAsync(new("Run", 10, "Raid", 3));
        await using var host = new SmokeHost(ConnectionString);
        using var http = host.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var api = BotClient(http);
        var result = await api.RequestDkpAsync("member", preset.Id, 2, ["other"], "two runs", default);
        var group = result.Requests!.First().RequestGroupId!.Value;
        var review = (await ActionForms.LoadAsync(api, "officer", ActionForms.AwardReview, group, default)).Form!;
        var reply = await ActionForms.SubmitAsync(Input(review, decision, "Group feedback"), "officer", api);
        Assert.Equal(decision == "approve" ? "Approved." : "Denied.", reply);
        var messages = await new BotNotificationQueries(Factory).ClaimPendingAsync(target: "dm");
        Assert.Equal(new[] { "member", "other" }, messages.Select(x => x.RecipientDiscordUserId).Order());
        Assert.All(messages, dm => Assert.Contains("Comment: Group feedback", DiscordBotWorker.FormatPrivateNotification(dm.Payload)));
    }

    [Fact]
    public async Task Unique_bulletin_is_one_only_and_website_denial_sends_comment()
    {
        var admin = As("officer");
        var item = await admin.Bulletins.CreateItemAsync(new("Run", "Raid", 10, 50, true, null));
        await using var host = new SmokeHost(ConnectionString);
        using var http = host.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var api = BotClient(http);
        async Task<Modal?> Load() => (await ActionForms.LoadAsync(api, "member", ActionForms.Bulletin, item.Id, default)).Form;
        var form = (await Load())!;
        Assert.Single(Menu(form).Options);
        Assert.Null(await api.ClaimBulletinAsync("member", item.Id, 2, default));
        var claim = await api.ClaimBulletinAsync("member", item.Id, 1, default);
        Assert.Null(await Load());
        await admin.Bulletins.RejectClaimAsync(claim!.Id, new("Try again"));
        Assert.Contains("Try again", Assert.Single(await new BotNotificationQueries(Factory).ClaimPendingAsync(target: "dm")).Payload);
        Assert.NotNull(await Load());
    }
}
