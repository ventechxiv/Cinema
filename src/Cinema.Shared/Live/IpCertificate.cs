using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Cinema.Shared.Live;

/// <summary>
/// A83: Host from this PC serves a Let's Encrypt certificate issued for the public IP address. Under Wine
/// (Linux players), the system's certificate check does not match IP addresses, so it reports a name
/// mismatch for a certificate that is in fact valid. This check accepts exactly that case and nothing else:
/// the chain must be valid (no chain errors, certificate present), the address must be an IP literal, and
/// that IP must be in the certificate's subject alternative names.
/// </summary>
public static class IpCertificate
{
    public static bool Accept(string host, X509Certificate? certificate, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None) return true;
        if (errors != SslPolicyErrors.RemoteCertificateNameMismatch) return false;
        if (!IPAddress.TryParse(host.Trim('[', ']'), out var ip)) return false;
        if (certificate is null) return false;
        var cert = certificate as X509Certificate2 ?? new X509Certificate2(certificate);
        return CoversIp(cert, ip);
    }

    /// <summary>True when the certificate's subject alternative names list this IP address.</summary>
    public static bool CoversIp(X509Certificate2 cert, IPAddress ip)
    {
        foreach (var ext in cert.Extensions)
        {
            if (ext.Oid?.Value != "2.5.29.17") continue; // subject alternative name
            var san = ext as X509SubjectAlternativeNameExtension ?? new X509SubjectAlternativeNameExtension(ext.RawData, ext.Critical);
            if (san.EnumerateIPAddresses().Any(a => a.Equals(ip))) return true;
        }
        return false;
    }

    /// <summary>A short description of why a request failed, for the local log: the exception chain, trimmed.</summary>
    public static string Describe(Exception e)
    {
        var parts = new List<string>();
        for (var x = e; x is not null && parts.Count < 4; x = x.InnerException)
        {
            var msg = LiveText.HideAddresses(x.Message).Replace('\n', ' ').Replace('\r', ' ');
            if (msg.Length > 160) msg = msg[..160] + "…";
            parts.Add($"{x.GetType().Name}: {msg}");
        }
        return string.Join(" ← ", parts);
    }
}
