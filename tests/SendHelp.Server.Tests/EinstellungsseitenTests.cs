using System.Net;
using SendHelp.Server.Web;
using SendHelp.Server.Vertrag;
using Microsoft.Extensions.DependencyInjection;

namespace SendHelp.Server.Tests;

/// <summary>Servicezeiten, Zugriffe und die Übergabe an workDiary. Die Testuhr steht auf Montag, dem 11.01.2027, 10:00 Uhr Ortszeit.</summary>
public sealed class EinstellungsseitenTests : Webtest {
    private T Dienst<T>() where T : notnull => _dienst.Services.GetRequiredService<T>();

    private async Task<string> Text(string seite) => WebUtility.HtmlDecode(await _browser.GetStringAsync(seite));

    private static async Task<string> Text(HttpResponseMessage antwort) => WebUtility.HtmlDecode(await antwort.Content.ReadAsStringAsync());

    // ---- Servicezeiten ----

    [Theory]
    [InlineData(2024, "31.03.")]
    [InlineData(2025, "20.04.")]
    [InlineData(2026, "05.04.")]
    [InlineData(2027, "28.03.")]
    [InlineData(2038, "25.04.")] // Der späteste mögliche Tag
    [InlineData(2049, "18.04.")] // Eine der Ausnahmen der Osterformel
    public void OsternStimmt(int jahr, string tag) =>
        Assert.Equal(tag, Feiertage.Im(jahr, Bundesland.Brandenburg).Single(f => f.Name == "Ostersonntag").Tag.ToString("dd.MM.", null));

    [Theory]
    [InlineData(Bundesland.Brandenburg, 12)]
    [InlineData(Bundesland.Berlin, 10)]
    [InlineData(Bundesland.Bayern, 12)]
    [InlineData(Bundesland.BadenWuerttemberg, 12)]
    [InlineData(Bundesland.Sachsen, 11)]
    [InlineData(Bundesland.Hessen, 10)]
    [InlineData(Bundesland.Saarland, 12)]
    [InlineData(Bundesland.Hamburg, 10)]
    public void JedesLandHatSeineFeiertage(Bundesland land, int anzahl) => Assert.Equal(anzahl, Feiertage.Im(2027, land).Count);

    [Fact]
    public void BussUndBettagIstDerMittwochVorDemLetztenSonntagVorDemAdvent() {
        Assert.Equal("Buß- und Bettag", Feiertage.Am(new(2027, 11, 17), Bundesland.Sachsen));
        Assert.Equal("Buß- und Bettag", Feiertage.Am(new(2028, 11, 22), Bundesland.Sachsen));
        Assert.Null(Feiertage.Am(new(2027, 11, 17), Bundesland.Brandenburg));
    }

    private Task<HttpResponseMessage> Speichern(string von, string bis, string land, params string[] tage) =>
        Absenden(_browser, "/servicezeiten", "/servicezeiten", [("von", von), ("bis", bis), ("land", land), ("hinweis", "Bin heute unterwegs."), .. tage.Select(t => ("tage", t))]);

    [Fact]
    public async Task NeueServicezeitenGeltenSofortUndNachEinemNeustart() {
        var platz = await _dienst.Arbeitsplatz(_dienst.Kundencodes.KundeAnlegen("Muster"));
        await Angemeldet();
        Assert.True((await platz.GetAsync("/api/v1/info").Lesen<Info>()).Besetzt);
        Assert.Contains("Gerade ist Servicezeit, bis 17:00 Uhr.", await Text("/servicezeiten"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await Speichern("13:00", "18:30", "Brandenburg", "Monday", "Wednesday")).StatusCode);
        var info = await platz.GetAsync("/api/v1/info").Lesen<Info>();
        Assert.Equal((false, new TimeOnly(18, 30), "Bin heute unterwegs."), (info.Besetzt, info.Bis, info.Hinweis));
        Assert.Equal(new DateTime(2027, 1, 11, 12, 0, 0, DateTimeKind.Utc), info.WiederBesetztUm);

        var frisch = new Servicezeiten();
        new Servicespeicher(Dienst<Datenbank>(), Dienst<Ablage>(), frisch).Laden();
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Wednesday], frisch.Tage);
        Assert.Equal((new TimeOnly(13, 0), Bundesland.Brandenburg), (frisch.Von, frisch.Land));
        Assert.Contains("Karfreitag", await Text("/servicezeiten"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("17:00", "08:00", "Das Ende muss nach dem Beginn liegen.", "Monday")]
    [InlineData("quatsch", "08:00", "Das Ende muss nach dem Beginn liegen.", "Monday")]
    [InlineData("08:00", "17:00", "Bitte mindestens einen Tag wählen.")]
    public async Task FalscheServicezeitenWerdenNichtGespeichert(string von, string bis, string fehler, params string[] tage) {
        await Angemeldet();
        Assert.Contains(fehler, await Text(await Speichern(von, bis, "", tage)), StringComparison.Ordinal);
        Assert.Equal((5, new TimeOnly(8, 0)), (Dienst<Servicezeiten>().Tage.Length, Dienst<Servicezeiten>().Von));
    }

    [Fact]
    public async Task ImUrlaubIstGeschlossenUndDieRueckkehrStimmt() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        await Angemeldet();
        Dienst<Termine>().Speichern(null, 1, null, new DateTime(2027, 1, 14, 9, 0, 0, DateTimeKind.Utc), 60, Terminart.VorOrt, null, null);
        await Absenden(_browser, "/servicezeiten", "/servicezeiten?handler=Frei", ("von", "2027-01-11"), ("bis", "2027-01-22"), ("name", "Winterurlaub"));
        var zeiten = Dienst<Servicezeiten>();
        var info = zeiten.Auskunft(_dienst.Uhr.Jetzt.UtcDateTime);
        Assert.Equal((false, new DateTime(2027, 1, 25, 7, 0, 0, DateTimeKind.Utc)), (info.Besetzt, info.WiederBesetztUm));
        Assert.Null(zeiten.BesetztSeit(_dienst.Uhr.Jetzt.UtcDateTime));
        Assert.Equal("Montag 25.01. 9:00", Dienst<Ansicht>().NaechsterMorgenText());
        var seite = await Text("/servicezeiten");
        Assert.Contains("Gerade ist keine Servicezeit (Winterurlaub). Weiter geht es am Montag, 25.01.2027, um 08:00 Uhr.", seite, StringComparison.Ordinal);
        Assert.Contains("ein Termin in dieser Zeit", seite, StringComparison.Ordinal);
        Assert.Contains("Winterurlaub", await Text("/termine"), StringComparison.Ordinal);

        Assert.Contains("Der letzte Tag muss nach dem ersten liegen", await Text(await Absenden(_browser, "/servicezeiten", "/servicezeiten?handler=Frei",
            ("von", "2027-02-11"), ("bis", "2027-02-10"))), StringComparison.Ordinal);
        await Absenden(_browser, "/servicezeiten", "/servicezeiten?handler=FreiLoeschen", ("id", "1"));
        Assert.True(zeiten.Auskunft(_dienst.Uhr.Jetzt.UtcDateTime).Besetzt);
    }

    // ---- Zugriffe ----

    [Fact]
    public async Task ZugriffeNennenWerZugangHatteUndWerNicht() {
        var ordner = Path.Combine(Path.GetDirectoryName(_dienst.Datenbankpfad)!, "protokoll");
        Directory.CreateDirectory(ordner);
        await File.WriteAllLinesAsync(Path.Combine(ordner, "zugriff-2027-01-09.log"), [
            "2027-01-09T03:00:00+01:00 203.0.113.7 GET /wp-login.php 404", "2027-01-09T03:00:01+01:00 203.0.113.7 POST /anmelden 200",
            "2027-01-09T03:00:02+01:00 203.0.113.7 GET /anmelden 200", "2027-01-09T03:00:03+01:00 203.0.113.7 GET /uebersicht.css 200",
            "2027-01-09T03:00:04+01:00 203.0.113.7 GET / 302", "2027-01-09T08:00:00+01:00 198.51.100.4 GET /api/v1/info 200",
            "2027-01-09T08:01:00+01:00 198.51.100.4 GET /api/v1/info 401", "2027-01-09T09:00:00+01:00 192.0.2.20 POST /anmelden 302",
            "2027-01-09T09:00:01+01:00 192.0.2.21 GET /live 499", "abgeschnitt"]);
        var besucher = Dienst<Zugriffsprotokoll>().Auswerten([new(2027, 1, 9)], null, 10).Besucher.ToDictionary(b => b.Adresse);
        Assert.Equal((Zugang.Keiner, 5, 2, 1), (besucher["203.0.113.7"].Zugang, besucher["203.0.113.7"].Anfragen, besucher["203.0.113.7"].Abgewiesen, besucher["203.0.113.7"].Fehlanmeldungen));
        Assert.Equal((Zugang.Programm, 1), (besucher["198.51.100.4"].Zugang, besucher["198.51.100.4"].Abgewiesen));
        Assert.Equal((Zugang.Webseite, Zugang.Keiner, 0), (besucher["192.0.2.20"].Zugang, besucher["192.0.2.21"].Zugang, besucher["192.0.2.21"].Abgewiesen));

        Assert.Equal(HttpStatusCode.Redirect, (await _browser.GetAsync("/zugriffe")).StatusCode); // Nur für Angemeldete.
        foreach (var offen in new[] { "/uebersicht.css", "/sendhelp.js", "/favicon.ico", "/anmelden" }) { // Was jeder bekommt, zählt nicht als Zugang.
            Assert.Equal(HttpStatusCode.OK, (await _browser.GetAsync(offen)).StatusCode);
            Assert.Equal(Zugang.Keiner, new Zugriff(default, "192.0.2.1", "GET", offen, 200).Art);
        }
        await Angemeldet();
        Assert.DoesNotContain("203.0.113.7", await Text("/zugriffe"), StringComparison.Ordinal); // Voreingestellt ist heute.
        var ohne = await Text("/zugriffe?tag=alle&art=abgewiesen");
        Assert.Contains("203.0.113.7", ohne, StringComparison.Ordinal);
        Assert.DoesNotContain("198.51.100.4", ohne, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await _browser.GetAsync("/zugriffe?tag=../../geheim")).StatusCode);

        var einzeln = await Text(await Absenden(_browser, "/zugriffe?tag=alle", "/zugriffe", ("adresse", "203.0.113.7"), ("tag", "alle")));
        Assert.Contains("5 Anfragen, davon 2 abgewiesen und 1 falsche Anmeldungen", einzeln, StringComparison.Ordinal);
        Assert.Contains("GET /wp-login.php", einzeln, StringComparison.Ordinal);
        Assert.True(einzeln.IndexOf("03:00:04", StringComparison.Ordinal) < einzeln.IndexOf("03:00:00", StringComparison.Ordinal)); // Neueste oben.
    }

    // ---- workDiary ----

    [Fact]
    public async Task UebergabeFindetFreieUhrzeitenUndBleibtBeimZweitenMalGleich() {
        _dienst.Kundencodes.KundeAnlegen("Muster \"Nord\"");
        _dienst.Kundencodes.KundeAnlegen("Andere");
        await Angemeldet();
        var zeiten = Dienst<Zeiten>();
        zeiten.Eintragen(1, null, new(2027, 1, 7), 45, "Drucker; \"Tür\"");
        zeiten.Eintragen(2, null, new(2027, 1, 7), 60, "Vor Ort", new TimeOnly(8, 30));
        zeiten.Eintragen(1, null, new(2027, 1, 7), 30, "=1+1");
        zeiten.Eintragen(1, null, new(2026, 12, 7), 30, "Dezember");
        Assert.Contains("fehlt oben noch deine E-Mail-Adresse", await Text("/zeiten/uebergabe"), StringComparison.Ordinal);
        Assert.Contains("stimmt nicht", await Text(await Absenden(_browser, "/zeiten/uebergabe", "/zeiten/uebergabe?handler=Zuordnung", ("mail", "quatsch"))), StringComparison.Ordinal);
        await Absenden(_browser, "/zeiten/uebergabe", "/zeiten/uebergabe?handler=Zuordnung", ("mail", "ich@example.org"), ("projekt[2]", " P-0042 "));

        Task<HttpResponseMessage> Datei() => Absenden(_browser, "/zeiten/uebergabe?monat=2027-01", "/zeiten/uebergabe?handler=Datei", ("ids", "1,2,3"));
        var kennung = zeiten.NichtAbgerechnet().ToDictionary(z => z.Id, z => z.Kennung);
        var erste = await (await Datei()).Content.ReadAsByteArrayAsync();
        Assert.Equal("user_email;date;start_time;end_time;project;description;external_id\r\n"
            // 45 Minuten passen vor 8:30 nicht mehr, 30 schon.
            + $"\"ich@example.org\";2027-01-07;08:00;08:30;\"Muster \"\"Nord\"\"\";\"=1+1\";sendhelp-{kennung[3]}\r\n"
            + $"\"ich@example.org\";2027-01-07;08:30;09:30;\"P-0042\";\"Vor Ort\";sendhelp-{kennung[2]}\r\n"
            + $"\"ich@example.org\";2027-01-07;09:30;10:15;\"Muster \"\"Nord\"\"\";\"Drucker; \"\"Tür\"\"\";sendhelp-{kennung[1]}\r\n",
            System.Text.Encoding.UTF8.GetString(erste));
        zeiten.Eintragen(1, null, new(2027, 1, 7), 15, "Später", new TimeOnly(8, 0));
        Assert.Equal(erste, await (await Datei()).Content.ReadAsByteArrayAsync());

        var antwort = await Absenden(_browser, "/zeiten/uebergabe", "/zeiten/uebergabe?handler=Fertig", ("ids", "1,2,3"), ("monat", "2027-01"));
        Assert.Equal("/zeiten/uebergabe?monat=2027-01&fertig=3", antwort.Headers.Location!.OriginalString);
        Assert.Equal(["Dezember", "Später"], zeiten.NichtAbgerechnet().Select(z => z.Wofuer));
        Assert.Contains("Davon ist nichts mehr offen.", await Text(await Datei()), StringComparison.Ordinal);
    }

    [Fact]
    public void KennungWirdNachDemLoeschenNieNochEinmalVergeben() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        var zeiten = Dienst<Zeiten>();
        zeiten.Eintragen(1, null, new(2027, 1, 7), 45, null);
        var alte = zeiten.NichtAbgerechnet().Single();
        zeiten.Loeschen(alte.Id);
        zeiten.Eintragen(1, null, new(2027, 1, 7), 30, null);
        var neue = zeiten.NichtAbgerechnet().Single();
        Assert.Equal(alte.Id, neue.Id); // Genau deshalb taugt die Nummer nicht.
        Assert.NotEqual(alte.Kennung, neue.Kennung);
    }

    [Fact]
    public void VollerTagUndGanzerTagBrechenNicht() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        var zeiten = Dienst<Zeiten>();
        foreach (var minuten in new[] { 1440, 1440, 700, 1 }) {
            zeiten.Eintragen(1, null, new(2027, 1, 7), minuten, null);
        }
        Assert.Equal(4, Dienst<Uebergabe>().Planen(zeiten.NichtAbgerechnet()).Count);
    }

    [Fact]
    public async Task UhrUndTerminBringenIhreUhrzeitMit() {
        var (_, id) = await Meldung();
        await Angemeldet();
        Dienst<Uhren>().Starten(id, 1);
        _dienst.Uhr.Jetzt += TimeSpan.FromMinutes(20);
        Dienst<Uhren>().Abrechnen(id, 1);
        Dienst<Uhren>().Starten(id, 1);
        _dienst.Uhr.Jetzt += TimeSpan.FromMinutes(5);
        Dienst<Uhren>().Anhalten(id, 1);
        Dienst<Uhren>().Starten(id, 1);
        _dienst.Uhr.Jetzt += TimeSpan.FromMinutes(5);
        Dienst<Uhren>().Abrechnen(id, 1); // Mit Pause gibt es keine ehrliche Uhrzeit.
        Dienst<Termine>().Speichern(null, 1, null, new DateTime(2027, 1, 11, 9, 10, 0, DateTimeKind.Utc), 60, Terminart.VorOrt, null, null);
        await Absenden(_browser, "/termin/1", "/termin/1?handler=Erledigt", ("minuten", "15"));
        Assert.Equal([new TimeOnly(10, 0), null, new TimeOnly(10, 10)], Dienst<Zeiten>().ZurMeldung(id).Concat(Dienst<Zeiten>().NichtAbgerechnet().Where(z => z.MeldungId is null)).Select(z => z.Beginn));
        Assert.Contains("10:10 bis 10:25", await Text("/zeiten"), StringComparison.Ordinal);
        await Absenden(_browser, "/zeit/1", "/zeit/1", ("tag", "2027-01-11"), ("minuten", "20"), ("beginn", "07:45"));
        Assert.Equal(new TimeOnly(7, 45), Dienst<Zeiten>().Eintrag(1)!.Beginn);
        Assert.Contains("Die Uhrzeit stimmt nicht.", await Text(await Absenden(_browser, "/zeit/1", "/zeit/1", ("tag", "2027-01-11"), ("minuten", "20"), ("beginn", "25:00"))), StringComparison.Ordinal);
    }
}
