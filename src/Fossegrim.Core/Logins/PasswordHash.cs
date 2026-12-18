using System.Globalization;
using System.Security.Cryptography;

namespace Fossegrim.Core.Logins;

/// <summary>A password as it is stored: salted and slow to guess. The text names its own parameters, so that they can change.</summary>
internal static class PasswordHash
{
	private const string Algorithm = "pbkdf2-sha512";
	private const int Iterations = 210_000;
	private const int SaltLength = 16;
	private const int HashLength = 32;

	public static string Of(string password)
	{
		var salt = RandomNumberGenerator.GetBytes(SaltLength);
		return string.Join('$', Algorithm, Iterations.ToString(CultureInfo.InvariantCulture),
			Convert.ToBase64String(salt), Convert.ToBase64String(Derive(password, salt, Iterations, HashLength)));
	}

	public static bool Matches(string password, string stored)
	{
		if (stored.Split('$') is not [Algorithm, var iterations, var salt, var hash])
			throw new InvalidOperationException("The stored password has an unknown form.");
		var expected = Convert.FromBase64String(hash);
		var actual = Derive(password, Convert.FromBase64String(salt), int.Parse(iterations, CultureInfo.InvariantCulture), expected.Length);
		return CryptographicOperations.FixedTimeEquals(actual, expected);
	}

	private static byte[] Derive(string password, byte[] salt, int iterations, int length) =>
		Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA512, length);
}
