using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace SendHelp.Server.Web;

/// <summary>Erkennt den Betreuer am Sitzungscookie. Gilt nur für die Webübersicht, /api kennt nur Schlüssel.</summary>
public sealed class Sitzung(
    IOptionsMonitor<AuthenticationSchemeOptions> optionen, ILoggerFactory protokoll, UrlEncoder encoder, Anmeldung anmeldung)
    : AuthenticationHandler<AuthenticationSchemeOptions>(optionen, protokoll, encoder) {
    public const string Schema = "Sitzung";

    /// <summary>Rolle und zugleich Name der Regel, die sie verlangt.</summary>
    public const string Verwalter = "Verwalter";

    /// <summary>Die Seiten der Verwaltung, die nur Verwalter öffnen.</summary>
    public static readonly string[] NurVerwalter = ["Verwaltung", "Betreuer", "Empfaenger", "Anbindungen", "Einstellungen", "Servicezeiten", "Kategorien", "Zugriffe", "Protokoll"];

    // Mit __Host- nimmt der Browser das Cookie nur über HTTPS und nur von genau diesem Server an.
    private static string Cookiename(HttpContext http) => http.Request.IsHttps ? "__Host-sendhelp" : "sendhelp";

    public static string? Lesen(HttpContext http) => http.Request.Cookies[Cookiename(http)];

    public static void Setzen(HttpContext http, string sitzung) => http.Response.Cookies.Append(Cookiename(http), sitzung, Cookie(http));

    public static void Loeschen(HttpContext http) => http.Response.Cookies.Delete(Cookiename(http), Cookie(http));

    private static CookieOptions Cookie(HttpContext http) => new() {
        HttpOnly = true, Secure = http.Request.IsHttps, SameSite = SameSiteMode.Strict, Path = "/", MaxAge = Anmeldung.Sitzungsdauer,
    };

    protected override Task<AuthenticateResult> HandleAuthenticateAsync() {
        if (Request.Path.StartsWithSegments("/api") || Lesen(Context) is not { Length: > 0 } sitzung) {
            return Task.FromResult(AuthenticateResult.NoResult());
        }
        if (anmeldung.BetreuerZu(sitzung) is not { } konto) {
            return Task.FromResult(AuthenticateResult.Fail("Die Sitzung ist abgelaufen."));
        }
        // Bei jeder Anfrage frisch aus der Datenbank: Eine entzogene Rolle gilt sofort, nicht erst nach dem Abmelden.
        List<Claim> angaben = [new(ClaimTypes.Name, konto.Name), new(ClaimTypes.NameIdentifier, konto.Id.ToString(System.Globalization.CultureInfo.InvariantCulture))];
        if (konto.Verwalter) {
            angaben.Add(new Claim(ClaimTypes.Role, Verwalter));
        }
        var wer = new ClaimsPrincipal(new ClaimsIdentity(angaben, Schema));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(wer, Schema)));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties) {
        var ziel = HttpMethods.IsGet(Request.Method) ? Request.Path + Request.QueryString : "/";
        Response.Redirect("/anmelden" + QueryString.Create("zurueck", ziel));
        return Task.CompletedTask;
    }
}

public static class Angemeldeter {
    /// <summary>Nummer des angemeldeten Betreuers. Ihm gehört, was auf der Seite geschieht.</summary>
    public static bool Verwalter(this ClaimsPrincipal wer) => wer.IsInRole(Sitzung.Verwalter);

    public static long Betreuer(this ClaimsPrincipal wer) =>
        long.Parse(wer.FindFirstValue(ClaimTypes.NameIdentifier)!, System.Globalization.CultureInfo.InvariantCulture);
}
