using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using SendHelp.Server.Vertrag;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace SendHelp.Server.Tests;

public sealed class LoeschTests : IDisposable {
    private readonly Testdienst _dienst = new();
    private readonly Loeschung _loeschung;
    private readonly HttpClient _empfaenger;

    public LoeschTests() {
        _loeschung = new Loeschung(_dienst.Services.GetRequiredService<Datenbank>(), _dienst.Services.GetRequiredService<Loeschfristen>(), _dienst.Services.GetRequiredService<Zugriffsprotokoll>(),
            _dienst.Uhr, NullLogger<Loeschung>.Instance);
        _empfaenger = _dienst.Empfaenger();
    }

    public void Dispose() {
        _loeschung.Dispose();
        _dienst.Dispose();
    }

    private Meldungen Meldungen => _dienst.Services.GetRequiredService<Meldungen>();

    private async Task<Guid> Melden(HttpClient platz, string text = "Text") {
        var m = _dienst.Meldung(text: text) with {
            Diagnose = JsonElement.Parse("""{"gruppen":[{"schluessel":"geraet","titel":"Gerät","werte":[{"name":"Name","wert":"GEHEIMGERAET"}]}]}"""),
        };
        (await platz.Melden(m)).EnsureSuccessStatusCode();
        (await platz.PutAsync($"/api/v1/meldungen/{m.Id}/screenshot", new ByteArrayContent(Testbild.Png()))).EnsureSuccessStatusCode();
        return m.Id;
    }

    private Task<HttpClient> Platz() => _dienst.Arbeitsplatz(_dienst.Kundencodes.KundeAnlegen("Muster"));

    private bool Steht(string text) => Directory.GetFiles(Path.GetDirectoryName(_dienst.Datenbankpfad)!, "test.db*").Any(f => {
        using var datei = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var kopie = new MemoryStream();
        datei.CopyTo(kopie);
        return kopie.GetBuffer().AsSpan(0, (int)kopie.Length).IndexOf(Encoding.UTF8.GetBytes(text)) >= 0;
    });

    private (int Rueckgabe, string Text) Verwalten(params string[] befehl) {
        using var ausgabe = new StringWriter();
        var rueckgabe = Verwaltung.Ausfuehren(befehl, _dienst.Services, ausgabe);
        return (rueckgabe, ausgabe.ToString());
    }

    [Fact]
    public void ErfassteZeitenVerschwindenNachDreiJahren() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        var zeiten = _dienst.Services.GetRequiredService<Zeiten>();
        zeiten.Eintragen(1, null, new DateOnly(2027, 1, 11), 30, "Termin");
        Assert.Equal(0, Nach(1094).Zeiten);
        Assert.Equal(1, Nach(1).Zeiten);
    }

    [Fact]
    public void TermineVerschwindenNachEinemJahr() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        _dienst.Services.GetRequiredService<Termine>().Speichern(null, 1, null, _dienst.Uhr.Jetzt.UtcDateTime, 60, Terminart.VorOrt, "Titel", null);
        Assert.Equal(0, Nach(364).Termine);
        Assert.Equal(1, Nach(1).Termine);
    }

    private Geloescht Nach(double tage) {
        _dienst.Uhr.Jetzt += TimeSpan.FromDays(tage);
        return _loeschung.Loeschen();
    }

    [Fact]
    public async Task ErledigtesVerschwindetInStufen() {
        var id = await Melden(await Platz());
        Assert.False(Nach(60).Etwas); // Offen zählt noch keine Frist außer der für alte Bilder.
        (await _empfaenger.Setzen(id, MeldungsStatus.Erledigt)).EnsureSuccessStatusCode();
        Assert.Null(Meldungen.Bild(id)); // Ohne auf den stündlichen Lauf zu warten.
        Assert.False(Nach(29.99).Etwas);
        Assert.Equal(new Geloescht(0, 1, 0, 0), Nach(0.01));
        Assert.Null(Meldungen.Einzelheiten(id)!.Diagnose);
        Assert.False(Nach(334.99).Etwas);
        // Der Arbeitsplatz hat sich seit der Meldung nicht mehr gezeigt und verschwindet mit ihr.
        Assert.Equal(new Geloescht(0, 0, 1, 0, 1), Nach(0.01));
        Assert.Null(Meldungen.Einzelheiten(id));
    }

    [Fact]
    public async Task BildIstNachDemErledigenAuchAusDenDateienWeg() {
        var platz = await Platz();
        var id = await Melden(platz);
        var andere = await Melden(platz);
        const string spur = "BILDSPUR-IM-SCREENSHOT";
        using (var db = _dienst.Services.GetRequiredService<Datenbank>().Oeffnen()) {
            db.Ausfuehren("UPDATE screenshots SET daten = $daten WHERE meldung_id = $id", ("$daten", Encoding.UTF8.GetBytes(spur)), ("$id", id.ToString()));
        }
        (await _empfaenger.Setzen(id, MeldungsStatus.Gesehen)).EnsureSuccessStatusCode();
        Assert.NotNull(Meldungen.Bild(id));
        Assert.True(Steht(spur));
        (await _empfaenger.Setzen(id, MeldungsStatus.Erledigt)).EnsureSuccessStatusCode();
        Assert.False(Steht(spur));
        Assert.NotNull(Meldungen.Bild(andere));

        // Meldet der Kunde "besteht noch", bleibt es weg.
        (await platz.PostAsync($"/api/v1/meldungen/{id}/wieder-oeffnen", null)).EnsureSuccessStatusCode();
        Assert.False(Meldungen.Einzelheiten(id)!.Meldung.HatScreenshot);
    }

    [Fact]
    public async Task AltesBildEinerErledigtenMeldungVerschwindetBeimNaechstenLauf() {
        var id = await Melden(await Platz());
        using (var db = _dienst.Services.GetRequiredService<Datenbank>().Oeffnen()) {
            db.Ausfuehren("UPDATE meldungen SET status = 'Erledigt'"); // Wie von einer älteren Version hinterlassen.
        }
        Assert.Equal(new Geloescht(1, 0, 0, 0), Nach(0));
        Assert.Null(Meldungen.Bild(id));
    }

    [Fact]
    public async Task OffeneMeldungVerliertErstDieDiagnoseUndVerschwindetNachEinemJahr() {
        var id = await Melden(await Platz());
        var offen = await _empfaenger.Liste();
        Assert.Equal(new Geloescht(1, 1, 0, 0), Nach(90));
        var danach = await _empfaenger.Liste(offen.Stand);
        Assert.Equal(id, Assert.Single(danach.Meldungen).Id);
        Assert.Null(Meldungen.Einzelheiten(id)!.Diagnose);

        // Jeder Statuswechsel zeigt, dass noch jemand daran arbeitet.
        (await _empfaenger.Setzen(id, MeldungsStatus.Gesehen)).EnsureSuccessStatusCode();
        Assert.False(Nach(364.99).Etwas);
        var stand = (await _empfaenger.Liste()).Stand;
        Assert.Equal(1, Nach(0.01).Meldungen);
        var weg = Assert.Single((await _empfaenger.Liste(stand)).Meldungen);
        Assert.Equal((id, MeldungsStatus.Erledigt, ""), (weg.Id, weg.Status, weg.Text));
        Assert.Empty((await _empfaenger.Liste()).Meldungen);
    }

    [Fact]
    public async Task NurDieDiagnoseZuVerlierenSagtDerServerDemEmpfaengerAuch() {
        var platz = await Platz();
        var m = _dienst.Meldung() with {
            Diagnose = JsonElement.Parse("""{"gruppen":[{"schluessel":"geraet","titel":"Gerät","werte":[]}]}"""),
        };
        (await platz.Melden(m)).EnsureSuccessStatusCode();
        var stand = (await _empfaenger.Liste()).Stand;
        Assert.Equal(new Geloescht(0, 1, 0, 0), Nach(90));
        Assert.Equal(m.Id, Assert.Single((await _empfaenger.Liste(stand)).Meldungen).Id);
    }

    [Fact]
    public async Task ArbeitsplatzBleibtSolangeErSichMeldet() {
        var code = _dienst.Kundencodes.KundeAnlegen("Muster");
        var aktiv = await _dienst.Arbeitsplatz(code, "PC-AKTIV");
        await _dienst.Arbeitsplatz(code, "PC-ALT");
        _dienst.Uhr.Jetzt += TimeSpan.FromDays(200);
        (await aktiv.GetAsync("/api/v1/info")).EnsureSuccessStatusCode();
        Assert.Equal(new Geloescht(0, 0, 0, 0, 1), Nach(165));
        Assert.Equal("PC-AKTIV", Assert.Single(_dienst.Arbeitsplaetze.Liste()).Rechner);
        (await aktiv.GetAsync("/api/v1/info")).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task PcVerschwindetErstOhneBenutzerUndOhneLebenszeichen() {
        async Task<string> Pc(string name) => (await _dienst.CreateClient().PostAsJsonAsync("/api/v1/geraete",
            new GeraetAnmeldung(_dienst.Kundencodes.Anlegen("Muster"), name)).Lesen<RegistrierungAntwort>()).Schluessel;
        _dienst.Kundencodes.KundeAnlegen("Muster");
        var (leer, _, benutzt) = (await Pc("PC-LEER"), await Pc("PC-WEG"), await Pc("PC-BENUTZT"));
        var anna = _dienst.MitSchluessel((await _dienst.CreateClient().PostAsJsonAsync("/api/v1/registrierung",
            new Registrierung(null, "PC-BENUTZT", "anna") { Geraet = benutzt }).Lesen<RegistrierungAntwort>()).Schluessel);
        _dienst.Uhr.Jetzt += TimeSpan.FromDays(200);
        (await _dienst.MitSchluessel(leer).GetAsync("/api/v1/geraet")).EnsureSuccessStatusCode();
        (await anna.GetAsync("/api/v1/info")).EnsureSuccessStatusCode();
        Assert.Equal(new Geloescht(0, 0, 0, 0, Geraete: 1), Nach(165));
        Assert.Equal(["PC-BENUTZT", "PC-LEER"], _dienst.Geraete.ZumKunden(1).Select(g => g.Rechner));

        var meldung = await Melden(anna);
        Assert.True(_dienst.Zugangsloeschung.GeraetLoeschen(_dienst.Geraete.ZumKunden(1)[0].Id));
        Assert.Null(Meldungen.Einzelheiten(meldung));
        Assert.Empty(_dienst.Arbeitsplaetze.Liste());
        Assert.Equal(HttpStatusCode.Unauthorized, (await anna.GetAsync("/api/v1/info")).StatusCode);
        Assert.Equal(0, Verwalten("kunde-loeschen", "Muster", "ja").Rueckgabe);
        Assert.False(Steht("PC-LEER"));
    }

    [Fact]
    public async Task KundeLoeschenNimmtAllesMitUndLaesstAndereInRuhe() {
        const string geheim = "UNVERWECHSELBARER-MELDUNGSTEXT";
        var code = _dienst.Kundencodes.KundeAnlegen("Weg GmbH");
        var weg = await _dienst.Arbeitsplatz(code, "PC-WEGDAMIT");
        var (offen, erledigt) = (await Melden(weg, geheim), await Melden(weg, geheim));
        (await _empfaenger.Setzen(erledigt, MeldungsStatus.Erledigt)).EnsureSuccessStatusCode();
        var platz = await Platz();
        var bleibt = await Melden(platz);
        var stand = (await _empfaenger.Liste()).Stand;

        Assert.Equal(new Umfang(1, 2, 1), _dienst.Zugangsloeschung.KundeUmfang("Weg GmbH"));
        Assert.Contains("Noch nichts gelöscht", Verwalten("kunde-loeschen", "Weg GmbH").Text, StringComparison.Ordinal);
        Assert.NotNull(Meldungen.Einzelheiten(offen));

        Assert.Equal(0, Verwalten("kunde-loeschen", "Weg GmbH", "ja").Rueckgabe);
        foreach (var rest in new[] { geheim, "PC-WEGDAMIT", "Weg GmbH" }) {
            Assert.False(Steht(rest), rest);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await weg.GetAsync("/api/v1/info")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _dienst.CreateClient().PostAsJsonAsync("/api/v1/registrierung", new Registrierung(code, "PC", "anna"))).StatusCode);
        Assert.Equal(1, Verwalten("kunde-loeschen", "Weg GmbH", "ja").Rueckgabe);

        // Der laufende Empfänger verliert nur die gelöschten, und der Zähler läuft sauber weiter.
        var liste = await _empfaenger.Liste(stand);
        Assert.Equal(new[] { offen, erledigt }.Order(), liste.Meldungen.Select(m => m.Id).Order());
        Assert.All(liste.Meldungen, m => Assert.Equal((MeldungsStatus.Erledigt, "", ""), (m.Status, m.Kunde, m.Text)));
        Assert.Equal(bleibt, Assert.Single((await _empfaenger.Liste()).Meldungen).Id);
        Assert.NotNull(Meldungen.Bild(bleibt));
        var neu = await Melden(platz);
        Assert.Equal(neu, Assert.Single((await _empfaenger.Liste(liste.Stand)).Meldungen).Id);
    }

    [Fact]
    public async Task ArbeitsplatzLoeschenLaesstDieAnderenDesKunden() {
        var code = _dienst.Kundencodes.KundeAnlegen("Muster");
        var (weg, da) = (await _dienst.Arbeitsplatz(code, "PC-1"), await _dienst.Arbeitsplatz(code, "PC-2"));
        var (a, b) = (await Melden(weg), await Melden(da));
        var nr = _dienst.Arbeitsplaetze.Liste().Find(p => p.Rechner == "PC-1")!.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains("PC-1", Verwalten("arbeitsplatz-loeschen", nr).Text, StringComparison.Ordinal);
        Assert.Equal(2, _dienst.Arbeitsplaetze.Liste().Count);
        Assert.Equal(0, Verwalten("arbeitsplatz-loeschen", nr, "ja").Rueckgabe);
        Assert.Equal("PC-2", Assert.Single(_dienst.Arbeitsplaetze.Liste()).Rechner);
        Assert.Null(Meldungen.Einzelheiten(a));
        Assert.NotNull(Meldungen.Einzelheiten(b));
        Assert.Equal(1, Verwalten("arbeitsplatz-loeschen", "999").Rueckgabe);
        Assert.Equal(1, Verwalten("arbeitsplatz-loeschen", "999", "ja").Rueckgabe);
    }

    [Fact]
    public async Task VieleGeloeschteKommenSeitenweiseUndLueckenlos() {
        using var dienst = new Testdienst();
        dienst.Einstellungen["Grenzwerte:AlarmeJeArbeitsplatz"] = dienst.Einstellungen["Grenzwerte:AlarmeJeKunde"] = "1000";
        var empfaenger = dienst.Empfaenger();
        var weg = await dienst.Arbeitsplatz(dienst.Kundencodes.KundeAnlegen("Weg"));
        var da = await dienst.Arbeitsplatz(dienst.Kundencodes.KundeAnlegen("Da"));
        var erwartet = new HashSet<Guid>();
        for (var i = 0; i < 250; i++) {
            var m = dienst.Meldung();
            (await weg.Melden(m)).EnsureSuccessStatusCode();
            erwartet.Add(m.Id);
        }
        var stand = dienst.Services.GetRequiredService<Meldungen>().Seit(1_000).Stand; // Der Zähler selbst, ohne die Liste zu lesen.
        dienst.Zugangsloeschung.KundeLoeschen("Weg");
        var neu = dienst.Meldung();
        (await da.Melden(neu)).EnsureSuccessStatusCode();
        var erste = await empfaenger.Liste(stand);
        Assert.True(erste.Weitere);
        var zweite = await empfaenger.Liste(erste.Stand);
        Assert.False(zweite.Weitere);
        Assert.Equal(251, erste.Meldungen.Count + zweite.Meldungen.Count);
        Assert.Equal(neu.Id, zweite.Meldungen[^1].Id);
        Assert.True(erwartet.SetEquals(erste.Meldungen.Concat(zweite.Meldungen).Select(m => m.Id).Where(i => i != neu.Id)));
    }

    [Fact]
    public async Task AltesBildVerschwindetAuchBeiOffenerMeldungUndDerEmpfaengerErfaehrtEs() {
        var platz = await Platz();
        var alt = new[] { await Melden(platz), await Melden(platz) };
        _dienst.Uhr.Jetzt += TimeSpan.FromDays(1);
        var neu = await Melden(platz);
        var stand = (await _empfaenger.Liste()).Stand;
        Assert.Equal(new Geloescht(2, 2, 0, 0), Nach(89));
        var liste = await _empfaenger.Liste(stand);
        Assert.Equal(alt, liste.Meldungen.Select(m => m.Id));
        Assert.All(liste.Meldungen, m => Assert.False(m.HatScreenshot));
        Assert.NotNull(Meldungen.Bild(neu));
        // Der Zähler läuft danach sauber weiter.
        await Melden(platz);
        Assert.Single((await _empfaenger.Liste(liste.Stand)).Meldungen);
    }

    [Fact]
    public async Task WiederGeoeffnetesBleibt() {
        var platz = await Platz();
        var id = await Melden(platz);
        (await _empfaenger.Setzen(id, MeldungsStatus.Erledigt)).EnsureSuccessStatusCode();
        _dienst.Uhr.Jetzt += TimeSpan.FromDays(6);
        (await platz.PostAsync($"/api/v1/meldungen/{id}/wieder-oeffnen", null)).EnsureSuccessStatusCode();
        Assert.False(Nach(40).Etwas);
    }

    [Fact]
    public async Task GeloeschtesStehtNichtMehrInDerDatei() {
        const string geheim = "UNVERWECHSELBARER-MELDUNGSTEXT";
        var id = await Melden(await Platz(), geheim);
        Assert.True(Steht(geheim) && Steht("GEHEIMGERAET"));
        (await _empfaenger.Setzen(id, MeldungsStatus.Erledigt)).EnsureSuccessStatusCode();
        Nach(30);
        Assert.True(Steht(geheim));
        Assert.False(Steht("GEHEIMGERAET"));
        Nach(335);
        Assert.False(Steht(geheim));
    }

    private const string OhneUhr = """
        DROP TABLE termine; DROP TABLE bausteine;
        DROP TABLE uhren; ALTER TABLE meldungen DROP COLUMN herkunft; ALTER TABLE arbeitsplaetze DROP COLUMN intern;
        """;

    private const string OhneAkte = OhneUhr + """

        DROP TABLE zeiten; ALTER TABLE meldungen DROP COLUMN notiz; ALTER TABLE kunden DROP COLUMN notiz;
        ALTER TABLE kunden DROP COLUMN telefon; ALTER TABLE kunden DROP COLUMN ansprechpartner;
        """;

    [Theory] // So sah sie vor den Löschbefehlen, vor der Kundenakte, vor der Uhr, vor den Textbausteinen, vor den Terminen, vor den Rückfragen, vor der E-Mail-Adresse, vor den PC-Schlüsseln, vor den Stammdaten, vor den Terminreihen und vor der Version von GetHelp aus.
    [InlineData(OhneAkte + "DROP TABLE entfernt; PRAGMA user_version = 3")]
    [InlineData(OhneAkte + "PRAGMA user_version = 4")]
    [InlineData(OhneUhr + "PRAGMA user_version = 5")]
    [InlineData("DROP TABLE termine; DROP TABLE bausteine; PRAGMA user_version = 6")]
    [InlineData("DROP TABLE termine; PRAGMA user_version = 7")]
    [InlineData("PRAGMA user_version = 8")]
    [InlineData("PRAGMA user_version = 9")]
    [InlineData("PRAGMA user_version = 10")]
    [InlineData("PRAGMA user_version = 11")]
    [InlineData("PRAGMA user_version = 12")]
    [InlineData("PRAGMA user_version = 13")]
    [InlineData("PRAGMA user_version = 14")]
    [InlineData("PRAGMA user_version = 15")]
    [InlineData("PRAGMA user_version = 16")]
    [InlineData("PRAGMA user_version = 17")]
    [InlineData("PRAGMA user_version = 18")]
    [InlineData("PRAGMA user_version = 19")]
    public async Task BestehendeDatenbankWirdErweitertUndBehaeltIhreMeldungen(string zurueck) {
        var code = _dienst.Kundencodes.KundeAnlegen("Muster");
        var id = await Melden(await _dienst.Arbeitsplatz(code));
        var datenbank = _dienst.Services.GetRequiredService<Datenbank>();
        _dienst.Services.GetRequiredService<Anmeldung>().Anlegen("Daniel");
        using (var db = datenbank.Oeffnen()) {
            var stand = int.Parse(zurueck[(zurueck.LastIndexOf('=') + 1)..], System.Globalization.CultureInfo.InvariantCulture);
            // Vor Rollen, Wiederherstellungscodes, Stilllegen, Gerätetausch, Kategorien und Benutzern als Ansprechpartnern.
            db.Ausfuehren("""
                DROP TABLE notcodes; DROP TABLE geraetetausch; DROP TABLE benutzerpersonen;
                ALTER TABLE meldungen DROP COLUMN kategorie_id; ALTER TABLE meldungen DROP COLUMN gehoert_zu; DROP TABLE kategorien;
                ALTER TABLE betreuer DROP COLUMN verwalter; ALTER TABLE kunden DROP COLUMN stillgelegt_um;
                ALTER TABLE arbeitsplaetze DROP COLUMN stillgelegt_um; ALTER TABLE geraete DROP COLUMN stillgelegt_um;
                ALTER TABLE empfaenger DROP COLUMN version; ALTER TABLE anbindungen DROP COLUMN programm;
                """);
            if (stand < 19) { // Vor Zuständigen, Inventar und dem Protokoll der Verwaltung.
                db.Ausfuehren("""
                    DROP TABLE aenderungen; DROP TABLE inventar; DROP INDEX meldungen_zustaendig;
                    ALTER TABLE meldungen DROP COLUMN zustaendig_id; ALTER TABLE betreuer DROP COLUMN angemeldet_um;
                    """);
            }
            if (stand < 18) { // Vor den Terminen mit Betreuer, Kennung und Stand und denen aus angebundenen Programmen.
                db.Ausfuehren("""
                    DROP TRIGGER termine_neu; DROP TRIGGER termine_anders; DROP TRIGGER termine_weg; DROP TABLE termine_entfernt; DROP TABLE fremdtermine;
                    DROP INDEX termine_stand; ALTER TABLE termine DROP COLUMN betreuer_id; ALTER TABLE termine DROP COLUMN stand;
                    ALTER TABLE termine DROP COLUMN kennung; ALTER TABLE serien DROP COLUMN betreuer_id; ALTER TABLE zaehler DROP COLUMN termine;
                    """);
            }
            if (stand < 17) { // Vor der Anbindung fremder Programme hatten Zeiten keinen Stand.
                db.Ausfuehren("""
                DROP TABLE anbindungen; DROP TABLE zeiten_entfernt; DROP INDEX zeiten_stand; DROP INDEX zeiten_kennung; DROP INDEX kunden_fremd;
                ALTER TABLE zeiten DROP COLUMN stand; ALTER TABLE zeiten DROP COLUMN uebernommen_um;
                ALTER TABLE zaehler DROP COLUMN zeiten; ALTER TABLE kunden DROP COLUMN fremd_id;
                """);
            }
            if (stand < 16) { // Vor den Betreuern an Zeiten, Verlauf, Empfängern und Uhren lief eine Uhr für alle.
                db.Ausfuehren("""
                    DROP TABLE uhren;
                    CREATE TABLE uhren (meldung_id TEXT PRIMARY KEY REFERENCES meldungen(id) ON DELETE CASCADE, seit INTEGER, summe INTEGER NOT NULL);
                    INSERT INTO uhren VALUES ($id, NULL, 600000);
                    ALTER TABLE betreuer DROP COLUMN mail; ALTER TABLE zeiten DROP COLUMN betreuer_id;
                    ALTER TABLE verlauf DROP COLUMN betreuer_id; ALTER TABLE empfaenger DROP COLUMN betreuer_id;
                    """, ("$id", id.ToString()));
            }
            if (stand < 15) {
                db.Ausfuehren("""
                    DROP INDEX meldungen_offen; DROP INDEX meldungen_eingang; DROP INDEX meldungen_status_um; DROP INDEX meldungen_diagnose;
                    ALTER TABLE meldungen DROP COLUMN kurz;
                    """);
            }
            if (stand < 14) {
                db.Ausfuehren("ALTER TABLE arbeitsplaetze DROP COLUMN version");
            }
            if (stand < 13) {
                db.Ausfuehren("""
                    DROP INDEX termine_serie; ALTER TABLE termine DROP COLUMN serie_id; ALTER TABLE termine DROP COLUMN serie_nr;
                    DROP TABLE serien; DROP TABLE einstellungen; DROP TABLE schliesszeiten; ALTER TABLE kunden DROP COLUMN projekt;
                    ALTER TABLE zeiten DROP COLUMN beginn; ALTER TABLE zeiten DROP COLUMN kennung;
                    INSERT INTO zeiten (kunde_id, tag, minuten) VALUES (1, '2027-01-04', 10), (1, '2027-01-04', 20);
                    """);
            } else {
                db.Ausfuehren("INSERT INTO zeiten (kunde_id, tag, minuten, kennung) VALUES (1, '2027-01-04', 10, 'a'), (1, '2027-01-04', 20, 'b')");
            }
            if (stand < 12) {
                db.Ausfuehren("""
                    DROP TABLE ansprechpartner; ALTER TABLE kunden DROP COLUMN mail; ALTER TABLE kunden DROP COLUMN anschrift;
                    ALTER TABLE zeiten DROP COLUMN abgerechnet_um;
                    """);
            }
            if (stand < 11) {
                db.Ausfuehren("""
                    UPDATE kunden SET code_hash = (SELECT hash FROM codes), code_gueltig_bis = (SELECT gueltig_bis FROM codes);
                    DROP INDEX arbeitsplaetze_geraet;
                    ALTER TABLE arbeitsplaetze DROP COLUMN geraet_id;
                    DROP TABLE geraete;
                    DROP TABLE codes;
                    """);
            }
            if (stand < 10) {
                db.Ausfuehren("ALTER TABLE meldungen DROP COLUMN mail");
            }
            if (stand < 9) {
                db.Ausfuehren("DROP TABLE nachrichten");
            }
            db.Ausfuehren(zurueck);
        }
        _ = new Datenbank(_dienst.Datenbankpfad);
        Assert.NotNull(Meldungen.Einzelheiten(id));
        using (var db = datenbank.Oeffnen()) { // Die Kurzfassung der Diagnose entsteht auch für Meldungen von früher.
            Assert.Equal("""{"gruppen":[]}""", db.Wert<string>("SELECT kurz FROM meldungen WHERE id = $id", ("$id", id.ToString())));
        }
        (await _dienst.Arbeitsplatz(code, "PC-SPAETER")).Dispose(); // Ein schon verteilter Code gilt weiter.
        Assert.True(Meldungen.NotizSetzen(id, "Notiz"));
        if (!zurueck.Contains("DROP TABLE uhren", StringComparison.Ordinal) && !zurueck.EndsWith("= 16", StringComparison.Ordinal) && !zurueck.EndsWith("= 17", StringComparison.Ordinal) && !zurueck.EndsWith("= 18", StringComparison.Ordinal) && !zurueck.EndsWith("= 19", StringComparison.Ordinal)) { // Die eine Uhr von früher gehört jetzt dem einzigen Betreuer.
            Assert.Equal(10, _dienst.Services.GetRequiredService<Uhren>().Stand(id, 1)!.Minuten);
        }
        Assert.True(_dienst.Services.GetRequiredService<Uhren>().Starten(id, 1));
        Assert.Null(_dienst.Services.GetRequiredService<Bausteine>().Speichern(null, Bausteinart.Antwort, "Titel", "Text"));
        Assert.NotNull(_dienst.Services.GetRequiredService<Termine>().Speichern(null, 1, id, _dienst.Uhr.Jetzt.UtcDateTime, 60, Terminart.VorOrt, null, null));
        Meldungen.Nachfragen(id, Guid.NewGuid(), "Welcher?");
        Assert.Single(Meldungen.Gespraech(id));
        Assert.NotNull(Meldungen.SelbstAnlegen(1, null, Herkunft.Mail, Dringlichkeit.Frage, "Text", null));
        Assert.Null(_dienst.Services.GetRequiredService<Kunden>().StammdatenSpeichern(1, new Stammdaten("Neuer Name", "Frau Beispiel", null, "a@example.org", "Straße 1", " ")));
        Assert.Null(_dienst.Services.GetRequiredService<Kunden>().PersonSpeichern(1, null, "Herr Beispiel", null, null, null));
        var zeiten = _dienst.Services.GetRequiredService<Zeiten>().NichtAbgerechnet();
        var erwartet = zurueck.Contains("DROP TABLE zeiten", StringComparison.Ordinal) ? 0 : 2; // Die ältesten kannten noch keine.
        Assert.Equal((erwartet, erwartet), (zeiten.Count, zeiten.Select(z => z.Kennung).Distinct().Count())); // Auch alte Zeiten bekommen eine eigene.
        if (!zurueck.EndsWith("= 16", StringComparison.Ordinal) && !zurueck.EndsWith("= 17", StringComparison.Ordinal) && !zurueck.EndsWith("= 18", StringComparison.Ordinal) && !zurueck.EndsWith("= 19", StringComparison.Ordinal)) {
            Assert.All(zeiten, z => Assert.Equal("Daniel", z.Betreuer)); // Dem einzigen Betreuer gehört alles von früher.
        }
        if (!zurueck.EndsWith("= 17", StringComparison.Ordinal) && !zurueck.EndsWith("= 18", StringComparison.Ordinal) && !zurueck.EndsWith("= 19", StringComparison.Ordinal)) {
            var abruf = _dienst.Services.GetRequiredService<Zeiten>().Seit(0); // Jede alte Zeit hat einen eigenen Stand, der Zähler steht dahinter.
            // Der neue Name des Kunden oben hat jeder Zeit noch einmal einen Stand gegeben, deshalb das Doppelte.
            Assert.Equal((erwartet, erwartet, erwartet * 2), (abruf.Zeiten.Count, abruf.Zeiten.Select(z => z.Stand).Distinct().Count(), (int)abruf.Stand));
        }
        var termin = Assert.Single(_dienst.Services.GetRequiredService<Termine>().Seit(0, null).Termine); // Der eben angelegte hat Kennung und Stand.
        Assert.True(termin is { Kennung.Length: 16, Stand: > 0, Geloescht: false });
        _dienst.Services.GetRequiredService<Serien>().Beginnen(1, Takt.Monat, true, null);
        Assert.NotNull(_dienst.Services.GetRequiredService<Serien>().Lesen(1));
        Assert.NotNull(_dienst.Zugangsloeschung.KundeLoeschen("Neuer Name"));
        Assert.Null(Meldungen.Einzelheiten(id));
    }

    [Theory]
    [InlineData("Meldung", "0")]
    [InlineData("Zugriff", "1")]
    public void ZuKurzeFristStartetNicht(string frist, string tage) {
        using var dienst = new Testdienst();
        dienst.Einstellungen[$"Loeschfristen:{frist}"] = tage;
        Assert.ThrowsAny<Exception>(() => dienst.Services);
    }
}
