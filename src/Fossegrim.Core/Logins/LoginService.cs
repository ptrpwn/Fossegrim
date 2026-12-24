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
	private const int FailuresOfOne = 5;
	private const int FailuresOfStrangers = 50;

	private readonly Lock gate = new();

	// The failed attempts within the last window, oldest first. Guarded by the gate. The times are monotonic, so that
	// setting the system clock does not change the pause.
	private readonly Queue<(string Who, bool IsStranger, long At)> failures = new();

	public bool HasPassword(AccountRole role) => store.LoadAccount(role) is not null;

	public string NameOf(AccountRole role) => store.LoadAccount(role)?.Name ?? (role == AccountRole.Admin ? FirstName : OperatorName);

	/// <summary>One password is looked at after the other, which also keeps guessing from using up the processor.</summary>
	public SignInResult SignIn(string name, string password, Visitor visitor)
	{
		lock (gate)
		{
			if (store.LoadAccount(AccountRole.Admin) is not { } admin)
				return new SignInResult.NoPassword();
			// The password of an unknown name is compared with that of the admin, see Check.
			var account = store.LoadAccount(AccountRole.Operator) is { } other && !IsNameOf(admin, name) && IsNameOf(other, name) ? other : admin;
			return Check(account, name, password, visitor) ?? NewLogin(account, visitor);
		}
	}

	/// <summary>The account whose login the token stands for; <c>null</c> when there is none, or it has ended.</summary>
	public AccountRole? SignedInAs(string token) => Find(HashOf(token))?.Role;

	/// <summary>Like <see cref="SignedInAs"/>, for a request with this login, which makes it last longer.</summary>
	/// <param name="isExtended">Whether its <see cref="Lifetime"/> starts anew, which the browser has to know as well.</param>
	public AccountRole? Use(string token, out bool isExtended)
	{
		var hash = HashOf(token);
		var login = Find(hash);
		var now = time.GetUtcNow();
		isExtended = login is not null && now - login.LastUse >= UseStep;
		if (isExtended)
			store.SaveUse(hash, now);
		return login?.Role;
	}

	public void SignOut(string token) => store.Remove(HashOf(token));

	/// <summary>Changes the account of the admin for someone who knows its password. All its logins end; the answer is a new one.</summary>
	/// <param name="name">The new name; <c>null</c> to keep the old one.</param>
	/// <param name="password">The new password; <c>null</c> to keep the old one.</param>
	public SignInResult ChangeAccount(string current, string? name, string? password, Visitor visitor)
	{
		lock (gate)
		{
			if (store.LoadAccount(AccountRole.Admin) is not { } account)
				return new SignInResult.NoPassword();
			if (Check(account, account.Name, current, visitor) is { } failed)
				return failed;
			name = name is null ? account.Name : name.Trim();
			if (name.Length is 0 or > MaxNameLength || name.Any(char.IsControl))
				return new SignInResult.InvalidName();
			if (IsSameName(name, OperatorName))
				return new SignInResult.NameTaken();
			if (password is not null && !IsAllowed(password))
				return new SignInResult.InvalidPassword();
			var changed = new Account(AccountRole.Admin, name, password is null ? account.PasswordHash : PasswordHash.Of(password));
			store.Save(changed);
			return NewLogin(changed, visitor);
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

	private SignInResult.SignedIn NewLogin(Account account, Visitor visitor)
	{
		var now = time.GetUtcNow();
		var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
		store.RemoveUnusedSince(now - Lifetime);
		store.Add(HashOf(token), account.Role, now);
		return new SignInResult.SignedIn(token, KnownDevice(visitor, account) ?? NewDevice(account));
	}

	private static bool IsNameOf(Account account, string name) => IsSameName(name.Trim(), account.Name);

	// As a phone may write it.
	private static bool IsSameName(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

	private static bool IsAllowed(string password) => password.Length is >= MinPasswordLength and <= MaxPasswordLength;

	/// <returns>Why this does not count; <c>null</c> when both are right.</returns>
	private SignInResult? Check(Account account, string name, string password, Visitor visitor)
	{
		var device = KnownDevice(visitor, account);
		var (who, isStranger) = (device ?? visitor.Network, device is null);
		if (PauseLeft(who, isStranger) is { } pause)
			return new SignInResult.Paused(pause);
		// The password is looked at in any case: a quick answer would tell that the name is wrong.
		var isPassword = password.Length <= MaxPasswordLength && PasswordHash.Matches(password, account.PasswordHash);
		if (isPassword && IsNameOf(account, name))
			return null;
		failures.Enqueue((who, isStranger, time.GetTimestamp()));
		return new SignInResult.Wrong();
	}

	/// <summary>
	/// Whoever guesses has to wait, and when many do, all strangers together. A known browser only waits for its own
	/// failures, so that nobody can lock it out.
	/// </summary>
	private TimeSpan? PauseLeft(string who, bool isStranger)
	{
		while (failures.TryPeek(out var oldest) && time.GetElapsedTime(oldest.At) >= FailureWindow)
			failures.Dequeue();
		return Left(FailuresOfOne, failure => failure.Who == who)
			?? (isStranger ? Left(FailuresOfStrangers, failure => failure.IsStranger) : null);

		TimeSpan? Left(int allowed, Func<(string Who, bool IsStranger, long At), bool> counts) =>
			failures.Where(counts).ToList() is var those && those.Count >= allowed
				? FailureWindow - time.GetElapsedTime(those[^allowed].At)
				: null;
	}

	/// <summary>
	/// A mark for a browser that signed in, to know it again. It is no login. Made with what is stored of the password, so
	/// that nobody can invent one, and that it counts for this account only and ends with the password.
	/// </summary>
	private static string NewDevice(Account account)
	{
		var id = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
		return $"{id}.{SignatureOf(id, account)}";
	}

	/// <returns>What the browser showed; <c>null</c> when it never signed in to this account, or before the password changed.</returns>
	private static string? KnownDevice(Visitor visitor, Account account) =>
		visitor.Device is { } device && device.Split('.') is [var id, var signature]
		&& CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(signature), Encoding.UTF8.GetBytes(SignatureOf(id, account)))
			? device
			: null;

	private static string SignatureOf(string id, Account account) => Base64Url.EncodeToString(
		HMACSHA256.HashData(Encoding.UTF8.GetBytes(account.PasswordHash), Encoding.UTF8.GetBytes($"device {id}")));

	private Login? Find(string tokenHash) =>
		store.Find(tokenHash) is { } login && time.GetUtcNow() - login.LastUse < Lifetime ? login : null;

	private static string HashOf(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

/// <summary>Who wants to sign in; only used to tell who guesses.</summary>
/// <param name="Network">Where the request comes from.</param>
/// <param name="Device">What the browser got when it signed in before, or what it claims to be that; <c>null</c> for none.</param>
public sealed record Visitor(string Network, string? Device);

public abstract record SignInResult
{
	private SignInResult() { }

	/// <param name="Token">Stands for the login. Only this once is it known in clear text.</param>
	/// <param name="Device">For the next <see cref="Visitor"/> from this browser, also after signing out.</param>
	public sealed record SignedIn(string Token, string Device) : SignInResult;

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
