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

    public static void Einrichten(RouteGroupBuilder api) {
        var anbindung = api.MapGroup("/anbindung").AddEndpointFilter(async (kontext, weiter) => {
            var http = kontext.HttpContext;
            return http.RequestServices.GetRequiredService<Anbindungen>().MeldetSich(Endpunkte.Bearer(http))
                ? await weiter(kontext)
                : throw Endpunkte.UngueltigerSchluessel();
        });

        anbindung.MapGet("/betreuer", (Anmeldung anmeldung) => anmeldung.Liste().Select(b => new AnbindungBetreuer(b.Id, b.Name, b.Mail)));

        anbindung.MapGet("/kunden", (Kunden kunden) => kunden.Liste().Select(Kunde));
        anbindung.MapPost("/kunden", (AnbindungKundeEingabe k, Kunden kunden) => {
            var id = kunden.VonAussenAnlegen(Daten(k), k.FremdId, k.Projekt);
            return Results.Created($"/api/v1/anbindung/kunden/{id}", Kunde(kunden.Lesen(id)!));
        });
        anbindung.MapPut("/kunden/{id:long}", (long id, AnbindungKundeEingabe k, Kunden kunden) => {
            kunden.VonAussenSpeichern(id, Daten(k), k.FremdId, k.Projekt);
            return Kunde(kunden.Lesen(id)!);
        });

        anbindung.MapGet("/zeiten", (long? seit, Zeiten zeiten) => zeiten.Seit(Math.Max(0, seit ?? 0)));
        anbindung.MapPost("/zeiten/uebernommen", (AnbindungUebernommen u, Zeiten zeiten, TimeProvider uhr) =>
            u.Kennungen is not { Count: > 0 and <= KennungenHoechstens } kennungen || kennungen.Any(k => k is not { Length: > 0 and <= 64 })
                ? throw ApiFehler.Ungueltig($"kennungen braucht 1 bis {KennungenHoechstens} Einträge.")
                : new AnbindungUebernommenAntwort(zeiten.Uebernommen(kennungen, uhr.GetUtcNow().UtcDateTime)));

        anbindung.MapGet("/meldungen", (long? seit, Meldungen meldungen, IConfiguration konfiguration) =>
            meldungen.Verweise(Math.Max(0, seit ?? 0), konfiguration["Adresse"]));
    }

    private static Stammdaten Daten(AnbindungKundeEingabe k) => new(k.Name, k.Ansprechpartner, k.Telefon, k.Mail, k.Anschrift, null);

    private static AnbindungKunde Kunde(Kunde k) => new(k.Id, k.Name, k.FremdId, k.Ansprechpartner, k.Telefon, k.Mail, k.Anschrift, k.Projekt);
}
