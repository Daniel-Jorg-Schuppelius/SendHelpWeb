using System.Net;
using System.Text;
using SendHelp.Server.Web;
using SendHelp.Server.Vertrag;
using Microsoft.Extensions.DependencyInjection;

namespace SendHelp.Server.Tests;

/// <summary>Termine. Die Testuhr steht auf Montag, dem 11.01.2027, 10:00 Uhr Ortszeit.</summary>
public sealed class TerminwebTests : Webtest {
    private T Dienst<T>() where T : notnull => _dienst.Services.GetRequiredService<T>();

    private async Task<string> Text(string seite) => WebUtility.HtmlDecode(await _browser.GetStringAsync(seite));

    private void Spaeter(double minuten) => _dienst.Uhr.Jetzt += TimeSpan.FromMinutes(minuten);

    private Task<HttpResponseMessage> Anlegen(string beginn, params (string, string)[] weitere) =>
        Absenden(_browser, "/termin", "/termin", [("beginn", beginn), ("minuten", "60"), ("art", "VorOrt"), .. weitere]);

    private Task<HttpResponseMessage> Tun(long id, string was, params (string, string)[] felder) =>
        Absenden(_browser, $"/termin/{id}", $"/termin/{id}?handler={was}", felder);

    private Termin Einziger() => Assert.Single(Dienst<Termine>().ZumKunden(1));

    [Fact]
    public async Task TerminOhneMeldungStehtInWocheLeitstandUndAkte() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        await Angemeldet();
        Assert.Contains("value=\"2027-01-12T09:00\"", await Text("/termin?kunde=1"), StringComparison.Ordinal);
        var antwort = await Anlegen("2027-01-13T14:30", ("kunde", "1"), ("titel", "Neuer Drucker"), ("notiz", "Kabel mitnehmen"));
        Assert.Equal("/termine?woche=2027-01-11", antwort.Headers.Location!.OriginalString);
        Assert.Equal(new DateTime(2027, 1, 13, 13, 30, 0, DateTimeKind.Utc), Einziger().Beginn);
        var woche = await Text("/termine");
        Assert.Contains("14:30 bis 15:30", woche, StringComparison.Ordinal);
        Assert.DoesNotContain("Samstag", woche, StringComparison.Ordinal);
        Assert.DoesNotContain("Neuer Drucker", await Text("/termine?woche=2027-01-18"), StringComparison.Ordinal);
        Assert.Contains("Nächster Termin", await Text("/"), StringComparison.Ordinal);
        Assert.Contains("Mi. 13.01. 14:30", await Text("/kunden/1"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await _browser.GetAsync("/termine?woche=quatsch")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _browser.GetAsync("/termin/99")).StatusCode);
    }

    [Theory]
    [InlineData("", "2027-01-13T14:30", "60", "Bitte einen Kunden wählen.")]
    [InlineData("99", "2027-01-13T14:30", "60", "Bitte einen Kunden wählen.")]
    [InlineData("1", "2027-01-01T14:30", "60", "in den nächsten zwei Jahren")]
    [InlineData("1", "2030-01-01T14:30", "60", "in den nächsten zwei Jahren")]
    [InlineData("1", "2027-03-28T02:30", "60", "in den nächsten zwei Jahren")] // Diese Stunde fällt bei der Zeitumstellung aus.
    [InlineData("1", "quatsch", "60", "in den nächsten zwei Jahren")]
    [InlineData("1", "2027-01-13T14:30", "0", "Bitte eine Dauer wählen.")]
    public async Task FalscheEingabenWerdenErklaertUndNichtGespeichert(string kunde, string beginn, string minuten, string fehler) {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        await Angemeldet();
        var antwort = await Absenden(_browser, "/termin", "/termin", ("kunde", kunde), ("beginn", beginn), ("minuten", minuten), ("titel", "Bleibt stehen"));
        var seite = WebUtility.HtmlDecode(await antwort.Content.ReadAsStringAsync());
        Assert.Contains(fehler, seite, StringComparison.Ordinal);
        Assert.Contains("Bleibt stehen", seite, StringComparison.Ordinal);
        Assert.Empty(Dienst<Termine>().ZumKunden(1));
    }

    [Fact]
    public async Task UeberschneidungFragtEinmalNach() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        await Angemeldet();
        await Anlegen("2027-01-13T14:00", ("kunde", "1"));
        await Anlegen("2027-01-13T15:00", ("kunde", "1")); // Direkt danach ist keine Überschneidung.
        var antwort = await Anlegen("2027-01-13T14:59", ("kunde", "1"));
        var seite = WebUtility.HtmlDecode(await antwort.Content.ReadAsStringAsync());
        Assert.Contains("Um diese Zeit liegt schon: Mi. 13.01. 14:00 bis 15:00, Muster", seite, StringComparison.Ordinal);
        Assert.Contains("name=\"trotzdem\"", seite, StringComparison.Ordinal);
        Assert.Equal(2, Dienst<Termine>().ZumKunden(1).Count);
        await Anlegen("2027-01-13T15:30", ("kunde", "1"), ("trotzdem", "2027-01-13T14:59+60")); // Gewarnt wurde vor einer anderen Zeit.
        Assert.Equal(2, Dienst<Termine>().ZumKunden(1).Count);
        await Anlegen("2027-01-13T14:59", ("kunde", "1"), ("trotzdem", "2027-01-13T14:59+60"));
        Assert.Equal(3, Dienst<Termine>().ZumKunden(1).Count);
        // Sich selbst überschneidet ein Termin beim Ändern nicht.
        await Tun(1, "Erledigt");
        await Tun(3, "Erledigt");
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, "/termin/2", "/termin/2", ("beginn", "2027-01-13T15:10"), ("minuten", "30"))).StatusCode);
        Assert.Equal(30, Einziger().Minuten);
    }

    [Fact]
    public async Task KundeLiestTerminAenderungUndAbsageInSeinerMeldung() {
        var (platz, id) = await Meldung();
        await Angemeldet();
        await Absenden(_browser, $"/meldung/{id}", $"/meldung/{id}", ("wann", "15"));
        Assert.Contains("name=\"mitteilen\"", await Text($"/meldung/{id}"), StringComparison.Ordinal);
        var antwort = await Anlegen("2027-01-13T14:30", ("meldung", id.ToString()), ("titel", "Nur intern"), ("mitteilen", "true"));
        Assert.Equal($"/meldung/{id}", antwort.Headers.Location!.OriginalString);
        var auskunft = await platz.Auskunft(id);
        // Der zugesagte Rückruf ist damit eingelöst und wird nicht überfällig.
        Assert.Equal((MeldungsStatus.Gesehen, "Termin am Mittwoch, 13.01.2027, um 14:30 Uhr (vor Ort)."), (auskunft.Status, auskunft.Hinweis));
        Assert.Null(auskunft.RueckrufUm);
        Assert.Contains("Mi. 13.01. 14:30", await Text($"/meldung/{id}"), StringComparison.Ordinal);

        var nummer = Einziger().Id;
        await Absenden(_browser, $"/termin/{nummer}", $"/termin/{nummer}", ("beginn", "2027-01-14T09:00"), ("minuten", "60"), ("art", "Telefon"), ("mitteilen", "true"));
        Assert.Equal("Termin am Donnerstag, 14.01.2027, um 09:00 Uhr (telefonisch).", (await platz.Auskunft(id)).Hinweis);
        await Tun(nummer, "Loeschen");
        Assert.Equal("Der Termin am Donnerstag, 14.01.2027, um 09:00 Uhr fällt aus.", (await platz.Auskunft(id)).Hinweis);
        Assert.Empty(Dienst<Termine>().ZumKunden(1));
    }

    [Fact]
    public async Task OhneHakenOderNachErledigtErfaehrtDerKundeNichts() {
        var (platz, id) = await Meldung();
        await Angemeldet();
        await Anlegen("2027-01-13T14:30", ("meldung", id.ToString()));
        Assert.Equal((MeldungsStatus.Angekommen, null), ((await platz.Auskunft(id)).Status, (await platz.Auskunft(id)).Hinweis));
        Dienst<Meldungen>().StatusSetzen(id, MeldungsStatus.Erledigt, null, "Fertig", Weg.Pc);
        await Absenden(_browser, "/termin/1", "/termin/1", ("beginn", "2027-01-14T09:00"), ("minuten", "60"), ("mitteilen", "true"));
        await Tun(1, "Loeschen");
        Assert.Equal((MeldungsStatus.Erledigt, "Fertig"), ((await platz.Auskunft(id)).Status, (await platz.Auskunft(id)).Hinweis));

        // Bei selbst Notiertem gibt es niemanden, der es lesen könnte.
        var eigene = Dienst<Meldungen>().SelbstAnlegen(1, null, Herkunft.Telefon, Dringlichkeit.Frage, "Notiert", null)!.Value;
        Assert.DoesNotContain("name=\"mitteilen\"", await Text($"/meldung/{eigene}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ErledigterTerminTraegtSeineZeitGenauEinmalEin() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        await Angemeldet();
        await Anlegen("2027-01-11T10:10", ("kunde", "1"), ("titel", "Router"));
        Assert.Contains("in 10 Min.", await Text("/"), StringComparison.Ordinal);
        Assert.Contains("termin1\"", await Text("/kunden"), StringComparison.Ordinal); // Löst den Ton aus.
        Spaeter(20);
        Assert.Contains("Läuft bis 11:10", await Text("/"), StringComparison.Ordinal);
        Assert.DoesNotContain("termin1\"", await Text("/kunden"), StringComparison.Ordinal);
        Spaeter(24 * 60);
        await Angemeldet(); // Die Sitzung ist inzwischen abgelaufen.
        Assert.Contains("Vorbei, noch nicht abgehakt", await Text("/"), StringComparison.Ordinal);
        for (var i = 0; i < 2; i++) {
            await Tun(1, "Erledigt", ("minuten", "75"));
        }
        var zeit = Assert.Single(Dienst<Zeiten>().Monat(new DateOnly(2027, 1, 1)));
        Assert.Equal((new DateOnly(2027, 1, 11), 75, "Router"), (zeit.Tag, zeit.Minuten, zeit.Wofuer));
        Assert.DoesNotContain("abgehakt", await Text("/"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ZeitAusDerUhrWirdNichtNochEinmalVorgeschlagen() {
        var (_, id) = await Meldung();
        await Angemeldet();
        await Anlegen("2027-01-13T14:30", ("meldung", id.ToString()));
        Assert.Contains("max=\"1440\" value=\"60\"", await Text("/termin/1"), StringComparison.Ordinal);
        Dienst<Uhren>().Starten(id, 1);
        Assert.Contains("schon Zeit erfasst", await Text("/termin/1"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task KalenderdateiIstGueltigUndEnthaeltKeinenMeldungstext() {
        var (_, id) = await Meldung("Vertraulicher Text");
        await Angemeldet();
        await Anlegen("2027-01-13T14:30", ("meldung", id.ToString()));
        await Anlegen("2027-01-14T14:30", ("kunde", "1"), ("titel", new string('ä', 90)), ("notiz", "Eins; zwei, drei\r\nBEGIN:VEVENT"));
        Assert.DoesNotContain("Vertraulich", await _browser.GetStringAsync("/termin/1.ics"), StringComparison.Ordinal);
        var datei = await _browser.GetStringAsync("/termin/2.ics");
        Assert.Contains("DTSTART:20270114T133000Z\r\n", datei, StringComparison.Ordinal);
        Assert.Contains("DESCRIPTION:Eins\\; zwei\\, drei\\nBEGIN:VEVENT\r\n", datei, StringComparison.Ordinal);
        Assert.All(datei.Split("\r\n"), z => Assert.True(Encoding.UTF8.GetByteCount(z) <= 75));
        Assert.Contains(new string('ä', 90), datei.Replace("\r\n ", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await Browser().GetAsync("/termin/2.ics")).StatusCode);
    }

    [Fact]
    public async Task WocheZeigtAuchRueckrufe() {
        var (_, id) = await Meldung("Bitte anrufen");
        await Angemeldet();
        await Absenden(_browser, $"/meldung/{id}", $"/meldung/{id}", ("status", "Rueckruf"), ("rueckrufUm", "2027-01-16T11:00"));
        var woche = await Text("/termine");
        Assert.Contains("Samstag", woche, StringComparison.Ordinal);
        Assert.Contains("Bitte anrufen", woche, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TerminBleibtOhneMeldungUndVerschwindetMitDemKunden() {
        var (_, id) = await Meldung();
        var termine = Dienst<Termine>();
        Assert.Null(termine.Speichern(null, 99, null, _dienst.Uhr.Jetzt.UtcDateTime, 60, Terminart.Telefon, null, null));
        _dienst.Kundencodes.KundeAnlegen("Andere");
        Assert.Null(termine.Speichern(null, 2, id, _dienst.Uhr.Jetzt.UtcDateTime, 60, Terminart.Telefon, null, null)); // Fremde Meldung.
        Assert.NotNull(termine.Speichern(null, 1, id, _dienst.Uhr.Jetzt.UtcDateTime, 60, Terminart.Telefon, null, null));
        _dienst.Zugangsloeschung.ArbeitsplatzLoeschen(1);
        Assert.Null(Einziger().MeldungId);
        Assert.Equal(1, _dienst.Zugangsloeschung.KundeLoeschen("Muster & Söhne")!.Termine);
        Assert.Null(termine.Lesen(1));
    }

    /// <summary>Ohne Kennzeichen lehnt der Dienst das Formular ab, und das fällt sonst erst im Browser auf.</summary>
    [Fact]
    public async Task JedesFormularSchicktDenFormularschutzMit() {
        var (_, id) = await Meldung();
        await Angemeldet();
        await Anlegen("2027-01-13T14:30", ("meldung", id.ToString()));
        Dienst<Meldungen>().Nachfragen(id, Guid.NewGuid(), "Welcher?");
        Dienst<Zeiten>().Eintragen(1, id, new DateOnly(2027, 1, 11), 5, null);
        foreach (var seite in new[] { "/", "/leitstand", $"/meldung/{id}", "/meldungen", "/termine", "/termin", "/termin/1", "/neu", "/kunden", "/kunden/1", "/kunden/1?reiter=zeiten", "/kunden/1?reiter=kontakte", "/kunden/1/einstellungen", "/zeiten", "/zeiten/uebergabe", "/zeit/1", "/servicezeiten", "/zugriffe", "/computer", "/bausteine", "/suche", "/verwaltung", "/loeschen/kunde/1" }) {
            var formulare = (await _browser.GetStringAsync(seite)).Split("<form")[1..].Where(f => !f.StartsWith(" method=\"get\"", StringComparison.Ordinal)).Select(f => f[..f.IndexOf("</form>", StringComparison.Ordinal)]);
            Assert.All(formulare, f => Assert.True(f.Contains("__RequestVerificationToken", StringComparison.Ordinal), $"{seite}: <form{f[..f.IndexOf('>', StringComparison.Ordinal)]}>"));
        }
    }

    [Theory]
    [InlineData(2027, 1, 11, 11)]
    [InlineData(2027, 1, 17, 11)]
    [InlineData(2027, 1, 18, 18)]
    public void MontagStimmtAuchAmSonntag(int jahr, int monat, int tag, int montag) =>
        Assert.Equal(new DateOnly(jahr, monat, montag), Ansicht.Montag(new DateOnly(jahr, monat, tag)));
}
