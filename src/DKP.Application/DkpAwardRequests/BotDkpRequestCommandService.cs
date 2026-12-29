using DKP.Application.Persistence;
using DKP.Domain;
using DKP.Facade.Commands;
using DKP.Facade.Contracts;

namespace DKP.Application.DkpAwardRequests;

public sealed class BotDkpRequestCommandService(
    IUserRepository users,
    IDkpAwardRequestRepository requests,
    IPresetRepository presets,
    IEventLedgerRepository ledger,
    INotificationOutboxRepository outbox,
    ICommandUnitOfWork unitOfWork,
    TimeProvider time) : IBotDkpRequestCommands
{
    public Task<IReadOnlyList<DkpAwardRequestDto>> CreateAsync(string discordId, Guid presetId, int quantity, IReadOnlyList<string>? targetDiscordIds, string? comment, CancellationToken ct = default)
        => unitOfWork.ExecuteAsync<IReadOnlyList<DkpAwardRequestDto>>([], async () =>
        {
            var initiator = await ActiveUserAsync(discordId, ct);
            if (quantity <= 0) throw new ArgumentException("Quantity must be greater than zero.");
            var preset = await presets.FindAsync(presetId, ct) ?? throw new KeyNotFoundException("Preset not found.");
            if (!preset.IsActive) throw new InvalidOperationException("Preset is inactive.");
            var normalizedComment = Normalize(comment);
            var targets = new List<User> { initiator };
            var additional = (targetDiscordIds ?? []).Where(x => x != discordId).Distinct(StringComparer.Ordinal).ToArray();
            if (additional.Length > 25) throw new ArgumentException("Select at most 25 additional players.");
            foreach (var id in additional)
            {
                var target = await users.FindByDiscordIdAsync(id, ct);
                if (target is null || target.IsBlocked)
                    throw new ArgumentException($"Player <@{id}> needs an active DKP account.");
                targets.Add(target);
            }
            foreach (var target in targets)
            {
                var state = await ledger.GetStateAsync(target.Id, ct);
                var approved = state.PresetUsage.GetValueOrDefault(preset.Id);
                var pending = await requests.GetPendingQuantityAsync(target.Id, preset.Id, ct);
                var remaining = preset.MaxApplicationsPerUser is int maximum ? Math.Max(0, maximum - approved - pending) : int.MaxValue;
                if (quantity > remaining)
                    throw new InvalidOperationException($"{target.DiscordName} has only {remaining} remaining application(s) after pending requests.");
            }
            var now = time.GetUtcNow().UtcDateTime;
            Guid? groupId = targets.Count > 1 ? Guid.NewGuid() : null;
            var result = new List<DkpAwardRequestDto>(targets.Count);
            foreach (var target in targets)
            {
                var created = new DkpAwardRequest(target.Id, preset.Id, null, quantity, normalizedComment, now, groupId);
                await requests.AddAsync(created, ct);
                result.Add(new DkpAwardRequestDto(created.Id, target.Id, target.DiscordName, null, preset.Id, null, preset.Name, preset.Amount, quantity, preset.Reason, normalizedComment, DKP.Facade.Contracts.DkpAwardRequestStatus.Pending, now, null, null, null, [], groupId));
            }
            await outbox.AddAsync(RequestNotificationFactory.CreatePresetRequest(result), ct);
            return result;
        }, ct);

    public Task<bool> CancelAsync(string discordId, Guid requestId, CancellationToken ct = default)
        => unitOfWork.ExecuteAsync([], async () =>
        {
            var user = await ActiveUserAsync(discordId, ct);
            var request = await requests.FindAsync(requestId, ct) ?? throw new KeyNotFoundException("DKP request not found.");
            if (request.PresetId is null) throw new KeyNotFoundException("DKP request not found.");
            if (request.UserId != user.Id) throw new UnauthorizedAccessException("You can only cancel your own request.");
            var now = time.GetUtcNow().UtcDateTime;
            request.Cancel(now);
            await RequestNotificationFactory.UpdateAfterCancellationAsync(request, outbox, now, ct);
            return true;
        }, ct);

    private async Task<User> ActiveUserAsync(string discordId, CancellationToken ct)
    {
        var user = string.IsNullOrWhiteSpace(discordId) ? null : await users.FindByDiscordIdAsync(discordId, ct);
        return user is null || user.IsBlocked ? throw new UnauthorizedAccessException("An active member is required.") : user;
    }

    private static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = value.Trim();
        if (normalized.Length > 500) throw new ArgumentException("Comment must be at most 500 characters.");
        return normalized;
    }
}
