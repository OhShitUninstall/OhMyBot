using System.Net;
using System.Text.Json;

namespace Osu.QQBot.Game;

internal sealed class GameClient(HttpClient http, string appId, string botToken)
{
    private const string ServiceHeader = "X-QQ-Bot-Token";
    private const int MaxResponseBytes = 1024 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);

    public static HttpClient CreateHttpClient(string? server)
    {
        if (!Uri.TryCreate(server, UriKind.Absolute, out var origin) ||
            (origin.Scheme != Uri.UriSchemeHttps && !(origin.IsLoopback && origin.Scheme == Uri.UriSchemeHttp)) ||
            origin.UserInfo.Length != 0 || origin.AbsolutePath != "/" || origin.Query.Length != 0 || origin.Fragment.Length != 0)
        {
            throw new InvalidOperationException("Set OSU_SERVER_URL to an HTTPS origin or a loopback HTTP origin.");
        }

        return new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        })
        {
            BaseAddress = origin, MaxResponseContentBufferSize = MaxResponseBytes, Timeout = RequestTimeout
        };
    }

    public async Task<PlayerProfile> ProfileAsync(int userId, CancellationToken token)
    {
        var profile = await ReadAsync<PlayerProfile>($"api/v3/users/{userId}/profile", token);
        if (profile.User?.Id != userId || string.IsNullOrWhiteSpace(profile.User.Nickname) || profile.BestScores?.Items is null)
        {
            throw new InvalidDataException("Invalid player profile.");
        }

        if (profile.User.IsBanned) throw new GameApiException("player_not_found");
        return profile;
    }

    public Task<MostPlayed> MostAsync(int userId, CancellationToken token) =>
        ReadAsync<MostPlayed>($"api/v3/users/{userId}/most-played", token);

    public Task<LinkedPlayer> BindAsync(string openId, string code, CancellationToken token) =>
        ForSenderAsync("bind", new { appId, openId, code }, token);

    public Task<LinkedPlayer> MeAsync(string openId, CancellationToken token) =>
        ForSenderAsync("me", new { appId, openId }, token);

    public Task<LinkedPlayer> RecentAsync(string openId, bool passedOnly, CancellationToken token) =>
        ForSenderAsync("recent", new { appId, openId, passedOnly }, token);

    private async Task<T> ReadAsync<T>(string path, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        return await SendAsync<T>(request, token);
    }

    private async Task<LinkedPlayer> ForSenderAsync<T>(string operation, T body, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(botToken)) throw new GameApiException("qq_not_configured");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"api/v3/auth/qq/{operation}") { Content = JsonContent.Create(body) };
        request.Headers.Add(ServiceHeader, botToken);
        var player = await SendAsync<LinkedPlayer>(request, token);
        if (player.UserId <= 0 || player.Status is not ("waiting" or "approved" or "registered" or "rejected"))
        {
            throw new InvalidDataException("Invalid account response.");
        }

        return player;
    }

    private async Task<T> SendAsync<T>(HttpRequestMessage request, CancellationToken token)
    {
        using var response = await http.SendAsync(request, token);
        if (response.StatusCode == HttpStatusCode.TooManyRequests) throw new GameApiException("rate_limited");
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadFromJsonAsync<ApiError>(token);
            throw new GameApiException(error?.Code);
        }

        return await response.Content.ReadFromJsonAsync<T>(token) ?? throw new JsonException("Missing API response.");
    }

    private sealed record ApiError(string? Code);
}
