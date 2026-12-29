using Discord;
using Discord.Interactions;
using Discord.WebSocket;

namespace DKP.DiscordBot.modules;

[Group("bulletin", "View and claim Bulletin Board items")]
public sealed class BulletinModule(DkpApiClient api, ILogger<BulletinModule> logger) : InteractionModuleBase<SocketInteractionContext>
{
    [SlashCommand("claim", "Claim a Bulletin Board item", runMode: RunMode.Async)]
    public async Task ClaimAsync(
        [Summary("item", "Select a Bulletin Board item")]
        [Autocomplete<BulletinItemAutocompleteHandler>] string itemId,
        [Summary("quantity", "How many quantities to claim")] int quantity = 1)
    {
        await DeferAsync(ephemeral: true);
        if (!Guid.TryParse(itemId, out var id))
        {
            await ModifyOriginalResponseAsync(p => p.Content = "Select a Bulletin Board item from the dropdown.");
            return;
        }

        try
        {
            var claim = await api.ClaimBulletinAsync(Context.User.Id.ToString(), id, quantity, CancellationToken.None);
            await ModifyOriginalResponseAsync(p => p.Content = claim is null
                ? "The claim could not be created. The item may be expired, full or already claimed."
                : $"Claim submitted for **{claim.BulletinTitle}** (quantity {claim.Quantity}). An Officer must approve it.");
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Bulletin slash-command claim failed for item {ItemId}.", id);
            await ModifyOriginalResponseAsync(p => p.Content = "The claim could not be completed. Please try again.");
        }
    }

    [SlashCommand("approve", "Approve a pending Bulletin Board claim", runMode: RunMode.Async)]
    public async Task ApproveAsync(
        [Summary("claim", "Select a pending Bulletin claim")]
        [Autocomplete<BulletinClaimAutocompleteHandler>] string claimId)
    {
        await DeferAsync(ephemeral: true);
        if (!Guid.TryParse(claimId, out var id))
        {
            await ModifyOriginalResponseAsync(p => p.Content = "Select a pending Bulletin claim from the dropdown.");
            return;
        }

        try
        {
            var approved = await api.ApproveBulletinClaimAsync(Context.User.Id.ToString(), id, CancellationToken.None);
            await ModifyOriginalResponseAsync(p => p.Content = approved
                ? "Bulletin claim approved."
                : "The claim could not be approved. It may already be processed or you may not be an Officer.");
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Bulletin approve command failed for claim {ClaimId}.", id);
            await ModifyOriginalResponseAsync(p => p.Content = "The claim could not be approved. Please try again.");
        }
    }

    [ComponentInteraction("bulletin:approve:*", true, RunMode.Async)]
    public Task LegacyApproveButtonAsync(string claimId) => ReviewButtonAsync(claimId);

    [ComponentInteraction("bulletin:review:*", true, RunMode.Async)]
    public Task ReviewButtonAsync(string claimId)
        => ActionForms.OpenAsync(Context.Interaction, api, ActionForms.ClaimReview, claimId);

    [ComponentInteraction("bulletin:claim:*", true, RunMode.Async)]
    public Task ClaimButtonAsync(string itemId)
        => ActionForms.OpenAsync(Context.Interaction, api, ActionForms.Bulletin, itemId);
}