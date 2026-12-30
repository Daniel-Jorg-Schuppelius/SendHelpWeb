using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SendHelp.Server.Alarm;
using SendHelp.Server.Vertrag;

namespace SendHelp.Server.Tests;

/// <summary>Was die Durchsicht auf Fehler, Sicherheit und Lücken ergeben hat.</summary>
public sealed class ScanTests : Webtest {
    private T Dienst<T>() where T : notnull => _dienst.Services.GetRequiredService<T>();

    private long ZweiterKunde() {
        _dienst.Kundencodes.KundeAnlegen("Andere GmbH");
        return Dienst<Kunden>().Liste().Single(k => k.Name == "Andere GmbH").Id;
    }

    [Fact]
    public async Task EineReiheWandertMitIhrerMeldungZumAnderenKunden() {
        await Meldung();
        var andere = ZweiterKunde();
        var (meldungen, termine, serien) = (Dienst<Meldungen>(), Dienst<Termine>(), Dienst<Serien>());
        var id = meldungen.SelbstAnlegen(1, null, Herkunft.Telefon, Dringlichkeit.Frage, "Wartung", null)!.Value;
        var termin = termine.Speichern(null, 1, id, _dienst.Uhr.Jetzt.UtcDateTime.AddDays(1), 60, Terminart.VorOrt, "Wartung", null)!.Value;
        serien.Beginnen(termin, Takt.Woche, false, null);
        var reihe = termine.Lesen(termin)!.SerieId!.Value;
        Assert.True(termine.DerReihe(reihe).Count > 10);

        Assert.True(meldungen.Umhaengen(id, andere, null));
        Assert.All(termine.DerReihe(reihe), t => Assert.Equal(andere, t.KundeId));
        Assert.Equal(andere, serien.Lesen(reihe)!.KundeId); // Auch was künftig eingetragen wird, gehört dem neuen Kunden.
    }

    [Fact]
    public void WasMitEinerZeitAusgeliefertWirdGibtIhrEinenNeuenStand() {
        _dienst.Kundencodes.KundeAnlegen("Muster & Söhne");
        var (zeiten, kunden, anmeldung) = (Dienst<Zeiten>(), Dienst<Kunden>(), Dienst<Anmeldung>());
        zeiten.Eintragen(1, null, new DateOnly(2027, 1, 11), 30, "Drucker", null, 1);
        long Neues(long seit, Func<AnbindungZeit, bool> passt) {
            var abruf = zeiten.Seit(seit);
            Assert.True(passt(Assert.Single(abruf.Zeiten)));
            Assert.Empty(zeiten.Seit(abruf.Stand).Zeiten);
            return abruf.Stand;
        }
        var stand = Neues(0, z => z.Projekt is null);
        kunden.ProjektSetzen(1, "P-7");
        stand = Neues(stand, z => z.Projekt == "P-7");
        kunden.ProjektSetzen(1, "P-7"); // Dasselbe noch einmal ändert nichts.
        Assert.Empty(zeiten.Seit(stand).Zeiten);
        Assert.Null(kunden.StammdatenSpeichern(1, new Stammdaten("Muster AG", null, null, null, null, null)));
        stand = Neues(stand, z => z.Kunde == "Muster AG");
        Assert.Null(anmeldung.Aendern(1, "Daniel", "daniel@example.org"));
        stand = Neues(stand, z => z.BetreuerMail == "daniel@example.org");
        anmeldung.Anlegen("Anna");
        Assert.True(anmeldung.Loeschen(1));
        Neues(stand, z => z.Betreuer is null);
    }

    [Fact]
    public async Task EineSperreUeberlebtDieLoeschfrist() {
        var (platz, id) = await Meldung();
        var arbeitsplaetze = _dienst.Arbeitsplaetze;
        Assert.True(arbeitsplaetze.Sperren(arbeitsplaetze.Liste().Single().Id));
        Assert.True(Dienst<Meldungen>().Loeschen(id));
        _dienst.Uhr.Jetzt += TimeSpan.FromDays(Dienst<Loeschfristen>().Arbeitsplatz + 1);
        using var loeschung = new Loeschung(Dienst<Datenbank>(), Dienst<Loeschfristen>(), Dienst<Zugriffsprotokoll>(), _dienst.Uhr, NullLogger<Loeschung>.Instance);
        loeschung.Loeschen();
        Assert.True(Assert.Single(arbeitsplaetze.Liste()).Gesperrt);
        platz.Dispose();
    }

    [Fact]
    public async Task ErledigtesLaesstSichWiederOeffnen() {
        var (platz, id) = await Meldung();
        await Angemeldet();
        var seite = $"/meldung/{id}";
        Assert.DoesNotContain("Wieder öffnen", await _browser.GetStringAsync(seite), StringComparison.Ordinal);
        Dienst<Meldungen>().StatusSetzen(id, MeldungsStatus.Erledigt, null, null, Weg.Pc, 1);
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, seite, seite + "?handler=WiederOeffnen")).StatusCode);
        Assert.Equal(MeldungsStatus.Gesehen, (await platz.Auskunft(id)).Status); // Auch der Kunde sieht sie wieder als offen.
        Assert.Equal(HttpStatusCode.NotFound, (await Absenden(_browser, seite, $"/meldung/{Guid.NewGuid()}?handler=WiederOeffnen")).StatusCode);
    }

    [Fact]
    public async Task EinAbgehakterTerminLaesstSichZuruecknehmen() {
        await Meldung();
        await Angemeldet();
        var termine = Dienst<Termine>();
        var id = termine.Speichern(null, 1, null, _dienst.Uhr.Jetzt.UtcDateTime.AddHours(-2), 60, Terminart.VorOrt, "Wartung", null, 1)!.Value;
        var seite = $"/termin/{id}";
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, seite, seite + "?handler=Erledigt", ("minuten", "45"))).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, seite, seite + "?handler=Erledigt", ("minuten", "45"))).StatusCode);
        Assert.True(termine.Lesen(id)!.Erledigt);
        Assert.Equal(45, Assert.Single(Dienst<Zeiten>().NichtAbgerechnet()).Minuten); // Der zweite Klick trägt nichts doppelt ein.
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, seite, seite + "?handler=Offen")).StatusCode);
        Assert.False(termine.Lesen(id)!.Erledigt);
    }

    [Fact]
    public async Task DerTextEinerSelbstNotiertenMeldungLaesstSichAendern() {
        var (_, vomKunden) = await Meldung();
        await Angemeldet();
        var eigene = Dienst<Meldungen>().SelbstAnlegen(1, null, Herkunft.Telefon, Dringlichkeit.Frage, "Druker geht nicht", null)!.Value;
        var seite = $"/meldung/{eigene}/aendern";
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, seite, seite, ("dringlichkeit", "Frage"), ("wo", "k1"), ("text", "Drucker geht nicht\r\nSeit heute"))).StatusCode);
        Assert.Equal("Drucker geht nicht\nSeit heute", Dienst<Meldungen>().Einzelheiten(eigene)!.Meldung.Text);
        // Was der Kunde geschrieben hat, bleibt.
        var fremd = $"/meldung/{vomKunden}/aendern";
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, fremd, fremd, ("dringlichkeit", "Stoert"), ("text", "Anders"))).StatusCode);
        Assert.Equal("Outlook öffnet sich nicht.", Dienst<Meldungen>().Einzelheiten(vomKunden)!.Meldung.Text);
    }

    [Fact]
    public async Task HealthSagtObDerDienstArbeitet() {
        using var http = _dienst.CreateClient();
        Assert.Equal("""{"status":"ok"}""", await http.GetStringAsync("/health"));
        Dienst<Lebenszeichen>().Alarmrunde();
        _dienst.Uhr.Jetzt += TimeSpan.FromMinutes(10); // Die Alarmierung hat sich seitdem nicht mehr gerührt.
        var antwort = await http.GetAsync("/health");
        Assert.Equal((HttpStatusCode.ServiceUnavailable, """{"status":"gestoert"}"""), (antwort.StatusCode, await antwort.Content.ReadAsStringAsync()));
    }

    [Fact]
    public void EineSicherungLaesstSichZurueckholen() {
        var ordner = Directory.CreateTempSubdirectory("sendhelp-test-").FullName;
        try {
            var (ziel, sicherung) = (Path.Combine(ordner, "sendhelp.db"), Path.Combine(ordner, "sicherung.db"));
            var datenbank = new Datenbank(ziel);
            void KundeAnlegen(string name) {
                using var db = datenbank.Oeffnen();
                db.Ausfuehren("INSERT INTO kunden (name, code_hash, code_gueltig_bis) VALUES ($name, $name, 0)", ("$name", name));
            }
            KundeAnlegen("Vorher");
            datenbank.SichernNach(sicherung);
            KundeAnlegen("Danach");
            SqliteConnection.ClearAllPools(); // Wie nach dem Anhalten des Dienstes.

            using var ausgabe = new StringWriter();
            File.WriteAllText(Path.Combine(ordner, "quatsch.db"), "keine Datenbank");
            Assert.Equal(1, Wiederherstellung.Ausfuehren(["wiederherstellen", Path.Combine(ordner, "quatsch.db"), "ja"], ziel, ausgabe));
            Assert.Equal(1, Wiederherstellung.Ausfuehren(["wiederherstellen", ziel, "ja"], ziel, ausgabe));
            Assert.Equal(0, Wiederherstellung.Ausfuehren(["wiederherstellen", sicherung], ziel, ausgabe)); // Ohne "ja" nur ansehen.
            Assert.Contains("1 Kunden", ausgabe.ToString(), StringComparison.Ordinal);
            Assert.False(File.Exists(ziel + ".vorher"));

            Assert.Equal(0, Wiederherstellung.Ausfuehren(["wiederherstellen", sicherung, "ja"], ziel, ausgabe));
            using (var db = new Datenbank(ziel).Oeffnen()) {
                Assert.Equal("Vorher", db.Wert<string>("SELECT group_concat(name) FROM kunden"));
            }
            SqliteConnection.ClearAllPools();
            using var vorher = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = ziel + ".vorher", Pooling = false }.ToString());
            vorher.Open();
            Assert.Equal(2, vorher.Wert<long>("SELECT COUNT(*) FROM kunden")); // Die bisherige bleibt vollständig liegen.
        } finally {
            SqliteConnection.ClearAllPools();
            Directory.Delete(ordner, true);
        }
    }

    [Fact]
    public void ZuVieleBilderZugleichWerdenAbgewiesen() {
        using var bremse = new Bildbremse();
        var plaetze = Enumerable.Range(1, Bildbremse.Gleichzeitig).Select(nr => bremse.Belegen(nr)).ToList();
        Assert.Equal(429, Assert.Throws<ApiFehler>(() => bremse.Belegen(99)).Status);
        plaetze.ForEach(p => p.Dispose());
        for (var i = 1; i < Bildbremse.JeArbeitsplatz; i++) {
            bremse.Belegen(1).Dispose();
        }
        Assert.Equal(429, Assert.Throws<ApiFehler>(() => bremse.Belegen(1)).Status); // Einer allein auch nicht beliebig oft.
        bremse.Belegen(2).Dispose();
    }

    [Fact]
    public void DasMailkennwortGehtNieUnverschluesseltDurchsNetz() {
        var mail = new Maileinstellungen { An = "a@example.org", Server = "smtp.example.org", Port = 587, Benutzer = "post", Kennwort = "geheim" };
        Assert.Contains("nur verschlüsselt", mail.Fehler(), StringComparison.Ordinal);
        Assert.Null(new Maileinstellungen { An = mail.An, Server = mail.Server, Benutzer = "post", Kennwort = "geheim", Verschluesselt = true }.Fehler());
        Assert.Null(new Maileinstellungen { An = mail.An, Server = "127.0.0.1", Benutzer = "post", Kennwort = "geheim" }.Fehler());
    }

    [Fact]
    public void EinVerschobenerTerminLandetNichtHinterDemEndeDerReihe() {
        var zeiten = new Servicezeiten { Land = Bundesland.Brandenburg, Tage = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday] };
        var (feiertag, beginn) = (new DateOnly(2026, 5, 1), new DateTime(2026, 4, 24, 10, 0, 0));
        Assert.NotNull(zeiten.Frei(feiertag)); // Freitag, Tag der Arbeit.
        Serie Reihe(DateOnly bis) => new(0, 0, beginn, 60, Terminart.VorOrt, null, null, Takt.Woche, true, bis, 1);
        Assert.Null(Reihe(feiertag).Um(1, zeiten));
        Assert.Equal(new DateOnly(2026, 5, 4), DateOnly.FromDateTime(zeiten.Ortszeit(Reihe(new DateOnly(2026, 5, 4)).Um(1, zeiten)!.Value)));
    }

    [Fact]
    public async Task DasAndereProgrammDarfEinenNeuenKundenWiederholen() {
        using var plugin = _dienst.MitSchluessel(Dienst<Anbindungen>().Anlegen("workDiary"));
        var eingabe = new AnbindungKundeEingabe("Neu GmbH", "wd-1", "Frau Neu", null, null, null, null);
        var erste = await plugin.PostAsJsonAsync("/api/v1/anbindung/kunden", eingabe).Lesen<AnbindungKunde>();
        // Die Antwort ging verloren, das Programm schickt dasselbe noch einmal.
        var zweite = await plugin.PostAsJsonAsync("/api/v1/anbindung/kunden", eingabe with { Telefon = "030 1" }).Lesen<AnbindungKunde>();
        Assert.Equal((erste.Id, "030 1"), (zweite.Id, zweite.Telefon));
        Assert.Single(Dienst<Kunden>().Liste());
    }

    [Fact]
    public void ImZugriffsprotokollStehtWerEsWar() {
        var mit = Zugriff.Lesen("2027-01-11T10:00:00+01:00 192.0.2.1 POST /loeschen/kunde/1 302 Anna%20Beispiel")!;
        Assert.Equal(("Anna Beispiel", 302), (mit.Wer, mit.Status));
        Assert.Null(Zugriff.Lesen("2027-01-11T10:00:00+01:00 192.0.2.1 GET /anmelden 200")!.Wer); // Zeilen von früher.
        Assert.Null(Zugriff.Lesen("2027-01-11T10:00:00+01:00 192.0.2.1 GET /a 200 x y"));
    }
}
