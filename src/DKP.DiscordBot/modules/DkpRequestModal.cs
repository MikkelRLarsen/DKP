using Discord;

namespace DKP.DiscordBot.modules;

public static class DkpRequestModal
{
    public const string Prefix = "source:dkp-submit:";
    internal static async Task HandleAsync(IModalInteraction modal, DkpApiClient api, ILogger logger)
    {
        var stage = "acknowledging";
        try
        {
            // Reply privately before reading optional fields. Never update the shared source post.
            await modal.RespondAsync("Checking your DKP request…", ephemeral: true);
            stage = "reading";
            var data = modal.Data;
            var amount = data.Components.FirstOrDefault(c => c.CustomId == "quantity");
            var selection = amount?.Values?.FirstOrDefault() ?? amount?.Value;
            if (!Guid.TryParse(data.CustomId[Prefix.Length..], out var presetId)
                || !int.TryParse(selection, out var quantity) || quantity is < 1 or > 25)
            {
                logger.LogWarning("Invalid preset or quantity for DKP form {InteractionId}.", modal.Id);
                await modal.ModifyOriginalResponseAsync(p => p.Content = "Reopen the post and choose a quantity.");
                return;
            }

            var targets = SelectedPlayerIds(data);
            var comment = data.Components.FirstOrDefault(c => c.CustomId == "comment")?.Value;
            stage = "submitting";
            logger.LogInformation("Submitting DKP form {InteractionId} with {ExtraPlayers} selected players.", modal.Id, targets.Length);
            await DkpModule.SubmitRequestAsync(modal, api, presetId, quantity, targets, comment);
        }
        catch (Exception ex)
        {
            logger.LogError("DKP form {InteractionId} failed while {Stage}. {Type} at {Stack}",
                modal.Id, stage, ex.GetType().Name, ex.StackTrace);
            try
            {
                const string error = "Unable to confirm this request. Check `/dkp requests` before retrying.";
                if (modal.HasResponded) await modal.ModifyOriginalResponseAsync(p => p.Content = error);
                else await modal.RespondAsync(error, ephemeral: true);
            }
            catch (Exception replyError)
            {
                logger.LogWarning("DKP form {InteractionId} reply failed ({Type}).", modal.Id, replyError.GetType().Name);
            }
        }
    }

    // Discord can omit Values on an empty optional user select. Binding it to IUser[]
    // throws in Discord.Net's array converter before the modal handler can acknowledge it.
    private static string[] SelectedPlayerIds(IModalInteractionData data)
    {
        var players = data.Components.FirstOrDefault(c => c.CustomId == "players");
        if (players?.Values is { Count: > 0 } ids)
            return ids.Distinct(StringComparer.Ordinal).ToArray();

        // The modal has only one user selector. Resolved users may be on the modal itself.
        return (players?.Users ?? []).Concat(data.Users ?? []).Select(u => u.Id.ToString()).Distinct().ToArray();
    }

    // The number of options is specific to the player opening this post.
    public static Modal Build(BotDkpSourceDto source)
    {
        var maximum = source.MaxApplications is null ? 10 : Math.Min(source.Remaining ?? 0, 25);
        if (maximum < 1) throw new ArgumentOutOfRangeException(nameof(source));
        var quantities = new SelectMenuBuilder().WithCustomId("quantity").WithRequired(true);
        for (var n = 1; n <= maximum; n++)
            quantities.AddOption(n.ToString(), n.ToString(), $"{(long)n * source.Amount} DKP per player", isDefault: n == 1);

        var players = new SelectMenuBuilder().WithCustomId("players")
            .WithType(ComponentType.UserSelect).WithMinValues(0).WithMaxValues(25)
            .WithRequired(false).WithPlaceholder("Select other players");
        return new ModalBuilder()
            .WithTitle("Request DKP")
            .WithCustomId($"{Prefix}{source.PresetId:D}")
            .AddTextDisplay($"**{source.Name}** · {source.Amount} DKP each")
            .AddSelectMenu("Quantity per player", quantities)
            .AddSelectMenu("Additional players", players, "You are included automatically. Leave empty to request just for yourself.")
            .AddTextInput("Comment for the Officer", "comment", TextInputStyle.Paragraph, maxLength: 500, required: false)
            .Build();
    }
}
