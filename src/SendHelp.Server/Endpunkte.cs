using System.Text.Json;
using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Http.Features;

namespace SendHelp.Server;

/// <summary>Die Schnittstelle /api/v1: prüft Eingaben und Schlüssel, die Arbeit machen die Speicherklassen.</summary>
public static class Endpunkte {
    public const string RegistrierungsGrenze = "registrierung";
    private const string PlatzMerker = "Arbeitsplatz";
    private const string EmpfaengerMerker = "Empfaenger";

    public static void Einrichten(WebApplication app) {
        // Ohne Anmeldung, deshalb ohne Einzelheiten: nur ob die Datenbank antwortet und die Alarmierung ihre Runden dreht.
        // Was genau nicht stimmt, steht für Betreuer in der Verwaltung.
        app.MapGet("/health", (Datenbank datenbank, Lebenszeichen puls) => {
            bool gut;
            try {
                using var db = datenbank.Oeffnen();
                gut = db.Wert<long>("SELECT COUNT(*) FROM zaehler") >= 0 && puls.AlarmLaeuft;
            } catch (Microsoft.Data.Sqlite.SqliteException) {
                gut = false;
            }
            return Results.Json(new { status = gut ? "ok" : "gestoert" }, statusCode: gut ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
        });

        var api = app.MapGroup("/api/v1");

        api.MapPost("/registrierung", (Registrierung r, Arbeitsplaetze arbeitsplaetze) =>
            string.IsNullOrWhiteSpace(r.Geraet)
                ? arbeitsplaetze.Registrieren(Pflicht(r.Kundencode, "kundencode", Grenzen.Name),
                    Pflicht(r.Rechner, "rechner", Grenzen.Name), Pflicht(r.Benutzer, "benutzer", Grenzen.Name))
                : arbeitsplaetze.RegistrierenAmGeraet(Pflicht(r.Geraet, "geraet", Grenzen.Name),
                    Pflicht(r.Rechner, "rechner", Grenzen.Name), Pflicht(r.Benutzer, "benutzer", Grenzen.Name))).RequireRateLimiting(RegistrierungsGrenze);
        api.MapPost("/geraete", (GeraetAnmeldung a, Geraete geraete) => geraete.Anmelden(
            Pflicht(a.Kundencode, "kundencode", Grenzen.Name), Pflicht(a.Rechner, "rechner", Grenzen.Name))).RequireRateLimiting(RegistrierungsGrenze);
        api.MapGet("/geraet", (HttpContext http, Geraete geraete) =>
            geraete.MeldetSich(Bearer(http)) ? Results.NoContent() : throw UngueltigerSchluessel());

        var client = api.MapGroup("").AddEndpointFilter(async (kontext, weiter) => {
            var http = kontext.HttpContext;
            http.Items[PlatzMerker] = http.RequestServices.GetRequiredService<Arbeitsplaetze>().ZumSchluessel(Bearer(http), Clientversion(http.Request.Headers.UserAgent.ToString()))
                ?? throw UngueltigerSchluessel();
            return await weiter(kontext);
        });
        client.MapGet("/info", (Servicezeiten zeiten, TimeProvider uhr) => zeiten.Auskunft(uhr.GetUtcNow().UtcDateTime));
        client.MapPost("/meldungen", (NeueMeldung meldung, HttpContext http, Meldungen meldungen) => {
            Pruefen(meldung);
            var (auskunft, neu) = meldungen.Anlegen(Platz(http), meldung);
            return neu ? Results.Created($"/api/v1/meldungen/{auskunft.Id}", auskunft) : Results.Ok(auskunft);
        });
        client.MapGet("/meldungen/{id:guid}", (Guid id, int? bekannt, HttpContext http, Meldungen meldungen) =>
            meldungen.Auskunft(Platz(http), id, bekannt ?? 0));
        client.MapPost("/meldungen/{id:guid}/nachrichten", (Guid id, NeueNachricht n, HttpContext http, Meldungen meldungen) =>
            meldungen.Antworten(Platz(http), id, Kennung(n), Pflicht(n.Text, "text", Grenzen.Nachricht)));
        client.MapPost("/meldungen/{id:guid}/wieder-oeffnen", (Guid id, HttpContext http, Meldungen meldungen) =>
            meldungen.WiederOeffnen(Platz(http), id));
        client.MapPut("/meldungen/{id:guid}/screenshot", async (Guid id, HttpContext http, Meldungen meldungen, Bildbremse bremse) => {
            var platz = Platz(http);
            meldungen.Auskunft(platz, id); // Fremde Meldung ablehnen, bevor 10 MB übertragen werden.
            using var frei = bremse.Belegen(platz.Id);
            var (typ, daten) = await Bildpruefung.NeuSchreibenAsync(await BildLesen(http), http.RequestAborted);
            meldungen.ScreenshotSpeichern(platz, id, typ, daten);
            return Results.NoContent();
        });

        var betreuer = api.MapGroup("/betreuer").AddEndpointFilter(async (kontext, weiter) => {
            var http = kontext.HttpContext;
            http.Items[EmpfaengerMerker] = http.RequestServices.GetRequiredService<Empfaengerzugaenge>().MeldetSich(Bearer(http), Clientversion(http.Request.Headers.UserAgent.ToString(), "SendHelp/")) ?? throw UngueltigerSchluessel();
            return await weiter(kontext);
        });
        betreuer.MapGet("/meldungen", (long? seit, Meldungen meldungen) => meldungen.Seit(Math.Max(0, seit ?? 0)));
        betreuer.MapPost("/meldungen/{id:guid}/status", (Guid id, StatusAenderung a, HttpContext http, Meldungen meldungen, Uhren uhren, TimeProvider uhr) => {
            Pruefen(a, uhr.GetUtcNow());
            var geaendert = meldungen.StatusSetzen(id, a.Status!.Value, a.RueckrufUm?.UtcDateTime, a.Hinweis, Weg.Pc, Betreuer(http));
            if (a.Status == MeldungsStatus.Erledigt && meldungen.Einzelheiten(id) is { } e) {
                uhren.Abrechnen(id, e.KundeId);
            }
            return geaendert;
        });
        betreuer.MapGet("/meldungen/{id:guid}/computer", (Guid id, Meldungen meldungen) => meldungen.Computer(id));
        betreuer.MapGet("/meldungen/{id:guid}/bild", (Guid id, Meldungen meldungen) =>
            meldungen.Bild(id) is { } bild ? Results.Bytes(bild.Daten, bild.Typ) : throw ApiFehler.Unbekannt());
        betreuer.MapPost("/meldungen/{id:guid}/nachrichten", (Guid id, NeueNachricht n, HttpContext http, Meldungen meldungen) =>
            meldungen.Nachfragen(id, Kennung(n), Pflicht(n.Text, "text", Grenzen.Nachricht), Betreuer(http)));

        Anbindungsendpunkte.Einrichten(api);
    }

    private static Guid Kennung(NeueNachricht n) => n.Id == Guid.Empty ? throw ApiFehler.Ungueltig("id fehlt.") : n.Id;

    /// <summary>Macht aus jedem Fehler eine Antwort {"fehler": "..."}, ohne Einzelheiten nach außen zu geben. Nur für /api.</summary>
    public static async Task FehlerBeantworten(HttpContext http, RequestDelegate weiter) {
        try {
            await weiter(http);
            // Manche Fehler (413, 415, unbekannter Pfad) beantwortet ASP.NET selbst, aber ohne Text.
            if (http.Response is { HasStarted: false, StatusCode: >= 400, ContentLength: null, ContentType: null }) {
                await http.Response.WriteAsJsonAsync(new FehlerAntwort(http.Response.StatusCode switch {
                    404 => "Diese Adresse gibt es nicht.",
                    413 => "Die Anfrage ist zu groß.",
                    _ => "Die Anfrage passt nicht zur Schnittstelle.",
                }));
            }
        } catch (Exception e) when (!http.Response.HasStarted && !http.RequestAborted.IsCancellationRequested) {
            var (status, text) = e switch {
                ApiFehler api => (api.Status, api.Message),
                BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => (413, "Die Anfrage ist zu groß."),
                BadHttpRequestException falsch => (falsch.StatusCode, "Die Anfrage ist unvollständig oder kein gültiges JSON."),
                _ => (500, "Interner Fehler."),
            };
            if (status == 500) {
                http.RequestServices.GetRequiredService<ILogger<Program>>()
                    .LogError(e, "Fehler bei {Methode} {Pfad}", http.Request.Method, http.Request.Path);
            }
            if (e is ApiFehler { WiederholenNachSekunden: { } sekunden }) {
                http.Response.Headers.RetryAfter = sekunden.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            http.Response.StatusCode = status;
            await http.Response.WriteAsJsonAsync(new FehlerAntwort(text));
        }
    }

    private static Arbeitsplatz Platz(HttpContext http) => (Arbeitsplatz)http.Items[PlatzMerker]!;

    /// <summary>Für wen zählt, was dieser Empfänger tut.</summary>
    private static long? Betreuer(HttpContext http) => ((Empfaenger)http.Items[EmpfaengerMerker]!).BetreuerId;

    internal static ApiFehler UngueltigerSchluessel() => ApiFehler.KeinZugang("Der Schlüssel ist ungültig oder gesperrt.");

    /// <summary>Aus „GetHelp/0.12.0“. Alles andere gilt als unbekannt, damit kein fremder Text in der Übersicht landet.</summary>
    internal static string? Clientversion(string kennung, string anfang = "GetHelp/") {
        return kennung.Length <= 40 && kennung.StartsWith(anfang, StringComparison.Ordinal)
            && Version.TryParse(kennung[anfang.Length..], out var v) && v is { Build: >= 0, Revision: < 0 } ? v.ToString() : null;
    }

    /// <summary>Womit sich ein angebundenes Programm ausweist, etwa „workDiary-plugin/sendhelp“. Nur harmlose Zeichen, sonst gilt es als unbekannt.</summary>
    internal static string? Programmkennung(string kennung) =>
        kennung.Length is > 0 and <= 60 && char.IsAsciiLetterOrDigit(kennung[0]) && kennung.All(z => char.IsAsciiLetterOrDigit(z) || z is '.' or '/' or '-' or '_') ? kennung : null;

    internal static string Bearer(HttpContext http) {
        const string anfang = "Bearer ";
        var kopf = http.Request.Headers.Authorization.ToString();
        return kopf.StartsWith(anfang, StringComparison.OrdinalIgnoreCase) ? kopf[anfang.Length..].Trim() : throw UngueltigerSchluessel();
    }

    private static string Pflicht(string? wert, string feld, int laenge) {
        Laenge(wert, feld, laenge);
        return string.IsNullOrWhiteSpace(wert) ? throw ApiFehler.Ungueltig($"{feld} fehlt.") : wert.Trim();
    }

    private static void Laenge(string? wert, string feld, int laenge) {
        if (wert?.Length > laenge) {
            throw ApiFehler.Ungueltig($"{feld} ist länger als {laenge} Zeichen.");
        }
    }

    private static void Pruefen(NeueMeldung m) {
        if (m.Id == Guid.Empty) {
            throw ApiFehler.Ungueltig("id fehlt.");
        }
        if (m.GeschriebenUm is null) {
            throw ApiFehler.Ungueltig("geschriebenUm fehlt.");
        }
        if (m.Dringlichkeit is null) {
            throw ApiFehler.Ungueltig("dringlichkeit fehlt.");
        }
        Pflicht(m.Text, "text", Grenzen.Text);
        Laenge(m.Rueckruf, "rueckruf", Grenzen.Rueckrufnummer);
        if (!string.IsNullOrWhiteSpace(m.Mail) && !Mailadresse.Gueltig(m.Mail.Trim())) {
            throw ApiFehler.Ungueltig("mail ist keine gültige E-Mail-Adresse.");
        }
        if (m.Diagnose is { ValueKind: not (JsonValueKind.Object or JsonValueKind.Null) }) {
            throw ApiFehler.Ungueltig("diagnose muss ein Objekt sein.");
        }
        Laenge(m.Diagnose?.GetRawText(), "diagnose", Grenzen.DiagnoseZeichen);
    }

    internal static void Pruefen(StatusAenderung a, DateTimeOffset jetzt) {
        if (a.Status is null or MeldungsStatus.Angekommen) {
            throw ApiFehler.Ungueltig("status muss gesehen, rueckruf oder erledigt sein.");
        }
        if (a.Status == MeldungsStatus.Rueckruf != a.RueckrufUm.HasValue) {
            throw ApiFehler.Ungueltig("rueckrufUm gehört genau zum Status rueckruf.");
        }
        if (a.RueckrufUm < jetzt.AddMinutes(-1) || a.RueckrufUm > jetzt.AddDays(14)) {
            throw ApiFehler.Ungueltig("rueckrufUm muss in den nächsten 14 Tagen liegen.");
        }
        Laenge(a.Hinweis, "hinweis", Grenzen.Hinweis);
    }

    private static async Task<byte[]> BildLesen(HttpContext http) {
        // Für alle anderen Aufrufe gilt die viel kleinere Grenze aus Program.cs.
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } grenze) {
            grenze.MaxRequestBodySize = Grenzen.ScreenshotBytes;
        }
        using var puffer = new MemoryStream();
        var block = new byte[81920];
        int gelesen;
        while ((gelesen = await http.Request.Body.ReadAsync(block, http.RequestAborted)) > 0) {
            if (puffer.Length + gelesen > Grenzen.ScreenshotBytes) {
                throw ApiFehler.ZuGross("Das Bild ist größer als 10 MB.");
            }
            puffer.Write(block, 0, gelesen);
        }
        return puffer.ToArray();
    }
}
