using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Fossegrim.Core.Logins;

/// <summary>
/// Use cases: sign in to the web interface with the name and the password of an account, and change them. The admin may do
/// everything; the operator may control the music, once the admin has given the account a password.
/// </summary>
public sealed class LoginService(ILoginStore store, TimeProvider time)
{
	/// <summary>The name of the admin until someone changes it.</summary>
	public const string FirstName = "admin";

	public const string OperatorName = "operator";

	public const int MaxNameLength = 64;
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

	// The failed attempts within the last window, oldest first. Guarded by the gate. The times are monotonic, so that
	// setting the system clock does not change the pause.
	private readonly Queue<(string Address, long At)> failures = new();

	public bool HasPassword(AccountRole role) => store.LoadAccount(role) is not null;

	public string NameOf(AccountRole role) => store.LoadAccount(role)?.Name ?? (role == AccountRole.Admin ? FirstName : OperatorName);

	/// <summary>One password is looked at after the other, which also keeps guessing from using up the processor.</summary>
	/// <param name="address">Where the request comes from; only used to tell who guesses.</param>
	public SignInResult SignIn(string name, string password, string address)
	{
		lock (gate)
		{
			if (store.LoadAccount(AccountRole.Admin) is not { } admin)
				return new SignInResult.NoPassword();
			// The password of an unknown name is compared with that of the admin, see Check.
			var account = store.LoadAccount(AccountRole.Operator) is { } other && !IsNameOf(admin, name) && IsNameOf(other, name) ? other : admin;
			if (Check(account, name, password, address) is { } failed)
				return failed;
			var now = time.GetUtcNow();
			var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
			store.RemoveUnusedSince(now - Lifetime);
			store.Add(HashOf(token), account.Role, now);
			return new SignInResult.SignedIn(token);
		}
	}

	/// <summary>The account whose login the token stands for; <c>null</c> when there is none, or it has ended.</summary>
	public AccountRole? SignedInAs(string token)
	{
		var hash = HashOf(token);
		var now = time.GetUtcNow();
		if (store.Find(hash) is not var (role, lastUse) || now - lastUse >= Lifetime)
			return null;
		if (now - lastUse >= UseStep)
			store.SaveUse(hash, now);
		return role;
	}

	public void SignOut(string token) => store.Remove(HashOf(token));

	/// <summary>Changes the account of the admin for someone who knows its password. All its logins end; the answer is a new one.</summary>
	/// <param name="name">The new name; <c>null</c> to keep the old one.</param>
	/// <param name="password">The new password; <c>null</c> to keep the old one.</param>
	public SignInResult ChangeAccount(string current, string? name, string? password, string address)
	{
		lock (gate)
		{
			if (store.LoadAccount(AccountRole.Admin) is not { } account)
				return new SignInResult.NoPassword();
			if (Check(account, account.Name, current, address) is { } failed)
				return failed;
			name = name is null ? account.Name : name.Trim();
			if (name.Length is 0 or > MaxNameLength || name.Any(char.IsControl))
				return new SignInResult.InvalidName();
			if (IsSameName(name, OperatorName))
				return new SignInResult.NameTaken();
			if (password is not null && !IsAllowed(password))
				return new SignInResult.InvalidPassword();
			store.Save(new Account(AccountRole.Admin, name, password is null ? account.PasswordHash : PasswordHash.Of(password)));
			return SignIn(name, password ?? current, address);
		}
	}

	/// <summary>
	/// Sets a password without asking for the old one: that of the operator for the admin, and any for whoever may open the
	/// data of the server. All logins of the account end.
	/// </summary>
	/// <returns>Whether the password has an allowed length; otherwise nothing changes.</returns>
	public bool SetPassword(AccountRole role, string password)
	{
		if (!IsAllowed(password))
			return false;
		store.Save(new Account(role, NameOf(role), PasswordHash.Of(password)));
		return true;
	}

	/// <summary>Sets a random password that is easy to type, and returns it.</summary>
	public string SetRandomPassword(AccountRole role)
	{
		// No characters that look alike. Four groups of four from 31 characters are 79 bits.
		var characters = RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 16);
		var password = string.Join('-', characters.Chunk(4).Select(group => new string(group)));
		SetPassword(role, password);
		return password;
	}

	private static bool IsNameOf(Account account, string name) => IsSameName(name.Trim(), account.Name);

	// As a phone may write it.
	private static bool IsSameName(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

	private static bool IsAllowed(string password) => password.Length is >= MinPasswordLength and <= MaxPasswordLength;

	/// <returns>Why this does not count; <c>null</c> when both are right.</returns>
	private SignInResult? Check(Account account, string name, string password, string address)
	{
		if (PauseLeft(address) is { } pause)
			return new SignInResult.Paused(pause);
		// The password is looked at in any case: a quick answer would tell that the name is wrong.
		var isPassword = password.Length <= MaxPasswordLength && PasswordHash.Matches(password, account.PasswordHash);
		if (isPassword && IsNameOf(account, name))
			return null;
		failures.Enqueue((address, time.GetTimestamp()));
		return new SignInResult.Wrong();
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

	/// <summary>The name or the password is wrong; which of them is not told.</summary>
	public sealed record Wrong : SignInResult;

	/// <summary>Too many failed attempts in a short time. This one was not looked at.</summary>
	public sealed record Paused(TimeSpan RetryAfter) : SignInResult;

	/// <summary>Nobody has set a password yet, so nobody can sign in.</summary>
	public sealed record NoPassword : SignInResult;

	/// <summary>The new name is empty, too long or has characters that cannot be typed. Nothing was changed.</summary>
	public sealed record InvalidName : SignInResult;

	/// <summary>The new name is that of the other account. Nothing was changed.</summary>
	public sealed record NameTaken : SignInResult;

	/// <summary>The new password is too short or too long. Nothing was changed.</summary>
	public sealed record InvalidPassword : SignInResult;
}
