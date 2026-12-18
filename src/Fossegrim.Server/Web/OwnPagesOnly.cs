namespace Fossegrim.Server.Web;

/// <summary>
/// Refuses every change that does not come from the own pages or a program. Browsers send the cookie only with requests of
/// the same site, but a site is a whole host with all its ports. A page elsewhere cannot set this header without asking
/// first, which the server never allows.
/// </summary>
internal static class OwnPagesOnly
{
	public const string Header = "X-Fossegrim";

	public static void UseOwnPagesOnly(this WebApplication app) => app.Use((context, next) =>
	{
		var request = context.Request;
		return HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method) || request.Headers.ContainsKey(Header)
			? next(context)
			: TypedResults.Problem(statusCode: StatusCodes.Status400BadRequest, detail: $"The header {Header} is missing.")
				.ExecuteAsync(context);
	});
}
