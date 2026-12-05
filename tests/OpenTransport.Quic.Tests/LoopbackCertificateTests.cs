using System;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace OpenTransport.Quic.Tests;

/// <summary>
/// The first-party loopback certificate (Section G): it carries the names the caller will connect as, never a fixed
/// <c>localhost</c>, and it is made anew for every run.
/// </summary>
public sealed class LoopbackCertificateTests
{
    // The longest validity a browser accepts for serverCertificateHashes is 14 days
    private static readonly TimeSpan s_browserPinLimit = TimeSpan.FromDays(14);

    [Test]
    public async Task TheSubjectAndTheAlternativeNamesAreTheNamesTheCallerPassed()
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create(
            ["127.0.0.1", "session-a.local", "::1"],
            TimeSpan.FromDays(1)
        );

        X509SubjectAlternativeNameExtension names = SubjectAlternativeNames(certificate);

        await Assert.That(names.EnumerateDnsNames().ToArray()).IsEquivalentTo(["session-a.local"]);
        await Assert
            .That(names.EnumerateIPAddresses().Select(address => address.ToString()).ToArray())
            .IsEquivalentTo(["127.0.0.1", "::1"]);
        await Assert
            .That(certificate.GetNameInfo(X509NameType.SimpleName, false))
            .IsEqualTo("127.0.0.1");
    }

    [Test]
    public async Task ADnsNameIsTheSubjectWhenItIsTheFirstNamePassed()
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create(
            ["session-b.local", "127.0.0.1"],
            TimeSpan.FromDays(1)
        );

        await Assert
            .That(certificate.GetNameInfo(X509NameType.SimpleName, false))
            .IsEqualTo("session-b.local");
        await Assert.That(certificate.Subject).IsEqualTo("CN=session-b.local");
    }

    [Test]
    public async Task NoNameIsAddedThatTheCallerDidNotPass()
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create(
            ["session-c.local"],
            TimeSpan.FromDays(1)
        );

        X509SubjectAlternativeNameExtension names = SubjectAlternativeNames(certificate);

        await Assert.That(names.EnumerateDnsNames().ToArray()).IsEquivalentTo(["session-c.local"]);
        await Assert.That(names.EnumerateIPAddresses().Any()).IsFalse();
    }

    [Test]
    public async Task TheDefaultCertificateIsForTheLoopbackAddressAndNotForLocalhost()
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();

        X509SubjectAlternativeNameExtension names = SubjectAlternativeNames(certificate);

        await Assert.That(names.EnumerateDnsNames().Any()).IsFalse();
        await Assert
            .That(names.EnumerateIPAddresses().Select(address => address.ToString()).ToArray())
            .IsEquivalentTo([IPAddress.Loopback.ToString()]);
        await Assert.That(certificate.Subject).IsEqualTo("CN=" + IPAddress.Loopback);
        await Assert.That(certificate.Subject).DoesNotContain("localhost");
    }

    [Test]
    public async Task ASubjectThatIsNotAPlainNameIsEscapedAndNotParsed()
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create(
            ["a.local, CN=b.local"],
            TimeSpan.FromDays(1)
        );

        await Assert
            .That(certificate.GetNameInfo(X509NameType.SimpleName, false))
            .IsEqualTo("a.local, CN=b.local");
        await Assert
            .That(certificate.SubjectName.EnumerateRelativeDistinguishedNames().Count())
            .IsEqualTo(1);
    }

    [Test]
    public async Task TheCertificateIsAnEcdsaP256CertificateThatABrowserCanPinByHash()
    {
        TimeSpan validity = TimeSpan.FromDays(13);
        using X509Certificate2 certificate = LoopbackCertificate.Create(["127.0.0.1"], validity);

        using ECDsa? key = certificate.GetECDsaPublicKey();

        await Assert.That(key).IsNotNull();
        // 1.2.840.10045.3.1.7 is secp256r1, the curve a browser accepts for serverCertificateHashes
        await Assert
            .That(key!.ExportParameters(false).Curve.Oid.Value)
            .IsEqualTo("1.2.840.10045.3.1.7");
        await Assert.That(certificate.HasPrivateKey).IsTrue();
        await Assert
            .That(certificate.NotAfter - certificate.NotBefore)
            .IsLessThanOrEqualTo(s_browserPinLimit);
        await Assert.That(certificate.NotBefore).IsLessThan(DateTime.Now);
        await Assert.That(certificate.NotAfter).IsGreaterThan(DateTime.Now.AddDays(12));
    }

    [Test]
    public async Task TheDefaultValidityIsOneDayAndWithinTheBrowserLimit()
    {
        using X509Certificate2 certificate = LoopbackCertificate.Create();

        await Assert
            .That(certificate.NotAfter - certificate.NotBefore)
            .IsLessThanOrEqualTo(s_browserPinLimit);
        await Assert.That(certificate.NotAfter).IsLessThan(DateTime.Now.AddDays(2));
    }

    [Test]
    public async Task EveryCallMakesANewKeyAndANewCertificate()
    {
        using X509Certificate2 first = LoopbackCertificate.Create();
        using X509Certificate2 second = LoopbackCertificate.Create();

        await Assert
            .That(LoopbackCertificate.Thumbprint(first))
            .IsNotEquivalentTo(LoopbackCertificate.Thumbprint(second));
        await Assert.That(first.GetPublicKey()).IsNotEquivalentTo(second.GetPublicKey());
    }

    [Test]
    public async Task NoNamesAndNoValidityAreRefused()
    {
        await Assert
            .That(() => LoopbackCertificate.Create([], TimeSpan.FromDays(1)))
            .Throws<ArgumentException>();
        await Assert
            .That(() => LoopbackCertificate.Create(["127.0.0.1"], TimeSpan.Zero))
            .Throws<ArgumentOutOfRangeException>();
        await Assert
            .That(() => LoopbackCertificate.Create([""], TimeSpan.FromDays(1)))
            .Throws<ArgumentException>();
    }

    private static X509SubjectAlternativeNameExtension SubjectAlternativeNames(
        X509Certificate2 certificate
    )
    {
        X509Extension extension = certificate.Extensions.Single(e => e.Oid?.Value == "2.5.29.17");
        return new X509SubjectAlternativeNameExtension(extension.RawData, extension.Critical);
    }
}
