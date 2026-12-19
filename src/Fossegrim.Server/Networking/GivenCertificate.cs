using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Fossegrim.Server.Configuration;

namespace Fossegrim.Server.Networking;

/// <summary>
/// A certificate from outside, such as one of Let's Encrypt, in the two files that certbot writes. Those last only a few
/// months, so a renewed one is taken over while the server runs. One that cannot be used changes nothing.
/// </summary>
internal sealed partial class GivenCertificate(ServerOptions options, TimeProvider time, ILogger<GivenCertificate> logger)
{
	/// <summary>How long a renewed certificate may go unnoticed.</summary>
	public static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(1);

	private readonly Lock gate = new();

	// All guarded by the gate.
	private (string Certificate, string Key) tried;
	private long triedAt;
	private SslStreamCertificateContext? current;

	/// <summary>The certificate for a new connection, with the ones in between that lead to its issuer.</summary>
	/// <exception cref="CommandException">There has been no usable one yet.</exception>
	public SslStreamCertificateContext Current
	{
		get
		{
			lock (gate)
			{
				if (current is null)
					return current = First();
				if (time.GetElapsedTime(triedAt) >= CheckInterval)
					TakeOverRenewed(current);
				return current;
			}
		}
	}

	/// <summary>The name that people open in their browser; <c>null</c> if the certificate has none.</summary>
	public string? HostName => Current.TargetCertificate.Extensions.OfType<X509SubjectAlternativeNameExtension>()
		.SelectMany(names => names.EnumerateDnsNames())
		.FirstOrDefault(name => !name.StartsWith('*'));

	private CertificateFiles Files => options.Certificate ?? throw new InvalidOperationException("No certificate is given.");

	private SslStreamCertificateContext First()
	{
		try
		{
			tried = Read();
			triedAt = time.GetTimestamp();
			return Load(tried);
		}
		catch (Exception e) when (IsUnusable(e))
		{
			throw new CommandException($"The certificate {Files.Certificate} with the key {Files.Key} cannot be used: {e.Message}");
		}
	}

	private void TakeOverRenewed(SslStreamCertificateContext old)
	{
		triedAt = time.GetTimestamp();
		try
		{
			var found = Read();
			if (found == tried)
				return;
			tried = found;
			current = Load(found);
			LogRenewed(current.TargetCertificate.NotAfter.ToUniversalTime());
		}
		catch (Exception e) when (IsUnusable(e))
		{
			current = old;
			LogUnusable(Files.Certificate, e.Message);
		}
	}

	private (string Certificate, string Key) Read() => (File.ReadAllText(Files.Certificate), File.ReadAllText(Files.Key));

	private static SslStreamCertificateContext Load((string Certificate, string Key) pem)
	{
		var all = new X509Certificate2Collection();
		all.ImportFromPem(pem.Certificate);
		return SslStreamCertificateContext.Create(X509Certificate2.CreateFromPem(pem.Certificate, pem.Key), all, offline: true);
	}

	private static bool IsUnusable(Exception e) =>
		e is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException;

	[LoggerMessage(LogLevel.Information, "The renewed certificate is in use. It is valid until {End:yyyy-MM-dd}")]
	private partial void LogRenewed(DateTime end);

	[LoggerMessage(LogLevel.Warning, "The certificate {File} has changed, but cannot be used: {Reason} The old one stays")]
	private partial void LogUnusable(string file, string reason);
}
