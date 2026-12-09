using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Cinema.Shared.Live;

namespace Cinema.Tests;

public class IpCertificateTests
{
    private static X509Certificate2 Cert(Action<SubjectAlternativeNameBuilder> names)
    {
        using var key = ECDsa.Create();
        var request = new CertificateRequest("CN=test", key, HashAlgorithmName.SHA256);
        var san = new SubjectAlternativeNameBuilder();
        names(san);
        request.CertificateExtensions.Add(san.Build());
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    [Fact]
    public void A_name_mismatch_is_accepted_only_for_the_IP_the_certificate_is_for()
    {
        using var ipCert = Cert(s => s.AddIpAddress(IPAddress.Parse("203.0.113.7")));
        Assert.True(IpCertificate.Accept("203.0.113.7", ipCert, SslPolicyErrors.RemoteCertificateNameMismatch));
        Assert.False(IpCertificate.Accept("203.0.113.8", ipCert, SslPolicyErrors.RemoteCertificateNameMismatch));
        // A host name is never matched here: only Wine's IP-address gap is covered.
        using var dnsCert = Cert(s => s.AddDnsName("example.org"));
        Assert.False(IpCertificate.Accept("example.org", dnsCert, SslPolicyErrors.RemoteCertificateNameMismatch));
        Assert.False(IpCertificate.Accept("203.0.113.7", dnsCert, SslPolicyErrors.RemoteCertificateNameMismatch));
    }

    [Fact]
    public void Chain_errors_and_missing_certificates_are_never_accepted()
    {
        using var ipCert = Cert(s => s.AddIpAddress(IPAddress.Parse("203.0.113.7")));
        Assert.False(IpCertificate.Accept("203.0.113.7", ipCert, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(IpCertificate.Accept("203.0.113.7", ipCert, SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch));
        Assert.False(IpCertificate.Accept("203.0.113.7", null, SslPolicyErrors.RemoteCertificateNameMismatch));
        Assert.False(IpCertificate.Accept("203.0.113.7", ipCert, SslPolicyErrors.RemoteCertificateNotAvailable));
        Assert.True(IpCertificate.Accept("anything", null, SslPolicyErrors.None));
    }

    [Fact]
    public void Failures_are_described_with_their_causes()
    {
        var e = new HttpRequestException("outer", new IOException("inner\nline"));
        Assert.Equal("HttpRequestException: outer ← IOException: inner line", IpCertificate.Describe(e));
    }
}
