using System.Text.Json;
using DKP.Application.Persistence;
using DKP.Domain;

namespace DKP.Application.Bulletins;

internal static class BulletinNotifications
{
    public static Task SyncAsync(INotificationOutboxRepository outbox, BulletinItem item,
        int reserved, int pending, DateTime now, CancellationToken ct)
    {
        var remaining = Math.Max(0, item.MaxCompletions - reserved);
        var delete = !item.IsActive || item.IsHidden || item.IsExpired(now) || (remaining == 0 && pending == 0);
        var payload = JsonSerializer.Serialize(new
        {
            BulletinItemId = item.Id,
            item.Title,
            item.Description,
            item.DkpAmount,
            item.DeadlineUtc,
            RemainingQuantity = remaining,
            PendingQuantity = pending,
            item.MaxCompletions,
            UpdatedAtUtc = now
        });
        return outbox.SyncBulletinAsync(item.Id, payload, delete, now, ct);
    }
}
