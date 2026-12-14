using System.Text.Json;
using DKP.Domain;
using DKP.Infrastructure.Persistence;
using DKP.Infrastructure.Queries;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace DKP.UnitTest;

public sealed class DiscordForumSectionTests : DatabaseTest
{
    private const string GuildId = "123456789";

    [Fact]
    public async Task Saves_queue_an_edit_only_for_a_registered_post_and_a_capable_bot()
    {
        var commands = CommandsAs("officer");
        var savedDraft = await commands.UpdateContentAsync("shop", new("Initial draft"));

        Assert.Null(savedDraft.ThreadId);
        await using (var db = Factory.CreateDbContext())
            Assert.False(await db.DiscordNotificationOutbox.AnyAsync());

        var registered = await commands.RegisterAsync(new(GuildId, "shop", 10, 20, 20));
        var saved = await commands.UpdateContentAsync("shop", new("Revised opening post"));

        var queries = new BotNotificationQueries(Factory);
        Assert.Empty(await queries.ClaimPendingAsync());
        var edit = Assert.Single(await queries.ClaimPendingAsync(target: "dm", includeForumEdits: true));

        Assert.Equal(DiscordNotificationOutbox.ForumInitialMessageEdit, edit.NotificationType);
        Assert.Equal("update", edit.Action);
        Assert.Equal(registered.Id, JsonSerializer.Deserialize<Guid>(edit.Payload));
        Assert.Equal(registered.ThreadId, saved.ThreadId);
        Assert.Equal(registered.InitialMessageId, saved.InitialMessageId);
        Assert.Equal("Revised opening post", saved.InitialMessageContent);
    }

    [Fact]
    public async Task Failed_validation_leaves_the_saved_text_and_queue_unchanged()
    {
        var commands = CommandsAs("officer");
        var registered = await commands.RegisterAsync(new(GuildId, "shop", 10, 20, 20));

        await Assert.ThrowsAsync<ArgumentException>(() => commands.UpdateContentAsync("shop", new(new string('x', 2001))));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => CommandsAs("member").UpdateContentAsync("shop", new("Member edit")));

        await using var db = Factory.CreateDbContext();
        var section = await db.DiscordForumSections.SingleAsync();
        Assert.Equal(registered.InitialMessageContent, section.InitialMessageContent);
        Assert.False(await db.DiscordNotificationOutbox.AnyAsync());
    }

    private DiscordForumSectionCommands CommandsAs(string discordId)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Discord:GuildId"] = GuildId
        }).Build();
        return new(Factory, new TestIdentity(discordId), configuration, new FixedTime());
    }
}
