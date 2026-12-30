using System.Threading.RateLimiting;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using SendHelp.Server;
using SendHelp.Server.Alarm;
using SendHelp.Server.Web;
using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;

// Dienst für SendHelp. Er spricht nur HTTP und lauscht nur auf dem eigenen Rechner; HTTPS
// übernimmt ein Reverse-Proxy davor. Mit einem Befehl als erstem Argument verwaltet er stattdessen
// Kunden und Schlüssel, siehe Verwaltung.cs.

// Einstellungen und Datenbank liegen neben dem Programm, egal aus welchem Ordner es jemand startet. Sonst
// legte ein Verwaltungsbefehl unbemerkt eine zweite, leere Datenbank an.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });

builder.WebHost.ConfigureKestrel(optionen => {
    optionen.AddServerHeader = false;
    // Reicht für Text und Diagnose. Nur der Screenshot darf größer sein und hebt die Grenze selbst an.
    optionen.Limits.MaxRequestBodySize = 256 * 1024;
});
// Im IIS nimmt nicht Kestrel die Anfragen an. Dort gilt dieselbe Grenze eigens.
builder.Services.Configure<IISServerOptions>(optionen => optionen.MaxRequestBodySize = 256 * 1024);
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);

var grenzwerte = builder.Configuration.GetSection("Grenzwerte").Get<Grenzwerte>() ?? new Grenzwerte();
builder.Services.AddSingleton(grenzwerte);
builder.Services.AddSingleton<Ablage>();
builder.Services.AddSingleton(dienste => {
    var zeiten = builder.Configuration.GetSection("Servicezeiten").Get<Servicezeiten>() ?? new Servicezeiten();
    new Servicespeicher(dienste.GetRequiredService<Datenbank>(), dienste.GetRequiredService<Ablage>(), zeiten).Laden();
    return zeiten;
});
builder.Services.AddSingleton<Servicespeicher>();
builder.Services.AddSingleton(TimeProvider.System);
var datenbankpfad = Path.Combine(builder.Environment.ContentRootPath, builder.Configuration["Datenbank"] ?? "daten/sendhelp.db");
if (args is ["wiederherstellen", ..]) {
    return Wiederherstellung.Ausfuehren(args, datenbankpfad, Console.Out); // Vor dem Öffnen: Die jetzige Datenbank kann beschädigt sein.
}
builder.Services.AddSingleton(new Datenbank(datenbankpfad));
builder.Services.AddSingleton<Lebenszeichen>();
builder.Services.AddSingleton<Anmeldung>();
builder.Services.AddSingleton<Kundencodes>();
builder.Services.AddSingleton<Geraete>();
builder.Services.AddSingleton<Arbeitsplaetze>();
builder.Services.AddSingleton<Empfaengerzugaenge>();
builder.Services.AddSingleton<Anbindungen>();
builder.Services.AddSingleton<Zugangsloeschung>();
builder.Services.AddSingleton<Meldungen>();
builder.Services.AddSingleton<Bildbremse>();
builder.Services.AddSingleton<Kunden>();
builder.Services.AddSingleton<Inventar>();
builder.Services.AddSingleton<Geraetetausch>();
builder.Services.AddSingleton<Kategorien>();
builder.Services.AddSingleton<Aenderungen>();
builder.Services.AddSingleton<SendHelp.Server.Web.Pcaktionen>();
builder.Services.AddSingleton<Zeiten>();
builder.Services.AddSingleton<Uebergabe>();
builder.Services.AddSingleton<Termine>();
builder.Services.AddSingleton<Fremdtermine>();
builder.Services.AddSingleton<Serien>();
builder.Services.AddHostedService<Serienpflege>();
builder.Services.AddSingleton<Uhren>();
builder.Services.AddSingleton<Bausteine>();
builder.Services.AddSingleton<Live>();
builder.Services.AddSingleton<Statistik>();
builder.Services.AddSingleton<Betrieb>();

// Anruf und E-Mail, wenn am PC niemand reagiert
builder.Services.AddSingleton(builder.Configuration.GetSection("Anruf").Get<Anrufeinstellungen>() ?? new Anrufeinstellungen());
builder.Services.AddSingleton(builder.Configuration.GetSection("Mail").Get<Maileinstellungen>() ?? new Maileinstellungen());
builder.Services.AddSingleton<ITelefon, Telefon>();
builder.Services.AddSingleton<IMailversand, Mailversand>();
builder.Services.AddSingleton<Alarmspeicher>();
builder.Services.AddHostedService<Alarmierung>();

var fristen = builder.Configuration.GetSection("Loeschfristen").Get<Loeschfristen>() ?? new Loeschfristen();
if (fristen.Fehler() is { } falsch) {
    throw new InvalidOperationException(falsch); // Lieber nicht starten, als alles sofort oder nie zu löschen.
}
builder.Services.AddSingleton(fristen);
builder.Services.AddSingleton<Betriebseinstellungen>();
builder.Services.AddSingleton(dienste => new Zugriffsprotokoll(Path.Combine(Path.GetDirectoryName(datenbankpfad)!, "protokoll"),
    fristen, dienste.GetRequiredService<TimeProvider>(), dienste.GetRequiredService<ILogger<Zugriffsprotokoll>>()));
builder.Services.AddHostedService<Loeschung>();

builder.Services.AddRateLimiter(o => {
    // Die Grenze gehört zum Namen: Ein auf der Webseite geänderter Wert gilt so sofort und nicht erst, wenn die alte Zählung verfällt.
    o.AddPolicy(Endpunkte.RegistrierungsGrenze, http => RateLimitPartition.GetFixedWindowLimiter(
        (http.Connection.RemoteIpAddress?.ToString() ?? "", grenzwerte.RegistrierungenJeMinute),
        schluessel => new FixedWindowRateLimiterOptions { PermitLimit = schluessel.Item2, Window = TimeSpan.FromMinutes(1) }));
    o.OnRejected = async (kontext, abbruch) => {
        kontext.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        kontext.HttpContext.Response.Headers.RetryAfter = "60";
        await kontext.HttpContext.Response.WriteAsJsonAsync(new FehlerAntwort("Zu viele Versuche."), abbruch);
    };
});

// Webübersicht
builder.Services.AddRazorPages(o => {
    o.RootDirectory = "/Web";
    o.Conventions.AuthorizeFolder("/");
    o.Conventions.AllowAnonymousToPage("/Anmeldung/Anmelden");
    // Textbausteine braucht jeder bei der Arbeit, und was die Löschseite darf, entscheidet sie je nach Art selbst.
    foreach (var seite in Sitzung.NurVerwalter) {
        o.Conventions.AuthorizePage($"/Verwaltung/{seite}", Sitzung.Verwalter);
    }
});
builder.Services.AddAuthentication(Sitzung.Schema).AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, Sitzung>(Sitzung.Schema, null);
builder.Services.AddAuthorization(o => o.AddPolicy(Sitzung.Verwalter, regel => regel.RequireRole(Sitzung.Verwalter)));
builder.Services.AddSingleton<Anmeldebremse>();
builder.Services.AddSingleton<Bestaetigung>();
builder.Services.AddSingleton<Ansicht>();
builder.Services.AddSingleton<Leitstand>();
builder.Services.AddSingleton<Rahmenbau>();
// Merkt sich den Suchbegriff verschlüsselt im Cookie. In der Adresse landete er im Protokoll des Webservers.
builder.Services.Configure<Microsoft.AspNetCore.Mvc.CookieTempDataProviderOptions>(o => {
    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    o.Cookie.SameSite = SameSiteMode.Strict;
});
builder.Services.AddAntiforgery(o => o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest);
// Schützt nur die Formulare. Ohne festen Ort würden sie bei jedem Neustart ungültig.
builder.Services.AddDataProtection().SetApplicationName("SendHelp")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(Path.GetDirectoryName(datenbankpfad)!, "formularschutz")));
builder.Services.Configure<Microsoft.Extensions.WebEncoders.WebEncoderOptions>(o =>
    o.TextEncoderSettings = new TextEncoderSettings(UnicodeRanges.All));

var app = builder.Build();
app.Services.GetRequiredService<Betriebseinstellungen>().Laden();

if (args is ["testanruf" or "testmail"]) {
    return await Verwaltung.AlarmTesten(args[0], app.Services.GetRequiredService<ITelefon>(),
        app.Services.GetRequiredService<IMailversand>(), Console.Out);
}
if (args is [var befehl, ..] && !befehl.StartsWith('-')) {
    return Verwaltung.Ausfuehren(args, app.Services, Console.Out);
}

// Hinter dem Proxy käme sonst jede Anfrage von 127.0.0.1, und alle teilten sich eine Grenze.
// Ausgewertet wird der Kopf nur von einem Proxy auf demselben Rechner und von denen aus VertrauteProxys.
var proxys = builder.Configuration.GetSection("VertrauteProxys").Get<string[]>() ?? [];
var weitergeleitet = new ForwardedHeadersOptions {
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
    ForwardLimit = proxys.Length + 1,
};
foreach (var proxy in proxys) {
    weitergeleitet.KnownProxies.Add(System.Net.IPAddress.Parse(proxy));
}
// Kopien für den Abruf der Sicherung, die ein Absturz mitten im Herunterladen hinterlassen hat. Sie enthalten alles.
foreach (var rest in Directory.EnumerateFiles(Path.GetDirectoryName(datenbankpfad)!, "abruf-*.db*")) {
    try {
        File.Delete(rest);
    } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
        app.Logger.LogWarning(e, "Die liegen gebliebene Sicherungskopie {Datei} ließ sich nicht löschen", rest);
    }
}
app.UseForwardedHeaders(weitergeleitet);
app.Use(app.Services.GetRequiredService<Zugriffsprotokoll>().Mitschreiben);
app.Use(Ansicht.NurVerschluesselt);
app.UseWhen(http => http.Request.Path.StartsWithSegments("/api"), api => api.Use(Endpunkte.FehlerBeantworten));
app.UseWhen(http => !http.Request.Path.StartsWithSegments("/api"), web => web.Use(Ansicht.KoepfeSetzen));
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
Endpunkte.Einrichten(app);
Ansicht.Einrichten(app);

await app.RunAsync();
return 0;

public partial class Program;
