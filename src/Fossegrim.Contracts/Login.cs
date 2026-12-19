using System.Text.Json.Serialization;

namespace Fossegrim.Contracts;

/// <summary>
/// Body of <c>POST /api/v1/login</c>. The answer sets a cookie that stands for the login from then on; a wrong name or
/// password is <c>403</c>, and too many of them <c>429</c> with the header <c>Retry-After</c>.
/// </summary>
public sealed record LoginRequest(string? Name, string? Password);

/// <summary>Answer of <c>GET /api/v1/account</c>: who is signed in.</summary>
public sealed record AccountResponse(string Name, AccountRole Role);

[JsonConverter(typeof(JsonStringEnumConverter<AccountRole>))]
public enum AccountRole
{
	/// <summary>May do everything.</summary>
	[JsonStringEnumMemberName("admin")]
	Admin,

	/// <summary>May see the bots and control the music. Anything else is answered with <c>403</c>.</summary>
	[JsonStringEnumMemberName("operator")]
	Operator,
}

/// <summary>Body of <c>PUT /api/v1/account</c>, which changes the account of the admin. Every other login of it ends.</summary>
/// <param name="CurrentPassword">Has to be right, or nothing changes.</param>
/// <param name="Name">The new name; left out to keep the old one.</param>
/// <param name="Password">The new password, of at least 8 characters; left out to keep the old one.</param>
public sealed record AccountRequest([property: JsonRequired] string CurrentPassword, string? Name, string? Password);

/// <summary>Answer of <c>GET</c> and <c>PUT /api/v1/operator</c>, which are for the admin.</summary>
/// <param name="PasswordSet">Without a password, nobody can sign in as operator.</param>
public sealed record OperatorResponse(string Name, bool PasswordSet);

/// <summary>Body of <c>PUT /api/v1/operator</c>. Every login of the operator ends.</summary>
/// <param name="Password">The new password, of at least 8 characters.</param>
public sealed record OperatorRequest([property: JsonRequired] string Password);

/// <summary>One entry of <c>GET /api/v1/bots/{id}/search</c>.</summary>
/// <param name="Duration"><c>null</c> for live streams.</param>
public sealed record SearchResult(string Title, string Link, TimeSpan? Duration);
