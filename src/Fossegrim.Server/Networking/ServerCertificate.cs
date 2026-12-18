using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Fossegrim.Server.Storage;

namespace Fossegrim.Server.Networking;

/// <summary>The self-signed certificate of this server. Nobody vouches for it, so browsers warn about it once.</summary>
internal sealed class ServerCertificate(SecretFiles secrets, TimeProvider time) : IDisposable
{
	// Certificate and private key in one file, so that they always belong together.
	private const string SecretName = "server-certificate.pfx";
	private const int YearsValid = 10;
	private const string ServerAuthentication = "1.3.6.1.5.5.7.3.1";

	private readonly Lazy<X509Certificate2> certificate = new(() => Load(secrets));

	/// <summary>Never replaces a certificate: browsers would warn again.</summary>
	public void CreateIfMissing()
	{
		if (secrets.Read(SecretName) is not null)
			return;
		using var created = Create();
		secrets.Write(SecretName, created.Export(X509ContentType.Pkcs12));
	}

	public X509Certificate2 Certificate => certificate.Value;

	public void Dispose()
	{
		if (certificate.IsValueCreated)
			certificate.Value.Dispose();
	}

	private static X509Certificate2 Load(SecretFiles secrets)
	{
		try
		{
			return X509CertificateLoader.LoadPkcs12(secrets.Read(SecretName) ?? [], password: null);
		}
		catch (CryptographicException)
		{
			throw new CommandException(
				$"The certificate in {secrets.PathOf(SecretName)} cannot be read. Restore it from a backup, or delete it and "
				+ "start the server again: it then creates a new one.");
		}
	}

	private X509Certificate2 Create()
	{
		using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
		var request = new CertificateRequest("CN=Fossegrim", key, HashAlgorithmName.SHA256);
		request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, critical: true));
		request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
		request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ServerAuthentication)], critical: false));
		var now = time.GetUtcNow();
		return request.CreateSelfSigned(now, now.AddYears(YearsValid));
	}
}
