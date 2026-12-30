using SendHelp.Server.Vertrag;

namespace SendHelp.Server;

/// <summary>
/// Die Schnittstelle /api/v1/anbindung für fremde Programme wie das Plugin in workDiary. Sie holen ab und schreiben
/// Stammdaten zurück. Meldungstext, Notiz, Diagnose und Bild gibt es hier nicht, denn außerhalb gelten die Löschfristen nicht.
/// </summary>
public static class Anbindungsendpunkte {
    public const int FremdIdZeichen = 100;

    /// <summary>So viele Kennungen nimmt "übernommen" in einer Anfrage an.</summary>
    public const int KennungenHoechstens = 1000;

    private const string Merker = "Anbindung";

    public static void Einrichten(RouteGroupBuilder api) {
        var anbindung = api.MapGroup("/anbindung").AddEndpointFilter(async (kontext, weiter) => {
            var http = kontext.HttpContext;
            http.Items[Merker] = http.RequestServices.GetRequiredService<Anbindungen>().MeldetSich(Endpunkte.Bearer(http), Endpunkte.Programmkennung(http.Request.Headers.UserAgent.ToString())) ?? throw Endpunkte.UngueltigerSchluessel();
            return await weiter(kontext);
        });

        anbindung.MapGet("/betreuer", (Anmeldung anmeldung) => anmeldung.Liste().Select(b => new AnbindungBetreuer(b.Id, b.Name, b.Mail)));

        anbindung.MapGet("/kunden", (Kunden kunden) => {
            var personen = kunden.AllePersonen();
            return kunden.Liste(mitStillgelegten: true).Select(k => Kunde(k, personen[k.Id])); // Sonst legte das andere Programm einen ruhenden Kunden neu an.
        });
        anbindung.MapPost("/kunden", (AnbindungKundeEingabe k, Kunden kunden) => {
            var id = kunden.VonAussenAnlegen(Daten(k), k.FremdId, k.Projekt, Personen(k));
            return Results.Created($"/api/v1/anbindung/kunden/{id}", Kunde(kunden.Lesen(id)!, kunden.Personen(id)));
        });
        anbindung.MapPut("/kunden/{id:long}", (long id, AnbindungKundeEingabe k, Kunden kunden) => {
            kunden.VonAussenSpeichern(id, Daten(k), k.FremdId, k.Projekt, Personen(k));
            return Kunde(kunden.Lesen(id)!, kunden.Personen(id));
        });

        anbindung.MapGet("/zeiten", (long? seit, Zeiten zeiten) => zeiten.Seit(Math.Max(0, seit ?? 0)));
        anbindung.MapPost("/zeiten/uebernommen", (AnbindungUebernommen u, Zeiten zeiten, TimeProvider uhr) =>
            u.Kennungen is not { Count: > 0 and <= KennungenHoechstens } kennungen || kennungen.Any(k => k is not { Length: > 0 and <= 64 })
                ? throw ApiFehler.Ungueltig($"kennungen braucht 1 bis {KennungenHoechstens} Einträge.")
                : new AnbindungUebernommenAntwort(zeiten.Uebernommen(kennungen, uhr.GetUtcNow().UtcDateTime)));

        anbindung.MapGet("/meldungen", (long? seit, Meldungen meldungen, IConfiguration konfiguration) =>
            meldungen.Verweise(Math.Max(0, seit ?? 0), konfiguration["Adresse"]));

        // Eigene Termine zum Abholen. Die des anderen Programms bringt es selbst und nimmt sie auch selbst wieder weg.
        anbindung.MapGet("/termine", (long? seit, Termine termine, IConfiguration konfiguration) =>
            termine.Seit(Math.Max(0, seit ?? 0), konfiguration["Adresse"]));
        anbindung.MapGet("/fremdtermine", (HttpContext http, Fremdtermine fremde) => fremde.VonAnbindung(Wer(http)).Select(Fremd));
        anbindung.MapPut("/fremdtermine/{fremdId}", (string fremdId, AnbindungFremdtermin t, HttpContext http, Fremdtermine fremde) =>
            t.Beginn is not { } beginn ? throw ApiFehler.Ungueltig("beginn fehlt.")
            : fremde.Speichern(Wer(http), fremdId, t.BetreuerId, t.KundeId, beginn.UtcDateTime, t.Minuten, t.Titel, t.Adresse) is { } fehler ? throw ApiFehler.Ungueltig(fehler)
            : Fremd(fremde.Lesen(Wer(http), fremdId)!));
        anbindung.MapDelete("/fremdtermine/{fremdId}", (string fremdId, HttpContext http, Fremdtermine fremde) =>
            fremde.Loeschen(Wer(http), fremdId) ? Results.NoContent() : throw new ApiFehler(StatusCodes.Status404NotFound, "Diesen Termin gibt es nicht."));
    }

    private static long Wer(HttpContext http) => (long)http.Items[Merker]!;

    private static AnbindungFremdtermin Fremd(Fremdtermin f) =>
        new(f.BetreuerId, f.KundeId, new DateTimeOffset(f.Beginn, TimeSpan.Zero), f.Minuten, f.Titel, f.Adresse) { FremdId = f.FremdId };

    private static Stammdaten Daten(AnbindungKundeEingabe k) => new(k.Name, k.Ansprechpartner, k.Telefon, k.Mail, k.Anschrift, null);

    private static AnbindungKunde Kunde(Kunde k, IEnumerable<Kontaktperson> personen) =>
        new(k.Id, k.Name, k.FremdId, k.Ansprechpartner, k.Telefon, k.Mail, k.Anschrift, k.Projekt) {
            Personen = [.. personen.Select(p => new AnbindungPerson(p.Name, p.Aufgabe, p.Telefon, p.Mail))],
        };

    /// <summary>Null, wenn die Eingabe die Ansprechpartner nicht nennt: Dann bleiben sie, wie sie sind.</summary>
    private static List<Kontaktperson>? Personen(AnbindungKundeEingabe k) =>
        k.Personen?.Select(p => new Kontaktperson(0, p?.Name ?? "", p?.Aufgabe, p?.Telefon, p?.Mail)).ToList();
}
