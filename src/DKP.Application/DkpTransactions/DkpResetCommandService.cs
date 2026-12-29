using DKP.Application.Authentication;
using DKP.Application.Bulletins;
using DKP.Application.DkpAwardRequests;
using DKP.Application.Persistence;
using DKP.Facade.Commands;
using DKP.Facade.Contracts;

namespace DKP.Application.DkpTransactions;

public sealed class DkpResetCommandService(CommandContext context, IDkpResetRepository resets,
    IEventLedgerRepository ledger, IBulletinRepository bulletins, INotificationOutboxRepository outbox, TimeProvider time) : IDkpResetCommands
{
    public Task<bool> TryResetAsync(DkpResetPreviewDto expected, string confirmation, CancellationToken ct = default)
        => context.ExecuteAsync([], false, async actor =>
        {
            if (confirmation != "reset") throw new ArgumentException("Type reset to confirm.");

            // Recheck the confirmed history under the same lock used by awards, claims and purchases.
            var current = await resets.GetSnapshotAsync(actor.Id, ct);
            if (current is null || current.Preview.Balance < 0 || current.Preview != expected) return false;

            var now = time.GetUtcNow().UtcDateTime;
            foreach (var request in await resets.GetPendingGroupRequestsAsync(actor.Id, ct))
                await RequestNotificationFactory.UpdateAfterCancellationAsync(request, outbox, now, ct);
            var affectedItems = await resets.DeleteProgressAsync(actor, now, ct);
            // Start the new stream with only the outstanding portion of each Officer penalty.
            foreach (var penalty in current.ActiveModifiers)
            {
                await ledger.PostAsync(actor.Id, penalty.GrantedByUserId, penalty.GrantOperationId, penalty.GrantedAtUtc,
                    penalty.Grant with { ExportCount = penalty.RemainingExports }, ct);
            }

            foreach (var item in affectedItems)
            {
                var reserved = await bulletins.GetReservedQuantityAsync(item.Id, ct);
                item.RestoreAfterDeadlineExtension(now, reserved);
                var pending = await bulletins.GetPendingQuantityAsync(item.Id, ct);
                await BulletinNotifications.SyncAsync(outbox, item, reserved, pending, now, ct);
            }
            return true;
        }, ct);
}
