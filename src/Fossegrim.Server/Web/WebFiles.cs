using System.Security.Cryptography;
using Microsoft.Net.Http.Headers;

namespace Fossegrim.Server.Web;

/// <summary>The pages of the web interface. They are part of the program, so that the server stays one file.</summary>
internal static class WebFiles
{
	/// <summary>Only what comes from this server runs in the page, and no other page can show it in a frame.</summary>
	private const string ContentSecurityPolicy =
		"default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'self'; "
		+ "form-action 'self'; base-uri 'none'; frame-ancestors 'none'";

	private static readonly IReadOnlyDictionary<string, string> ContentTypes = new Dictionary<string, string>
	{
		[".html"] = "text/html; charset=utf-8",
		[".css"] = "text/css; charset=utf-8",
		[".js"] = "text/javascript; charset=utf-8",
		[".svg"] = "image/svg+xml",
		[".woff2"] = "font/woff2",
	};

	/// <summary>The names of the files, as the project embeds them.</summary>
	private const string Prefix = "web/";

	public static void UseSecurityHeaders(this WebApplication app) => app.Use((context, next) =>
	{
		var headers = context.Response.Headers;
		headers.ContentSecurityPolicy = ContentSecurityPolicy;
		headers.XContentTypeOptions = "nosniff";
		headers["Referrer-Policy"] = "no-referrer";
		return next(context);
	});

	/// <summary>Anyone may load the pages; they show nothing without signing in.</summary>
	public static void MapWebFiles(this IEndpointRouteBuilder app)
	{
		var assembly = typeof(WebFiles).Assembly;
		foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith(Prefix, StringComparison.Ordinal)))
		{
			using var stream = assembly.GetManifestResourceStream(name)!;
			using var memory = new MemoryStream();
			stream.CopyTo(memory);
			var content = memory.ToArray();
			var tag = new EntityTagHeaderValue($"\"{Convert.ToHexStringLower(SHA256.HashData(content))[..16]}\"");
			var file = name[Prefix.Length..];
			app.MapMethods(file == "index.html" ? "/" : $"/{file}", [HttpMethods.Get, HttpMethods.Head], (HttpContext context) =>
			{
				// The browser asks each time whether its copy is still right, so that an update of the server shows at once.
				context.Response.Headers.CacheControl = "no-cache";
				return TypedResults.Bytes(content, ContentTypes[Path.GetExtension(file)], entityTag: tag);
			}).AllowAnonymous();
		}
	}
}
