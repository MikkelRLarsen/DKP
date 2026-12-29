using Discord;

namespace DKP.DiscordBot.modules;

internal sealed class ActionForms
{
    internal const string Achievement = "achievement", Bulletin = "bulletin", Shop = "shop",
        AwardReview = "award-review", ClaimReview = "claim-review";
    private const string Prefix = "dkp-form:";
    private readonly Dictionary<ulong, DateTime> received = [];

    internal static bool Handles(string id) => id.StartsWith(Prefix, StringComparison.Ordinal)
        || id.StartsWith(DkpRequestModal.Prefix, StringComparison.Ordinal);

    internal static async Task OpenAsync(IDiscordInteraction interaction, DkpApiClient api, string kind, string key)
    {
        if (!Guid.TryParse(key, out var id))
        {
            await interaction.RespondAsync("Invalid post. Please reopen the latest post.", ephemeral: true);
            return;
        }
        // Opening a modal must be the initial response.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1.7));
        Modal? form = null;
        var error = "Unable to load this form. Please try again.";
        try
        {
            (form, error) = await LoadAsync(api, interaction.User.Id.ToString(), kind, id, timeout.Token);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
        if (form is null) await interaction.RespondAsync(error, ephemeral: true);
        else await interaction.RespondWithModalAsync(form);
    }

    internal static async Task<(Modal? Form, string Error)> LoadAsync(DkpApiClient api, string user, string kind, Guid id, CancellationToken ct)
    {
        var builder = new ModalBuilder().WithCustomId($"{Prefix}{kind}:{id:D}");
        var reviewing = kind is AwardReview or ClaimReview;
        switch (kind)
        {
            case Achievement:
                var overview = await api.GetAchievementsAsync(user, ct);
                var achievement = overview?.Definitions.FirstOrDefault(x => x.Id == id && x.IsActive);
                if (achievement is null) return (null, "This achievement is unavailable. Check your account and try again.");
                if (overview!.UserAchievements.Any(a => a.AchievementId == id && a.IsActive))
                    return (null, "You already have this achievement.");
                if (overview.Requests.Any(r => r.AchievementId == id && r.IsPending))
                    return (null, "You already have a pending request for this achievement.");
                builder.WithTitle("Request Achievement").AddTextDisplay($"**{achievement.Name}**\nReward: **{achievement.DkpAmount} DKP**");
                break;
            case Bulletin:
                var task = (await api.GetBulletinItemsAsync(user, ct))?.FirstOrDefault(x => x.Id == id);
                if (task is null || task.RemainingQuantity <= 0) return (null, "This item is unavailable or already claimed.");
                builder.WithTitle("Claim Bulletin Item").AddTextDisplay($"**{task.Title}**\nReward: **{task.DkpAmount} DKP each**\n" +
                    (task.UniquePerUser ? "Only once per player" : $"Available: {task.RemainingQuantity}"));
                AddQuantity(builder, task.UniquePerUser ? 1 : task.RemainingQuantity, task.DkpAmount);
                break;
            case Shop:
                var item = (await api.GetShopAvailabilityAsync(user, ct))?.FirstOrDefault(x => x.ShopItemId == id);
                if (item is null || !item.IsAvailable || item.RemainingQuantity <= 0)
                    return (null, "This item is unavailable. Check your purchase limits and achievement requirements.");
                var left = item.RemainingQuantity == int.MaxValue ? "Unlimited" : item.RemainingQuantity.ToString();
                builder.WithTitle("Buy Shop Item").AddTextDisplay($"**{item.Name}**\nPrice: **{item.Price} DKP each**\nRemaining: {left}\nSubmitting completes the purchase.");
                AddQuantity(builder, item.RemainingQuantity, item.Price);
                break;
            case AwardReview:
                var rows = (await api.GetPendingAwardRequestsAsync(user, ct))?.Where(x => (x.RequestGroupId ?? x.Id) == id).ToArray();
                if (rows is not { Length: > 0 }) return (null, ReviewError);
                var first = rows[0];
                builder.WithTitle(first.AchievementId.HasValue ? "Review Achievement" : "Review DKP Request");
                AddReview(builder, first.PresetName, rows.Select(x => x.DiscordName).ToArray(), first.Quantity, first.Amount, first.Comment);
                break;
            case ClaimReview:
                var claim = (await api.GetPendingBulletinClaimsAsync(user, ct))?.FirstOrDefault(x => x.Id == id);
                if (claim is null) return (null, ReviewError);
                builder.WithTitle("Review Bulletin Claim");
                AddReview(builder, claim.BulletinTitle, [claim.DiscordName], claim.Quantity, claim.DkpAmount, claim.Comment);
                break;
            default: return (null, "Invalid form.");
        }
        builder.AddTextInput(reviewing ? "Comment to member(s)" : kind == Shop ? "Purchase comment" : "Comment for the Officer",
            "comment", TextInputStyle.Paragraph, maxLength: 500, required: false);
        return (builder.Build(), "");
    }

    private const string ReviewError = "An active Officer account and a pending request are required.";

    private static void AddQuantity(ModalBuilder builder, int remaining, int price)
    {
        var menu = new SelectMenuBuilder().WithCustomId("quantity").WithRequired(true).WithMinValues(1).WithMaxValues(1);
        for (var n = 1; n <= Math.Min(remaining, 25); n++)
            menu.AddOption($"{n} — {(long)n * price} DKP", n.ToString(), isDefault: n == 1);
        builder.AddSelectMenu("Quantity", menu);
    }

    private static void AddReview(ModalBuilder builder, string source, string[] names, int quantity, int? amount, string? comment)
    {
        var text = $"**{source}**\nPlayers ({names.Length}): {string.Join(", ", names)}\nQuantity per player: {quantity}";
        if (amount.HasValue) text += $"\nTotal: **{(long)amount * quantity * names.Length} DKP**";
        if (!string.IsNullOrWhiteSpace(comment)) text += $"\nMember comment: {comment}";
        builder.AddTextDisplay(text).AddSelectMenu("Decision", new SelectMenuBuilder().WithCustomId("decision")
            .WithRequired(true).WithMinValues(1).WithMaxValues(1).WithPlaceholder("Select a decision")
            .AddOption("Approve", "approve").AddOption("Deny", "deny"));
    }

    internal async Task HandleAsync(IModalInteraction modal, DkpApiClient api, ILogger logger)
    {
        // Ignore redelivery of the same interaction, while allowing intentional repeat purchases.
        lock (received)
        {
            var now = DateTime.UtcNow;
            foreach (var key in received.Where(p => p.Value <= now).Select(p => p.Key).ToArray()) received.Remove(key);
            if (!received.TryAdd(modal.Id, now.AddMinutes(15))) return;
        }
        if (modal.Data.CustomId.StartsWith(DkpRequestModal.Prefix, StringComparison.Ordinal))
        {
            await DkpRequestModal.HandleAsync(modal, api, logger);
            return;
        }

        try
        {
            await modal.RespondAsync("Checking your submission…", ephemeral: true);
            var result = await SubmitAsync(modal.Data, modal.User.Id.ToString(), api);
            await modal.ModifyOriginalResponseAsync(p => { p.Content = result; p.AllowedMentions = AllowedMentions.None; });
        }
        catch (Exception ex)
        {
            logger.LogError("Discord form {Id} failed ({Type}) at {Stack}", modal.Id, ex.GetType().Name, ex.StackTrace);
            try
            {
                const string error = "Unable to confirm this action. Check its status before trying again.";
                if (modal.HasResponded) await modal.ModifyOriginalResponseAsync(p => p.Content = error);
                else await modal.RespondAsync(error, ephemeral: true);
            }
            catch (Exception reply) { logger.LogWarning("Form reply failed ({Type}).", reply.GetType().Name); }
        }
    }

    internal static async Task<string> SubmitAsync(IModalInteractionData data, string user, DkpApiClient api)
    {
        if (data.CustomId.Split(':') is not ["dkp-form", var kind, var key] || !Guid.TryParse(key, out var id))
            return "Invalid form. Please reopen the post.";
        string? Read(string name)
        {
            var field = data.Components.FirstOrDefault(c => c.CustomId == name);
            return field?.Values?.FirstOrDefault() ?? field?.Value;
        }
        var comment = Read("comment")?.Trim();
        if (string.IsNullOrEmpty(comment)) comment = null;
        if (comment?.Length > 500) return "Comments may contain up to 500 characters.";
        var ct = CancellationToken.None;
        if (kind == Achievement)
        {
            var request = await api.RequestAchievementAsync(user, id, comment, ct);
            return request is null ? "Unable to confirm the request. Check your achievements before retrying."
                : $"Requested **{request.PresetName}**. Awaiting Officer review.";
        }
        if (kind is Shop or Bulletin)
        {
            if (!int.TryParse(Read("quantity"), out var quantity) || quantity is < 1 or > 25) return "Choose a valid quantity.";
            if (kind == Bulletin)
            {
                var claim = await api.ClaimBulletinAsync(user, id, quantity, ct, comment);
                return claim is null ? "Unable to confirm the claim. Check availability and My Claims before retrying."
                    : $"Claimed **{claim.Quantity} × {claim.BulletinTitle}**. Awaiting Officer review.";
            }
            var purchase = await api.PurchaseAsync(user, new(id, quantity, comment), ct);
            return purchase is null ? "Unable to confirm the purchase. Check your purchases, balance, limits and achievements before retrying."
                : $"Purchased **{purchase.Quantity} × {purchase.ItemName}** for **{purchase.TotalDkpCost} DKP**.";
        }
        if (kind is not (AwardReview or ClaimReview) || Read("decision") is not ("approve" or "deny"))
            return "Choose Approve or Deny.";
        var approve = Read("decision") == "approve";
        var ok = kind == ClaimReview
            ? approve ? await api.ApproveBulletinClaimAsync(user, id, ct, comment) : await api.DenyBulletinClaimAsync(user, id, ct, comment)
            : approve ? await api.ApproveAwardRequestAsync(user, id, comment, ct) : await api.RejectAwardRequestAsync(user, id, comment, ct);
        return ok ? (approve ? "Approved." : "Denied.") : "Unable to confirm this review. Check Officer access, limits and pending status.";
    }
}
