using System.Globalization;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Cinema.Shared.Hosting;

/// <summary>What the router reports for one forwarded port (UPnP GetSpecificPortMappingEntry).</summary>
public sealed record RouterForward(string InternalClient, int InternalPort, string Description, bool Enabled, int LeaseSeconds);

/// <summary>What hosting does with a port, given what the router already forwards there (A93, A94).</summary>
public enum ForwardAction
{
    /// <summary>Nothing forwards this port: add ours.</summary>
    Add,
    /// <summary>A forward of ours from an earlier session (crash, power loss): delete it, then add ours.</summary>
    RemoveLeftoverThenAdd,
    /// <summary>Someone else's forward: leave it alone and do not host.</summary>
    Conflict,
}

/// <summary>
/// Router-forward rules that need no network (A93, A94): leases, leftovers from an earlier session,
/// and never touching a forward the player made themselves.
/// </summary>
public static class RouterForwards
{
    /// <summary>The description hosting gives its forwards; only forwards with it are ever deleted as leftovers.</summary>
    public const string Description = "Cinema host";

    /// <summary>Forwards expire after an hour unless renewed, so a crash or power loss cannot leave them open for good.</summary>
    public const int LeaseSeconds = 3600;

    /// <summary>How often a running host renews its forwards (well inside the lease).</summary>
    public static readonly TimeSpan RenewEvery = TimeSpan.FromMinutes(20);

    /// <summary>UPnP error: no forward for this port.</summary>
    public const int NoSuchEntry = 714;

    /// <summary>UPnP error: the router accepts only permanent forwards (lease 0).</summary>
    public const int OnlyPermanentLeasesSupported = 725;

    public static ForwardAction Decide(RouterForward? existing, string thisPc)
    {
        if (existing is null) return ForwardAction.Add;
        if (existing.InternalClient != thisPc) return ForwardAction.Conflict;
        return existing.Description == Description ? ForwardAction.RemoveLeftoverThenAdd : ForwardAction.Conflict;
    }

    /// <summary>Plain-language reason hosting will not take over a port that is already forwarded.</summary>
    public static string ConflictMessage(int port, ProtocolType protocol, RouterForward existing, string thisPc)
    {
        var where = existing.InternalClient == thisPc
            ? "this PC"
            : $"another device ({existing.InternalClient})";
        var named = existing.Description.Length > 0 ? $" (named \"{existing.Description}\")" : "";
        return $"Your router already sends {Proto(protocol)} port {port} to {where}{named}. "
            + "KittyCast will not change or remove it. To host from this PC, remove that forward in the router's settings "
            + "or stop the program that uses it, then try again.";
    }

    public static bool RenewDue(DateTime lastRenewUtc, DateTime nowUtc) => nowUtc - lastRenewUtc >= RenewEvery;

    /// <summary>Reads a GetSpecificPortMappingEntry answer; null when it has no internal client.</summary>
    public static RouterForward? ParseEntry(string soap)
    {
        string Field(string name) => Regex.Match(soap, $"<(?:\\w+:)?{name}>([^<]{{0,200}})<").Groups[1].Value.Trim();
        var client = Field("NewInternalClient");
        if (client.Length == 0) return null;
        int.TryParse(Field("NewInternalPort"), NumberStyles.None, CultureInfo.InvariantCulture, out var port);
        int.TryParse(Field("NewLeaseDuration"), NumberStyles.None, CultureInfo.InvariantCulture, out var lease);
        return new RouterForward(client, port, System.Net.WebUtility.HtmlDecode(Field("NewPortMappingDescription")),
            Field("NewEnabled") is "1" or "true", lease);
    }

    /// <summary>The UPnP error code in a SOAP fault, or 0 when there is none.</summary>
    public static int ParseErrorCode(string soapFault)
    {
        var m = Regex.Match(soapFault, @"<(?:\w+:)?errorCode>\s*(\d{1,4})\s*<");
        return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
    }

    public static string Proto(ProtocolType p) => p == ProtocolType.Udp ? "UDP" : "TCP";
}
