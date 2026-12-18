using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Fossegrim.Core.Logins;

/// <summary>
/// Use cases: sign in to the web interface with its one password, and change it. Whoever is signed in may do everything.
/// </summary>
public sealed class LoginService(ILoginStore store, TimeProvider time)
{
	public const int MinPasswordLength = 8;
	public const int MaxPasswordLength = 256;

	/// <summary>A login that nobody used for so long has ended.</summary>
	public static readonly TimeSpan Lifetime = TimeSpan.FromDays(90);

	/// <summary>How exactly the last use is kept, so that not every request writes to the disk.</summary>
	private static readonly TimeSpan UseStep = TimeSpan.FromHours(12);

	private static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(1);
	private const int FailuresOfOneAddress = 5;
	private const int FailuresOfAll = 50;

	private readonly Lock gate = new();

	// The wrong passwords within the last window, oldest first. Guarded by the gate. The times are monotonic, so that
	// setting the system clock does not change the pause.
	private readonly Queue<(string Address, long At)> failures = new();

	public bool HasPassword => store.LoadPasswordHash() is not null;

	/// <summary>One password is looked at after the other, which also keeps guessing from using up the processor.</summary>
	/// <param name="address">Where the request comes from; only used to tell who guesses.</param>
	public SignInResult SignIn(string password, string address)
	{
		lock (gate)
		{
			if (Check(password, address) is { } failed)
				return failed;
			var now = time.GetUtcNow();
			var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
			store.RemoveUnusedSince(now - Lifetime);
			store.Add(HashOf(token), now);
			return new SignInResult.SignedIn(token);
		}
	}

	/// <summary>Whether the token stands for a login that has not ended.</summary>
	public bool IsSignedIn(string token)
	{
		var hash = HashOf(token);
		var now = time.GetUtcNow();
		if (store.LastUse(hash) is not { } lastUse || now - lastUse >= Lifetime)
			return false;
		if (now - lastUse >= UseStep)
			store.SaveUse(hash, now);
		return true;
	}

	public void SignOut(string token) => store.Remove(HashOf(token));

	/// <summary>Changes the password for someone who knows the old one. All logins end; the answer is a new one.</summary>
	public SignInResult ChangePassword(string current, string changed, string address)
	{
		lock (gate)
		{
			if (Check(current, address) is { } failed)
				return failed;
			return SetPassword(changed) ? SignIn(changed, address) : new SignInResult.InvalidPassword();
		}
	}

	/// <summary>Sets the password without asking for the old one, for whoever may open the data of the server. All logins end.</summary>
	/// <returns>Whether the password has an allowed length; otherwise nothing changes.</returns>
	public bool SetPassword(string password)
	{
		if (password.Length is < MinPasswordLength or > MaxPasswordLength)
			return false;
		store.SavePassword(PasswordHash.Of(password));
		return true;
	}

	/// <summary>Sets a random password that is easy to type, and returns it.</summary>
	public string SetRandomPassword()
	{
		// No characters that look alike. Four groups of four from 31 characters are 79 bits.
		var characters = RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 16);
		var password = string.Join('-', characters.Chunk(4).Select(group => new string(group)));
		SetPassword(password);
		return password;
	}

	/// <returns>Why the password does not count; <c>null</c> when it is right.</returns>
	private SignInResult? Check(string password, string address)
	{
		if (store.LoadPasswordHash() is not { } stored)
			return new SignInResult.NoPassword();
		if (PauseLeft(address) is { } pause)
			return new SignInResult.Paused(pause);
		if (password.Length <= MaxPasswordLength && PasswordHash.Matches(password, stored))
			return null;
		failures.Enqueue((address, time.GetTimestamp()));
		return new SignInResult.WrongPassword();
	}

	private TimeSpan? PauseLeft(string address)
	{
		while (failures.TryPeek(out var oldest) && time.GetElapsedTime(oldest.At) >= FailureWindow)
			failures.Dequeue();
		var own = failures.Where(failure => failure.Address == address).ToList();
		return own.Count >= FailuresOfOneAddress ? Left(own[^FailuresOfOneAddress].At)
			: failures.Count >= FailuresOfAll ? Left(failures.Peek().At)
			: null;

		TimeSpan Left(long since) => FailureWindow - time.GetElapsedTime(since);
	}

	private static string HashOf(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

public abstract record SignInResult
{
	private SignInResult() { }

	/// <param name="Token">Stands for the login. Only this once is it known in clear text.</param>
	public sealed record SignedIn(string Token) : SignInResult;

	public sealed record WrongPassword : SignInResult;

	/// <summary>Too many wrong passwords in a short time. The password was not looked at.</summary>
	public sealed record Paused(TimeSpan RetryAfter) : SignInResult;

	/// <summary>Nobody has set a password yet, so nobody can sign in.</summary>
	public sealed record NoPassword : SignInResult;

	/// <summary>The new password is too short or too long. Nothing was changed.</summary>
	public sealed record InvalidPassword : SignInResult;
}
