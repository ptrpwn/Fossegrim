using System.Text.Json.Serialization;

namespace Fossegrim.Contracts;

/// <summary>
/// Body of <c>POST /api/v1/login</c>. The answer sets a cookie that stands for the login from then on; a wrong password is
/// <c>403</c>, and too many of them <c>429</c> with the header <c>Retry-After</c>.
/// </summary>
public sealed record LoginRequest(string? Password);

/// <summary>Body of <c>PUT /api/v1/password</c>. Every other login ends.</summary>
/// <param name="New">At least 8 characters.</param>
public sealed record PasswordRequest([property: JsonRequired] string Current, [property: JsonRequired] string New);

/// <summary>One entry of <c>GET /api/v1/bots/{id}/search</c>.</summary>
/// <param name="Duration"><c>null</c> for live streams.</param>
public sealed record SearchResult(string Title, string Link, TimeSpan? Duration);
