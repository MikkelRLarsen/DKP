using Discord;
using Discord.Interactions;
using Discord.WebSocket;
using DKP.DiscordBot;
using DKP.DiscordBot.modules;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DKP.UnitTest;

public sealed class DkpRequestModalTests
{
    [Theory]
    [InlineData("selected")]
    [InlineData("empty")]
    [InlineData("null")]
    [InlineData("omitted")]
    [InlineData("resolved")]
    public async Task Modal_acknowledges_privately_and_posts_the_selected_players_once(string selection)
    {
        using var client = new DiscordSocketClient(new DiscordSocketConfig { GatewayIntents = GatewayIntents.Guilds });
        using var interactions = new InteractionService(client.Rest, new InteractionServiceConfig { EnableAutocompleteHandlers = true });
        var http = new CaptureRequest();
        using var services = new ServiceCollection().AddLogging().AddSingleton(interactions)
            .AddSingleton(new DiscordBotSettings("", 1, 2, new Uri("https://localhost"), "", null, null, "forum", null, null, null, null, null))
            .AddSingleton(_ => new HttpClient(http)).AddSingleton<DkpApiClient>().BuildServiceProvider();
        await interactions.AddModulesAsync(typeof(DkpModule).Assembly, services);
        Assert.DoesNotContain(interactions.ModalCommands, x => x.Name == DkpRequestModal.Prefix + "*");
        var withPlayers = selection is "selected" or "resolved";
        string[]? ids = selection switch { "selected" => ["42", "73", "42"], "empty" => [], _ => null };
        IUser[]? users = selection == "resolved" ? [Stub.Of<IUser>(new { Id = 42UL }), Stub.Of<IUser>(new { Id = 73UL })] : null;
        var comment = withPlayers ? "Two runs" : "";
        var components = new List<IComponentInteractionData>
        {
            Stub.Of<IComponentInteractionData>(new { CustomId = "quantity", Type = ComponentType.SelectMenu, Values = new[] { "2" } })
        };
        if (selection != "omitted")
            components.Add(Stub.Of<IComponentInteractionData>(new { CustomId = "players", Type = ComponentType.UserSelect, Values = ids }));
        components.Add(Stub.Of<IComponentInteractionData>(new { CustomId = "comment", Type = ComponentType.TextInput, Value = comment }));
        var id = Guid.NewGuid();
        var data = Stub.Of<IModalInteractionData>(new { CustomId = DkpRequestModal.Prefix + id, Components = components, Users = users });
        var interaction = Stub.Of<IModalInteraction>(new { Data = data, User = Stub.Of<IUser>(new { Id = 13UL }), Id = 1UL });
        var stub = (Stub)interaction;
        http.Acknowledged = () => stub.PrivateReply;
        await DkpRequestModal.HandleAsync(interaction, services.GetRequiredService<DkpApiClient>(), NullLogger.Instance);
        Assert.True(http.WasPrivate);
        Assert.Equal(1, http.Calls);
        Assert.Equal(withPlayers ? "/api/bot/dkp/requests/multi" : "/api/bot/dkp/requests", http.Path);
        Assert.Equal(id, http.Body.GetProperty("presetId").GetGuid());
        Assert.Equal(2, http.Body.GetProperty("quantity").GetInt32());
        Assert.Equal(withPlayers ? new[] { "42", "73" } : [], http.Body.GetProperty("targetDiscordIds").Deserialize<string[]>());
        Assert.Equal(comment, http.Body.GetProperty("comment").GetString());
        Assert.Contains("Awaiting Officer review", stub.Response);
    }

    private sealed class CaptureRequest : HttpMessageHandler
    {
        public Func<bool> Acknowledged = () => false;
        public bool WasPrivate;
        public int Calls;
        public string? Path;
        public JsonElement Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            WasPrivate = Acknowledged();
            Path = request.RequestUri!.AbsolutePath;
            Body = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
            return new(System.Net.HttpStatusCode.OK) { Content = new StringContent("""[{"presetName":"Raid","amount":10}]""") };
        }
    }

    // Simulate Discord's input interfaces without logging into a guild.
    public class Stub : DispatchProxy
    {
        private object fields = null!;
        public static T Of<T>(object values) where T : class
        {
            var instance = Create<T, Stub>();
            ((Stub)(object)instance).fields = values;
            return instance;
        }

        public bool PrivateReply;
        public string? Response;
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == "RespondAsync")
            {
                PrivateReply = args![3] is true;
                return Task.CompletedTask;
            }
            if (method.Name == "ModifyOriginalResponseAsync")
            {
                var properties = new MessageProperties();
                ((Action<MessageProperties>)args![0]!)(properties);
                Response = properties.Content.Value;
                return Task.FromResult<IUserMessage>(null!);
            }
            return fields.GetType().GetProperty(method.Name[4..])?.GetValue(fields);
        }
    }

    [Theory]
    [InlineData(null, null, 10)]
    [InlineData(50, 40, 25)]
    [InlineData(5, 2, 2)]
    public void Modal_offers_remaining_quantity_and_optional_user_selection(int? limit, int? remaining, int options)
    {
        var id = Guid.NewGuid();
        var modal = DkpRequestModal.Build(new(id, "Raid", 10, "Attendance", 0, limit, remaining));
        Assert.Equal(DkpRequestModal.Prefix + id, modal.CustomId);
        var fields = modal.Component.Components.OfType<LabelComponent>().Select(x => x.Component).ToArray();
        var quantity = Assert.IsType<SelectMenuComponent>(fields[0]);
        Assert.Equal(Enumerable.Range(1, options).Select(x => x.ToString()), quantity.Options.Select(x => x.Value));
        Assert.True(quantity.Options.First().IsDefault);
        var players = Assert.IsType<SelectMenuComponent>(fields[1]);
        Assert.Equal(ComponentType.UserSelect, players.Type);
        Assert.Equal(0, players.MinValues);
        Assert.Equal(25, players.MaxValues);
        Assert.False(players.IsRequired);
        var comment = Assert.IsType<TextInputComponent>(fields[2]);
        Assert.Equal(500, comment.MaxLength);
    }
}
