using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using DKP.Facade.Commands;
using DKP.Facade.Contracts;
using DKP.Facade.Queries;
using DKP.Infrastructure.BattleNet;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace DKP.UnitTest;

public sealed partial class HostSmokeTests : DatabaseTest
{
    [Theory]
    [InlineData("member", "/characters/import")]
    [InlineData("other", "/characters/import?failed=true")]
    public async Task BattleNet_callback_shows_only_forever_characters_to_the_member_who_started_import(string callbackUser, string path)
    {
        await As("member").Characters.CreateAsync(new("Aria", "Vale"));
        await using var host = new SmokeHost(ConnectionString, battleNet: true);
        using var client = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("X-Test-User", "member");
        using var invalid = await client.PostAsync("/characters/import/connect", new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var form = await client.GetStringAsync("/characters/import");
        var csrf = Regex.Match(form, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(csrf);
        using var start = await client.PostAsync("/characters/import/connect",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = WebUtility.HtmlDecode(csrf) }));
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        Assert.Equal("oauth.battle.net", start.Headers.Location?.Host);
        var authorization = QueryHelpers.ParseQuery(start.Headers.Location!.Query);
        Assert.Equal("wow.profile", authorization["scope"].ToString());
        Assert.Equal("https://localhost/signin-battlenet-import", authorization["redirect_uri"].ToString());

        client.DefaultRequestHeaders.Remove("X-Test-User");
        client.DefaultRequestHeaders.Add("X-Test-User", callbackUser);
        using var callback = await client.GetAsync(QueryHelpers.AddQueryString("/signin-battlenet-import", new Dictionary<string, string?>
        {
            ["code"] = "test-code",
            ["state"] = authorization["state"].ToString()
        }));
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal(path, callback.Headers.Location?.OriginalString);

        var preview = await client.GetStringAsync(path);
        if (callbackUser == "member")
        {
            Assert.Contains("Wren Storm", preview);
            Assert.Contains("Already registered", preview);
            Assert.DoesNotContain("Retail Alt", preview);
        }
        else
        {
            Assert.Contains("Connect again to retry", preview);
            Assert.DoesNotContain("Wren Storm", preview);
        }
    }

    [Fact]
    public async Task Real_host_renders_member_and_officer_pages_with_fake_authentication()
    {
        await FundAsync(Member.Id, 113);
        var preset = await As("officer").Presets.CreateAsync(new("Dungeon attendance", 10, "Completed dungeon", null));
        await As("officer").Presets.ApplyAsync(Member.Id, preset.Id);
        await As("member").Characters.CreateAsync(new("Smoke", "Player"));
        await using var host = new SmokeHost(ConnectionString);
        using var member = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        member.DefaultRequestHeaders.Add("X-Test-User", "member");
        foreach (var path in new[] { "/", "/members", $"/members/{Member.Id}", "/my-dkp", "/my-dkp/sources", "/dkp-shop", "/my-purchases", "/activity" })
        {
            var response = await member.GetAsync(path);
            var html = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{path}: {response.StatusCode} {html[..Math.Min(html.Length, 400)]}");
            Assert.DoesNotContain("Unable to load", html);
            Assert.DoesNotContain("An unhandled exception", html);
            if (path is "/" or "/my-dkp") Assert.Contains("123", html);
            if (path == "/my-dkp" || path == $"/members/{Member.Id}")
            {
                if (path == "/my-dkp") Assert.Contains("Reset DKP", html);
                else Assert.DoesNotContain("Reset DKP", html);
                Assert.Contains("DKP by preset", html);
                Assert.Contains("Dungeon attendance", html);
                Assert.Contains("All presets", html);
                Assert.Contains("All transactions", html);
            }
        }
        foreach (var path in new[] { "/admin/dkp", "/admin/users", "/admin/shop", "/admin/shop/purchases", "/admin/dkp-presets", "/admin/dkp-requests", "/admin/loot-reserve" })
        {
            var response = await member.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        using var officer = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        officer.DefaultRequestHeaders.Add("X-Test-User", "officer");
        foreach (var path in new[] { "/admin/dkp", "/admin/users", "/admin/shop", "/admin/shop/purchases", "/admin/dkp-presets", "/admin/dkp-requests", "/admin/loot-reserve" })
        {
            var response = await officer.GetAsync(path);
            var html = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, $"{path}: {response.StatusCode}");
            Assert.DoesNotContain("Unable to load", html);
        }
        using var anonymous = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/activity")).StatusCode);
    }

    [Fact]
    public async Task Bot_group_request_shows_once_in_admin_and_reviews_all_players()
    {
        var preset = await As("officer").Presets.CreateAsync(new("Group raid", 10, "Attendance", 3));
        await using var host = new SmokeHost(ConnectionString);
        using var client = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
        var settings = new DiscordBot.DiscordBotSettings("", 1, 2, client.BaseAddress!, "test-bot-secret", null, null, "forum", null, null, null, null, null);
        var api = new DiscordBot.DkpApiClient(client, settings, Microsoft.Extensions.Logging.Abstractions.NullLogger<DiscordBot.DkpApiClient>.Instance);
        var (created, error) = await api.RequestDkpAsync("member", preset.Id, 2, ["other"], "Two runs", default);
        Assert.Null(error);
        Assert.Equal(2, created!.Count);
        var group = created[0].RequestGroupId!.Value;
        var rejected = await api.RequestDkpAsync("officer", preset.Id, 2, ["other"], null, default);
        Assert.Contains("Other Discord", rejected.Error);
        var pending = await api.GetPendingAwardRequestsAsync("officer", default);
        Assert.Equal(2, pending!.Count);
        Assert.All(pending, r => Assert.Equal(group, r.RequestGroupId));
        using var officer = host.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        officer.DefaultRequestHeaders.Add("X-Test-User", "officer");
        var page = await officer.GetStringAsync("/admin/dkp-requests");
        Assert.Contains("Group of 2", page);
        Assert.Contains("Other Discord", page);
        Assert.Contains("Member Discord", page);
        Assert.False(await api.ApproveAwardRequestAsync("member", group, null, default));
        Assert.True(await api.ApproveAwardRequestAsync("officer", group, null, default));
        Assert.Equal(20, await BalanceAsync(Member.Id));
        Assert.Equal(20, await BalanceAsync(Other.Id));
    }

    [Fact]
    public async Task Bot_health_requires_the_configured_service_secret()
    {
        await using var host = new SmokeHost(ConnectionString);
        using var client = host.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/bot/health")).StatusCode);

        client.DefaultRequestHeaders.Add("X-DKP-Bot-Secret", "wrong-secret");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/bot/health")).StatusCode);

        client.DefaultRequestHeaders.Remove("X-DKP-Bot-Secret");
        client.DefaultRequestHeaders.Add("X-DKP-Bot-Secret", "test-bot-secret");
        var response = await client.GetAsync("/api/bot/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("dkp-api", body);
        Assert.Contains("ok", body);
    }

    [Fact]
    public async Task Dependency_injection_resolves_every_facade_contract_and_uses_one_constructor()
    {
        await using var host = new SmokeHost(ConnectionString);
        using var scope = host.Services.CreateScope();
        var interfaces = typeof(IDkpTransactionCommands).Assembly.GetTypes().Where(t => t.IsInterface);
        foreach (var type in interfaces)
            Assert.NotNull(scope.ServiceProvider.GetRequiredService(type));
        Assert.Single(typeof(DKP.Application.DkpTransactions.DkpTransactionCommandService).GetConstructors());
    }

    [Fact]
    public async Task Cookie_validation_rejects_an_existing_session_after_blocking()
    {
        await using var host = new SmokeHost(ConnectionString);
        using var scope = host.Services.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationOptions>>().Get("Cookies");
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "member")], "Cookies"));
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = scope.ServiceProvider, User = principal };
        var scheme = new AuthenticationScheme("Cookies", null, typeof(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationHandler));
        var valid = new Microsoft.AspNetCore.Authentication.Cookies.CookieValidatePrincipalContext(http, scheme, options, new(principal, "Cookies"));
        await options.Events.ValidatePrincipal(valid);
        Assert.NotNull(valid.Principal);
        await As("officer").Blocks.BlockAsync(new(Member.Id, "Blocked after login"));
        var blocked = new Microsoft.AspNetCore.Authentication.Cookies.CookieValidatePrincipalContext(http, scheme, options, new(principal, "Cookies"));
        await options.Events.ValidatePrincipal(blocked);
        Assert.Null(blocked.Principal);
    }

    private sealed class SmokeHost(string connection, bool battleNet = false) : WebApplicationFactory<DKP.Blazor.Program>
    {
        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = connection,
                ["Discord:ClientId"] = "test-client",
                ["Discord:ClientSecret"] = "test-secret-not-a-credential",
                ["Discord:GuildId"] = "1505886353131311136",
                ["BattleNet:ClientId"] = battleNet ? "test-bnet-client" : null,
                ["BattleNet:ClientSecret"] = battleNet ? "test-bnet-secret" : null,
                ["DkpBot:ApiSecret"] = "test-bot-secret"
            }));
            return base.CreateHost(builder);
        }
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureTestServices(services =>
            {
                services.AddDataProtection().UseEphemeralDataProtectionProvider();
                services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = "Test";
                    options.DefaultChallengeScheme = "Test";
                    options.DefaultForbidScheme = "Test";
                }).AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("Test", _ => { });
                if (battleNet)
                {
                    services.Configure<OAuthOptions>("BattleNetImport", options => options.BackchannelHttpHandler = new BattleNetStub());
                    services.AddHttpClient<BattleNetClient>().ConfigurePrimaryHttpMessageHandler(() => new BattleNetStub());
                }
            });
            builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));
        }
    }

    private sealed class BattleNetStub : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.Host == "oauth.battle.net")
            {
                Assert.Equal("Basic", request.Headers.Authorization?.Scheme);
                Assert.Contains("code=test-code", await request.Content!.ReadAsStringAsync(ct));
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"access_token":"test-profile-token","token_type":"bearer"}""") };
            }
            Assert.Equal("https://eu.api.blizzard.com/profile/user/wow?namespace=profile-forever-eu&locale=en_US", request.RequestUri.AbsoluteUri);
            Assert.Equal("test-profile-token", request.Headers.Authorization?.Parameter);
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"wow_accounts":[
                        {"characters":[{"id":42,"name":"Wren","surname":"Storm","level":4},
                         {"id":99,"name":"Retail","surname":"Alt","character":{"href":"https://eu.api.blizzard.com/profile/wow/character/realm/retail?namespace=profile-eu"}}]},
                        {"characters":[{"id":41,"name":"ARIA","surname":"Vale"}]}
                    ]}
                    """)
            };
        }
    }

    private sealed class TestAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var id = Request.Headers["X-Test-User"].ToString();
            if (string.IsNullOrEmpty(id)) return Task.FromResult(AuthenticateResult.NoResult());
            var principal = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, id), new Claim(ClaimTypes.Name, id),
                new Claim(ClaimTypes.Role, id == "officer" ? "Officer" : "Member")], "Test"));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, "Test")));
        }
    }
}
