using DKP.Application.Persistence;
using DKP.Infrastructure.BattleNet;
using DKP.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DKP.InversionOfControl.Authentication;

internal sealed class BattleNetRetentionWorker(
    IServiceScopeFactory scopes, BattleNetSettings settings, TimeProvider time, ILogger<BattleNetRetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), time);
        do
        {
            try { await RefreshAsync(stoppingToken); }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Unable to refresh or expire Battle.net character records.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RefreshAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var services = scope.ServiceProvider;
        var unit = services.GetRequiredService<CommandUnitOfWork>();
        var now = time.GetUtcNow().UtcDateTime;
        await unit.ExecuteAsync([], async () =>
        {
            await services.GetRequiredService<ICharacterRepository>().DeleteExpiredImportsAsync(now.AddHours(1), ct);
            return true;
        }, ct);
        if (!settings.IsEnabled) return;

        var factory = services.GetRequiredService<IDbContextFactory<DkpDbContext>>();
        await using var db = await factory.CreateDbContextAsync(ct);
        var refreshBy = now.AddDays(-23);
        var candidates = await db.Characters.AsNoTracking().Where(x => x.BattleNetVerifiedAtUtc <= refreshBy)
            .OrderBy(x => x.BattleNetVerifiedAtUtc).ToArrayAsync(ct);
        if (candidates.Length == 0) return;

        var client = services.GetRequiredService<BattleNetClient>();
        var token = await client.GetAppTokenAsync(ct);
        foreach (var character in candidates)
        {
            if (character.BattleNetRegion is not { } region || character.BattleNetCharacterId is not long id ||
                !await client.IsCharacterValidAsync(region, id, character.FirstName, character.LastName, token, ct))
                continue;

            var verifiedAt = time.GetUtcNow().UtcDateTime;
            await unit.ExecuteAsync([], () => unit.Db.Characters
                .Where(x => x.Id == character.Id && x.BattleNetVerifiedAtUtc == character.BattleNetVerifiedAtUtc)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.BattleNetVerifiedAtUtc, verifiedAt), ct), ct);
        }
    }
}
