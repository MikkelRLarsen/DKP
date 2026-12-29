using DKP.Domain;
using DKP.Infrastructure.Queries;
using Xunit;

namespace DKP.UnitTest;

public sealed class ShopNotificationTests : DatabaseTest
{
    [Fact]
    public async Task Disabling_a_published_item_supersedes_a_pending_shop_post_edit()
    {
        var now = DateTime.UtcNow.AddMinutes(-1);
        const ulong messageId = 123;
        var published = new DiscordNotificationOutbox("ShopItem", "{}", now, Guid.NewGuid());
        published.MarkSent(now, messageId);
        published.QueueUpdate("{}", now);
        published.RequestDeletion(now);
        var unpublished = new DiscordNotificationOutbox("ShopItem", "{}", now, Guid.NewGuid());
        unpublished.RequestDeletion(now);
        await using (var db = Factory.CreateDbContext())
        {
            db.DiscordNotificationOutbox.AddRange(published, unpublished);
            await db.SaveChangesAsync();
        }

        var work = Assert.Single(await new BotNotificationQueries(Factory).ClaimPendingAsync(target: "channel"));
        Assert.Equal(published.Id, work.Id);
        Assert.Equal("delete", work.Action);
        Assert.Equal(messageId, work.DiscordMessageId);
    }
}
