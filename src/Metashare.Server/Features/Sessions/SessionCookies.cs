using Metashare.Server.Hosting;

namespace Metashare.Server.Features.Sessions;

/// <summary>Writes and reads the session cookie. Over HTTPS it uses the <c>__Host-</c> prefix and the Secure flag.</summary>
public static class SessionCookies
{
    public const string SecureName = "__Host-metashare_session";
    public const string PlainName = "metashare_session";

    public static string NameFor(MetashareOptions options) => options.SecureCookies ? SecureName : PlainName;

    public static string? Read(HttpContext context, MetashareOptions options) =>
        context.Request.Cookies[NameFor(options)] is { Length: > 0 and < 200 } token ? token : null;

    public static void Write(HttpContext context, MetashareOptions options, string token, DateTimeOffset expiresAt) =>
        context.Response.Cookies.Append(NameFor(options), token, new CookieOptions
        {
            HttpOnly = true,
            Secure = options.SecureCookies,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            Expires = expiresAt,
            IsEssential = true,
        });

    public static void Delete(HttpContext context, MetashareOptions options) =>
        context.Response.Cookies.Delete(NameFor(options), new CookieOptions
        {
            HttpOnly = true,
            Secure = options.SecureCookies,
            SameSite = SameSiteMode.Lax,
            Path = "/",
        });
}
