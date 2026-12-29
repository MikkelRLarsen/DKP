using DKP.Application.Authentication;
using DKP.Application.Persistence;
using DKP.Domain;
using DKP.Facade.Commands;
using DKP.Facade.Contracts;

namespace DKP.Application.DkpAwardRequests;

public sealed class DkpAwardRequestCommandService(CommandContext context, IDkpAwardRequestRepository requests, IPresetRepository presets, IAchievementRepository achievements, IEventLedgerRepository ledger, INotificationOutboxRepository outbox, TimeProvider time) : IDkpAwardRequestCommands, IBotAwardRequestReviewCommands
{
    public Task<DkpAwardRequestDto> CreateAsync(CreateDkpAwardRequestRequest input, CancellationToken ct = default) => context.ExecuteAsync([], false, async actor =>
    {
        if ((input.PresetId is null) == (input.AchievementId is null)) throw new ArgumentException("Select exactly one DKP source.");
        if (input.Quantity <= 0) throw new ArgumentException("Quantity must be greater than zero.");
        if (input.AchievementId is not null && input.Quantity != 1) throw new ArgumentException("Achievement requests have quantity 1.");
        var comment = Normalize(input.Comment, "Comment");
        if (input.AchievementId is not null && await requests.HasPendingAsync(actor.Id, null, input.AchievementId, ct)) throw new InvalidOperationException("You already have a pending request for this achievement.");
        if (input.PresetId is Guid presetId)
        {
            var preset = await presets.FindAsync(presetId, ct) ?? throw new KeyNotFoundException("Preset not found.");
            if (!preset.IsActive) throw new InvalidOperationException("Preset is inactive.");
            var state = await ledger.GetStateAsync(actor.Id, ct);
            var approved = state.PresetUsage.GetValueOrDefault(preset.Id);
            var pending = await requests.GetPendingQuantityAsync(actor.Id, preset.Id, ct);
            if (preset.MaxApplicationsPerUser is int maximum && approved + pending + input.Quantity > maximum) throw new InvalidOperationException($"The requested quantity exceeds your remaining lifetime limit. You have {Math.Max(0, maximum - approved - pending)} remaining after pending requests.");
            var request = new DkpAwardRequest(actor.Id, preset.Id, null, input.Quantity, comment, time.GetUtcNow().UtcDateTime);
            await requests.AddAsync(request, ct);
            await outbox.AddAsync(RequestNotificationFactory.Create(request, actor.DiscordName, preset.Name, preset.Amount, "DKP", request.CreatedAtUtc), ct);
            return ToDto(request, actor.DiscordName, null, preset, null);
        }
        var achievement = await achievements.FindAsync(input.AchievementId!.Value, ct) ?? throw new KeyNotFoundException("Achievement not found.");
        if (!achievement.IsActive) throw new InvalidOperationException("Achievement is inactive.");
        var achievementRequest = new DkpAwardRequest(actor.Id, null, achievement.Id, 1, comment, time.GetUtcNow().UtcDateTime);
        await requests.AddAsync(achievementRequest, ct);
        await outbox.AddAsync(RequestNotificationFactory.Create(achievementRequest, actor.DiscordName, achievement.Name, achievement.DkpAmount, "Achievement", achievementRequest.CreatedAtUtc), ct);
        return ToDto(achievementRequest, actor.DiscordName, achievement, null, null);
    }, ct);

    public Task CancelAsync(Guid requestId, CancellationToken ct = default) => context.ExecuteAsync([], false, async actor =>
    {
        var request = await requests.FindAsync(requestId, ct) ?? throw new KeyNotFoundException("DKP request not found.");
        if (request.UserId != actor.Id) throw new UnauthorizedAccessException("You can only cancel your own request.");
        var now = time.GetUtcNow().UtcDateTime;
        request.Cancel(now);
        await RequestNotificationFactory.UpdateAfterCancellationAsync(request, outbox, now, ct);
        return true;
    }, ct);

    public Task ApproveAsync(Guid requestId, ReviewDkpAwardRequestRequest input, CancellationToken ct = default) => ReviewAsync(requestId, input.Comment, true, ct);
    public Task RejectAsync(Guid requestId, ReviewDkpAwardRequestRequest input, CancellationToken ct = default) => ReviewAsync(requestId, input.Comment, false, ct);

    public Task<bool> ApproveAsync(string discordId, Guid requestId, string? comment, CancellationToken ct = default)
        => ReviewAsync(requestId, comment, true, ct, discordId);

    public Task<bool> RejectAsync(string discordId, Guid requestId, string? comment, CancellationToken ct = default)
        => ReviewAsync(requestId, comment, false, ct, discordId);

    private Task<bool> ReviewAsync(Guid requestId, string? rawComment, bool approve, CancellationToken ct, string? discordId = null)
    {
        async Task<bool> ReviewPendingAsync(User officer)
        {
            var pending = await requests.GetPendingForReviewAsync(requestId, ct);
            if (pending.Count == 0) throw new InvalidOperationException("This request is no longer pending.");

            var first = pending[0];
            var preset = first.PresetId is Guid presetId
                ? await presets.FindAsync(presetId, ct) ?? throw new KeyNotFoundException("Preset not found.")
                : null;
            var achievement = first.AchievementId is Guid achievementId
                ? await achievements.FindAsync(achievementId, ct) ?? throw new KeyNotFoundException("Achievement not found.")
                : null;
            if (approve && preset is { IsActive: false }) throw new InvalidOperationException("Preset is inactive.");
            if (approve && achievement is { IsActive: false }) throw new InvalidOperationException("Achievement is inactive.");
            var sourceName = preset?.Name ?? achievement!.Name;
            var sourceAmount = preset?.Amount ?? achievement!.DkpAmount;
            var sourceKind = preset is null ? "Achievement" : "DKP";
            var reviewComment = Normalize(rawComment, "Review comment");
            var now = time.GetUtcNow().UtcDateTime;
            var operationId = Guid.NewGuid();

            foreach (var request in pending)
            {
                if (request.PresetId != first.PresetId || request.AchievementId != first.AchievementId || request.Quantity != first.Quantity)
                    throw new InvalidOperationException("Inconsistent DKP request group.");
                // A block after submission must prevent awards but still allow closing the group.
                var target = approve ? await context.TargetAsync(request.UserId, ct) : await context.FindExistingUserAsync(request.UserId, ct);
                int? newBalance = null;
                if (approve)
                {
                    var state = await ledger.GetStateAsync(target.Id, ct);
                    if (preset?.MaxApplicationsPerUser is int maximum && request.Quantity > maximum - state.PresetUsage.GetValueOrDefault(preset.Id))
                        throw new InvalidOperationException($"{target.DiscordName}: requested quantity exceeds the preset lifetime limit.");
                    if (achievement is not null && await achievements.HasActiveAsync(target.Id, achievement.Id, ct))
                        throw new InvalidOperationException($"{target.DiscordName} already has this achievement.");

                    newBalance = checked(state.Balance + sourceAmount * request.Quantity);
                    var payload = new DkpPosted(sourceAmount, preset?.Reason ?? sourceName, preset?.Id, achievement?.Id);
                    var eventIds = new List<Guid>();
                    for (var i = 0; i < request.Quantity; i++)
                        eventIds.Add((await ledger.PostAsync(target.Id, officer.Id, operationId, now, payload, ct)).Id);
                    if (achievement is not null)
                        await achievements.AddUserAchievementAsync(new UserAchievement(target.Id, achievement.Id, officer.Id, eventIds[0], now), ct);
                    request.Approve(officer.Id, eventIds, reviewComment, now);
                }
                else
                {
                    request.Reject(officer.Id, reviewComment, now);
                }

                if (!target.IsBlocked && target.ReviewNotificationsEnabled)
                    await outbox.AddAsync(RequestNotificationFactory.CreateReview(request, target.DiscordId, target.DiscordName,
                        sourceName, sourceAmount, sourceKind, approve, newBalance, reviewComment, officer.DiscordName, now), ct);
            }

            await outbox.RequestDeletionAsync(requestId, now, ct);
            return true;
        }

        return discordId is null
            ? context.ExecuteAsync([requestId], true, ReviewPendingAsync, ct)
            : context.ExecuteAsDiscordUserAsync(discordId, [requestId], true, ReviewPendingAsync, ct);
    }

    private static string? Normalize(string? value, string field) { if (string.IsNullOrWhiteSpace(value)) return null; var result = value.Trim(); if (result.Length > 500) throw new ArgumentException($"{field} must be at most 500 characters."); return result; }
    private static DkpAwardRequestDto ToDto(DkpAwardRequest request, string discordName, AchievementDefinition? achievement, DkpAwardPreset? preset, string? reviewer) => new(request.Id, request.UserId, discordName, null, request.PresetId, request.AchievementId, achievement?.Name ?? preset!.Name, achievement?.DkpAmount ?? preset!.Amount, request.Quantity, achievement?.Description ?? preset!.Reason, request.Comment, ToStatus(request.Status), request.CreatedAtUtc, request.ReviewedAtUtc, reviewer, request.ReviewComment, request.DkpEventIds);
    private static DKP.Facade.Contracts.DkpAwardRequestStatus ToStatus(DKP.Domain.DkpAwardRequestStatus status) => status switch { DKP.Domain.DkpAwardRequestStatus.Pending => DKP.Facade.Contracts.DkpAwardRequestStatus.Pending, DKP.Domain.DkpAwardRequestStatus.Approved => DKP.Facade.Contracts.DkpAwardRequestStatus.Approved, DKP.Domain.DkpAwardRequestStatus.Rejected => DKP.Facade.Contracts.DkpAwardRequestStatus.Rejected, DKP.Domain.DkpAwardRequestStatus.Cancelled => DKP.Facade.Contracts.DkpAwardRequestStatus.Cancelled, _ => throw new InvalidOperationException("Unknown request status.") };
}
