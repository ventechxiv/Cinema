using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Cinema.Capture;

/// <summary>A167: LiveKit's RoomService call that takes someone out of a room, with the broadcaster's own pass (it carries roomAdmin).</summary>
internal static class RoomAdmin
{
    // No proxy, like the LiveKit client itself; no redirects, so the pass only ever goes to the host's own server.
    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(5) };

    /// <summary>Null when they are out (or had already left), otherwise why not.</summary>
    public static async Task<string?> RemoveAsync(string serverUrl, string token, string room, string identity)
    {
        try
        {
            var server = new Uri(serverUrl);
            var uri = new UriBuilder(server) { Scheme = server.Scheme is "wss" or "https" ? "https" : "http", Port = server.Port,
                Path = server.AbsolutePath.TrimEnd('/') + "/twirp/livekit.RoomService/RemoveParticipant" }.Uri;
            using var request = new HttpRequestMessage(HttpMethod.Post, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            request.Content = new StringContent(JsonSerializer.Serialize(new { room, identity }), Encoding.UTF8, "application/json");
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            return response.StatusCode switch
            {
                HttpStatusCode.OK => null,
                // A168: LiveKit says not_found when they had already left; any other 404 means the request never got to it.
                HttpStatusCode.NotFound when (await ReadStartAsync(response)).Contains("\"not_found\"", StringComparison.Ordinal) => null,
                HttpStatusCode.NotFound => "The server does not offer removing people.",
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "The server refused. Stop the broadcast, go live again and retry.",
                var code => $"The server answered with an error ({(int)code}).",
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or UriFormatException)
        {
            Log.Warn($"Removing a guest failed ({ex.GetType().Name}).");
            return "The server did not answer.";
        }
    }

    private static async Task<string> ReadStartAsync(HttpResponseMessage response)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var body = await response.Content.ReadAsStreamAsync(limit.Token);
        var buffer = new byte[512];
        return Encoding.UTF8.GetString(buffer, 0, await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, limit.Token));
    }
}
