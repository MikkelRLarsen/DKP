using System.Text.Json;
using DKP.Application.Persistence;
using DKP.Domain;
using DKP.Facade.Contracts;

namespace DKP.Application.DkpAwardRequests;

internal static class RequestNotificationFactory
{
    public static DiscordNotificationOutbox Create(DkpAwardRequest request, string userName, string sourceName, int amount, string kind, DateTime now)
    {
        var payload = JsonSerializer.Serialize(new RequestNotificationPayload(request.Id, kind, userName, sourceName, amount, request.Quantity, request.Comment, now));
        return new DiscordNotificationOutbox("DkpAwardRequestCreated", payload, now, request.Id);
    }

    public static DiscordNotificationOutbox CreatePresetRequest(IReadOnlyList<DkpAwardRequestDto> requests)
    {
        // The initiator is always first, even when also selected as a participant.
        var first = requests[0];
        var reviewId = first.RequestGroupId ?? first.Id;
        var participants = first.RequestGroupId.HasValue
            ? requests.Select(r => new Participant(r.Id, r.DiscordName)).ToArray()
            : null;
        var payload = new RequestNotificationPayload(reviewId, "DKP", first.DiscordName, first.PresetName,
            first.Amount, first.Quantity, first.Comment, first.CreatedAtUtc, participants);
        return new DiscordNotificationOutbox("DkpAwardRequestCreated", JsonSerializer.Serialize(payload), first.CreatedAtUtc, reviewId);
    }

    public static async Task UpdateAfterCancellationAsync(DkpAwardRequest request, INotificationOutboxRepository outbox,
        DateTime now, CancellationToken ct)
    {
        if (request.RequestGroupId is not Guid groupId)
        {
            await outbox.RequestDeletionAsync(request.Id, now, ct);
            return;
        }

        var notification = await outbox.FindOfficerRequestAsync(groupId, ct);
        if (notification is null) return;
        var payload = JsonSerializer.Deserialize<RequestNotificationPayload>(notification.Payload);
        if (payload?.Participants is null) throw new InvalidOperationException("Invalid group notification.");
        var remaining = payload.Participants.Where(p => p.RequestId != request.Id).ToArray();
        if (remaining.Length == 0) notification.RequestDeletion(now);
        else notification.QueueUpdate(JsonSerializer.Serialize(payload with { Participants = remaining }), now);
    }

    public static DiscordNotificationOutbox CreateReview(DkpAwardRequest request, string recipientDiscordId, string userName, string sourceName, int amount, string kind, bool approved, int? newBalance, string? reviewComment, string reviewerName, DateTime now)
        => CreateReview(request.Id, request.Quantity, recipientDiscordId, userName, sourceName, amount, kind, approved, newBalance, reviewComment, reviewerName, now);

    public static DiscordNotificationOutbox CreateReview(Guid requestId, int quantity, string recipientDiscordId, string userName, string sourceName, int amount, string kind, bool approved, int? newBalance, string? reviewComment, string reviewerName, DateTime now)
    {
        var payload = JsonSerializer.Serialize(new RequestReviewNotificationPayload(
            kind, userName, sourceName, amount, quantity, approved ? "approved" : "rejected", newBalance, reviewComment, reviewerName, now));
        return new DiscordNotificationOutbox("DkpAwardRequestReviewed", payload, now, requestId, recipientDiscordId);
    }

    private sealed record Participant(Guid RequestId, string UserName);
    private sealed record RequestNotificationPayload(Guid RequestId, string Kind, string UserName, string SourceName, int Amount, int Quantity, string? Comment, DateTime CreatedAtUtc, Participant[]? Participants = null);
    private sealed record RequestReviewNotificationPayload(string Kind, string UserName, string SourceName, int Amount, int Quantity, string Action, int? NewBalance, string? ReviewComment, string ReviewerName, DateTime ReviewedAtUtc);
}
