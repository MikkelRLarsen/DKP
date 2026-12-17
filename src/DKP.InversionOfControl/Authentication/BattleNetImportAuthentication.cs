using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using DKP.Application.Characters;
using DKP.Infrastructure.BattleNet;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DKP.InversionOfControl.Authentication;

public static class BattleNetImportAuthentication
{
    private const string Scheme = "BattleNetImport";
    private const string ImportPage = "/characters/import";
    private const string ActorKey = "dkp.discord-id";

    internal static void AddBattleNetImport(this IServiceCollection services, IConfiguration configuration)
    {
        var region = configuration["BattleNet:Region"]?.Trim().ToLowerInvariant();
        var settings = new BattleNetSettings(configuration["BattleNet:ClientId"], configuration["BattleNet:ClientSecret"],
            string.IsNullOrWhiteSpace(region) ? "eu" : region);
        if (settings.IsEnabled && settings.Region is not ("eu" or "us" or "kr" or "tw"))
            throw new InvalidOperationException("BattleNet:Region must be eu, us, kr or tw.");

        services.AddSingleton(settings);
        services.AddMemoryCache();
        services.AddSingleton<IBattleNetRosterStore, TemporaryRosterStore>();
        services.AddHttpClient<BattleNetClient>(client => client.Timeout = TimeSpan.FromSeconds(10))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddHostedService<BattleNetRetentionWorker>();
        if (!settings.IsEnabled) return;

        services.AddAuthentication().AddOAuth<OAuthOptions, BattleNetImportHandler>(Scheme, options =>
        {
            options.ClientId = settings.ClientId!;
            options.ClientSecret = settings.ClientSecret!;
            options.CallbackPath = "/signin-battlenet-import";
            options.AuthorizationEndpoint = "https://oauth.battle.net/authorize";
            options.TokenEndpoint = BattleNetSettings.TokenEndpoint;
            options.BackchannelHttpHandler = new HttpClientHandler { AllowAutoRedirect = false };
            options.BackchannelTimeout = TimeSpan.FromSeconds(10);
            options.RemoteAuthenticationTimeout = TimeSpan.FromMinutes(10);
            options.Scope.Add("wow.profile");
            options.Events.OnTicketReceived = context =>
            {
                context.Response.Redirect(ImportPage);
                context.HandleResponse();
                return Task.CompletedTask;
            };
            options.Events.OnRemoteFailure = context =>
            {
                context.Response.Redirect(ImportPage + "?failed=true");
                context.HandleResponse();
                return Task.CompletedTask;
            };
        });
    }

    public static void MapBattleNetImport(this WebApplication app)
    {
        if (!app.Services.GetRequiredService<BattleNetSettings>().IsEnabled) return;
        app.MapPost(ImportPage + "/connect", async (HttpContext http, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(http)) return Results.BadRequest();
            var discordId = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(discordId)) return Results.Unauthorized();
            var properties = new AuthenticationProperties { RedirectUri = ImportPage };
            properties.Items[ActorKey] = discordId;
            return Results.Challenge(properties, [Scheme]);
        }).RequireAuthorization();
    }

    private sealed class TemporaryRosterStore(IMemoryCache cache, BattleNetSettings settings) : IBattleNetRosterStore
    {
        public bool IsEnabled => settings.IsEnabled;
        public BattleNetRoster? Get(string discordId) => cache.Get<BattleNetRoster>((nameof(TemporaryRosterStore), discordId));
        public void Set(string discordId, BattleNetRoster roster)
            => cache.Set((nameof(TemporaryRosterStore), discordId), roster, TimeSpan.FromMinutes(15));
    }

    private sealed class BattleNetImportHandler(IOptionsMonitor<OAuthOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : OAuthHandler<OAuthOptions>(options, logger, encoder)
    {
        protected override async Task<OAuthTokenResponse> ExchangeCodeAsync(OAuthCodeExchangeContext context)
        {
            using var request = BattleNetClient.TokenRequest(Options.ClientId, Options.ClientSecret, new()
            {
                ["grant_type"] = "authorization_code",
                ["code"] = context.Code,
                ["redirect_uri"] = context.RedirectUri
            });
            using var response = await Backchannel.SendAsync(request, Context.RequestAborted);
            if (!response.IsSuccessStatusCode)
                return OAuthTokenResponse.Failed(new AuthenticationFailureException($"Battle.net token exchange failed ({(int)response.StatusCode})."));
            await using var stream = await response.Content.ReadAsStreamAsync(Context.RequestAborted);
            return OAuthTokenResponse.Success(await JsonDocument.ParseAsync(stream, cancellationToken: Context.RequestAborted));
        }

        protected override async Task<AuthenticationTicket> CreateTicketAsync(
            ClaimsIdentity identity, AuthenticationProperties properties, OAuthTokenResponse tokens)
        {
            var session = await Context.AuthenticateAsync();
            var discordId = session.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!session.Succeeded || string.IsNullOrEmpty(discordId) ||
                !properties.Items.TryGetValue(ActorKey, out var actor) || actor != discordId)
                throw new AuthenticationFailureException("The DKP account that started the Battle.net import is no longer signed in.");

            var services = Context.RequestServices;
            var ct = Context.RequestAborted;
            var roster = await services.GetRequiredService<BattleNetClient>().GetRosterAsync(tokens.AccessToken!, ct);
            var settings = services.GetRequiredService<BattleNetSettings>();
            await services.GetRequiredService<CharacterCommandService>().StoreBattleNetRosterAsync(discordId, settings.Region, roster, ct);
            return new(new ClaimsPrincipal(identity), properties, Scheme.Name);
        }
    }
}
