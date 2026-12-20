using Cinema.Shared.Live;

namespace Cinema.Plugin;

/// <summary>
/// HTTP for asking a host's server (room-code joins, A104 live status): never follows a redirect (the room
/// password goes only to the address in the code), reads at most 64 KB, and also accepts an IP-address
/// certificate that Wine's check refuses by name only (A83).
/// </summary>
internal static class SafeHttp
{
    public static HttpClient Create(TimeSpan timeout, string purpose, Action<string>? log) => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        ServerCertificateCustomValidationCallback = (request, cert, _, errors) =>
        {
            var ok = IpCertificate.Accept(request.RequestUri?.Host ?? "", cert, errors);
            if (errors != System.Net.Security.SslPolicyErrors.None)
                log?.Invoke($"{purpose}: the certificate check reported {errors}; {(ok ? "accepted: it is valid for this IP address" : "refused")}.");
            return ok;
        },
    }) { Timeout = timeout, MaxResponseContentBufferSize = 64 * 1024 };
}
