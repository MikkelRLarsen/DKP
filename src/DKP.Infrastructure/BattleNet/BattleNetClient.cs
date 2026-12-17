using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DKP.Application.Characters;

namespace DKP.Infrastructure.BattleNet;

public sealed class BattleNetSettings(string? clientId, string? clientSecret, string region)
{
    public const string TokenEndpoint = "https://oauth.battle.net/token";
    public bool IsEnabled => !string.IsNullOrWhiteSpace(clientId) && !string.IsNullOrWhiteSpace(clientSecret);
    public string? ClientId => clientId;
    public string? ClientSecret => clientSecret;
    public string Region => region;
}

public sealed class BattleNetClient(HttpClient http, BattleNetSettings settings)
{
    public async Task<IReadOnlyList<BattleNetCharacter>> GetRosterAsync(string token, CancellationToken ct)
    {
        var profileNamespace = $"profile-forever-{settings.Region}";
        using var request = ProfileRequest(settings.Region, "/profile/user/wow", token);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return [];
        response.EnsureSuccessStatusCode();
        if (response.Headers.TryGetValues("battlenet-namespace", out var namespaces) &&
            !namespaces.Contains(profileNamespace, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("Battle.net returned an unexpected character namespace.");

        var profile = await ReadAsync<AccountProfile>(response, ct);
        if (profile?.Accounts is null) throw new InvalidDataException("Battle.net returned an unexpected account profile.");
        return profile.Accounts.SelectMany(x => x.Characters ?? [])
            .Where(x => x.Id > 0 && ValidName(x.Name) && ValidName(x.Surname) && InNamespace(x.Link?.Href, profileNamespace))
            .Select(x => new BattleNetCharacter(x.Id, x.Name!.Trim(), x.Surname!.Trim()))
            .DistinctBy(x => x.Id)
            .DistinctBy(x => (x.FirstName.ToUpperInvariant(), x.LastName.ToUpperInvariant()))
            .OrderBy(x => x.FirstName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.LastName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public async Task<string> GetAppTokenAsync(CancellationToken ct)
    {
        using var request = TokenRequest(settings.ClientId!, settings.ClientSecret!, new() { ["grant_type"] = "client_credentials" });
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        var token = await ReadAsync<AppToken>(response, ct);
        return !string.IsNullOrWhiteSpace(token?.AccessToken)
            ? token.AccessToken
            : throw new InvalidDataException("Battle.net returned no application token.");
    }

    public async Task<bool> IsCharacterValidAsync(string region, long id, string first, string last, string token, CancellationToken ct)
    {
        var slug = Uri.EscapeDataString($"{first}-{last}".ToLowerInvariant());
        using var request = ProfileRequest(region, $"/profile/wow/character/{slug}/status", token);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return false;
        response.EnsureSuccessStatusCode();
        var status = await ReadAsync<CharacterStatus>(response, ct);
        return status is { IsValid: true } && status.Id == id;
    }

    public static HttpRequestMessage TokenRequest(string clientId, string clientSecret, Dictionary<string, string> parameters)
    {
        var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{clientSecret}"));
        var request = new HttpRequestMessage(HttpMethod.Post, BattleNetSettings.TokenEndpoint)
        {
            Content = new FormUrlEncodedContent(parameters)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
        return request;
    }

    private static HttpRequestMessage ProfileRequest(string region, string path, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://{region}.api.blizzard.com{path}?namespace=profile-forever-{region}&locale=en_US");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private static bool ValidName(string? name) => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= 64;

    private static bool InNamespace(string? href, string profileNamespace)
        => href is null || (Uri.TryCreate(href, UriKind.Absolute, out var uri) &&
            uri.Query.TrimStart('?').Split('&').Contains($"namespace={profileNamespace}", StringComparer.OrdinalIgnoreCase));

    private static async Task<T?> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonSerializer.DeserializeAsync<T>(stream, cancellationToken: ct);
    }

    private sealed record AccountProfile([property: JsonPropertyName("wow_accounts")] WowAccount[]? Accounts);
    private sealed record WowAccount([property: JsonPropertyName("characters")] ProfileCharacter[]? Characters);
    private sealed record ProfileCharacter(
        [property: JsonPropertyName("id")] long Id,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("surname")] string? Surname,
        [property: JsonPropertyName("character")] CharacterLink? Link);
    private sealed record CharacterLink([property: JsonPropertyName("href")] string? Href);
    private sealed record AppToken([property: JsonPropertyName("access_token")] string? AccessToken);
    private sealed record CharacterStatus([property: JsonPropertyName("id")] long Id, [property: JsonPropertyName("is_valid")] bool IsValid);
}
