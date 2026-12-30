using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SendHelp.Server.Vertrag;

namespace SendHelp.Server.Tests;

/// <summary>Die Verwaltung von Computern, Benutzern, Meldungen und Betreuern: eigene Seiten, Sammelaktionen und das Protokoll.</summary>
public sealed partial class VerwaltungRundTests : Webtest {
    private T Dienst<T>() where T : notnull => _dienst.Services.GetRequiredService<T>();

    private async Task<string> Text(string seite) => WebUtility.HtmlDecode(await _browser.GetStringAsync(seite));

    private static async Task<string> Text(HttpResponseMessage antwort) => WebUtility.HtmlDecode(await antwort.Content.ReadAsStringAsync());

    private string NeuerCode() {
        _dienst.Uhr.Jetzt += TimeSpan.FromSeconds(30); // Jeder Code gilt nur einmal.
        return Code();
    }

    [System.Text.RegularExpressions.GeneratedRegex("<code>([^<]+)</code>")]
    private static partial System.Text.RegularExpressions.Regex Einmaliges();

    private static readonly string[] Seiten = ["/verwaltung", "/betreuer", "/empfaenger", "/anbindungen", "/einstellungen", "/servicezeiten", "/bausteine", "/kategorien", "/zugriffe", "/protokoll"];

    private static void Enthaelt(string text, params string[] teile) => Assert.All(teile, t => Assert.Contains(t, text, StringComparison.Ordinal));

    private void Fristenlauf() {
        using var loeschung = new Loeschung(Dienst<Datenbank>(), Dienst<Loeschfristen>(), Dienst<Zugriffsprotokoll>(), _dienst.Uhr, NullLogger<Loeschung>.Instance);
        loeschung.Loeschen();
    }

    private long ZweiterKunde() {
        _dienst.Kundencodes.KundeAnlegen("Andere GmbH");
        return Dienst<Kunden>().Liste().Single(k => k.Name == "Andere GmbH").Id;
    }

    [Fact]
    public async Task JedeSeiteDerVerwaltungFuehrtZuAllenAnderen() {
        await Angemeldet();
        foreach (var seite in Seiten) {
            var text = await Text(seite);
            Enthaelt(text, [.. Seiten.Select(ziel => $"href=\"{ziel}\"")]);
            Assert.Contains($"href=\"{seite}\" aria-current=\"page\"", text, StringComparison.Ordinal);
        }
        Assert.Contains("Einrichten", await Text("/verwaltung"), StringComparison.Ordinal); // Anruf und E-Mail fehlen im Test, der Weg dorthin steht dabei.
        Assert.Contains("href=\"/einstellungen#anruf\"", await Text("/verwaltung"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DerComputerHatEineEigeneSeiteMitInventarUndSperre() {
        var (platz, _) = await Meldung();
        await Angemeldet();
        Assert.Contains("href=\"/computer/1\"", await Text("/computer"), StringComparison.Ordinal);
        var seite = await Text("/computer/1");
        Enthaelt(seite, "PC-07", "Muster & Söhne", "Outlook öffnet sich nicht.", "Inventar und Notiz", "Computer sperren");
        Assert.Equal(HttpStatusCode.NotFound, (await _browser.GetAsync("/computer/99")).StatusCode);

        Assert.Contains("kein Datum", await Text(await Absenden(_browser, "/computer/1", "/computer/1?handler=Inventar", ("standort", "Empfang"), ("garantieBis", "morgen"))), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, "/computer/1", "/computer/1?handler=Inventar",
            ("standort", " Empfang "), ("seriennummer", "SN-4711"), ("garantieBis", "2027-02-01"), ("notiz", "Lüfter laut"))).StatusCode);
        Assert.Equal(new Inventarangaben("Empfang", "SN-4711", "2027-02-01", "Lüfter laut"), Dienst<Inventar>().Lesen(1, "pc-07")); // Groß und klein ist gleich.
        Assert.Contains("Garantie bis 01.02.2027", await Text("/computer"), StringComparison.Ordinal); // Endet in weniger als 60 Tagen.
        Assert.Contains("PC-07", await Text("/computer?suche=sn-4711"), StringComparison.Ordinal);
        Assert.Contains("Dazu gibt es keinen Computer.", await Text("/computer?suche=gibtesnicht"), StringComparison.Ordinal);
        var csv = Encoding.UTF8.GetString(await _browser.GetByteArrayAsync("/computer?handler=Csv"));
        Assert.Contains("\"Muster & Söhne\";\"PC-07\"", csv, StringComparison.Ordinal);
        Assert.Contains("\"Empfang\";\"SN-4711\";2027-02-01;\"Lüfter laut\"", csv, StringComparison.Ordinal);

        async Task<HttpStatusCode> Melden() => (await platz.Melden(_dienst.Meldung())).StatusCode;
        await Absenden(_browser, "/computer/1", "/computer/1?handler=PcSperren", ("sperren", "true"));
        Assert.Equal(HttpStatusCode.Unauthorized, await Melden());
        Assert.Contains("Der Computer ist gesperrt", await Text("/computer/1"), StringComparison.Ordinal);
        Assert.Contains("PC-07", await Text("/computer?art=gesperrt"), StringComparison.Ordinal);
        await Absenden(_browser, "/computer", "/computer?handler=Sammel", ("wahl", "1"), ("aktion", "freigeben"));
        Assert.NotEqual(HttpStatusCode.Unauthorized, await Melden());

        var protokoll = await Text("/protokoll");
        Enthaelt(protokoll, "PC gesperrt", "PC freigegeben", "PC-07 (Muster & Söhne)", "Daniel");
        Assert.DoesNotContain("PC freigegeben", await Text("/protokoll?suche=gesperrt"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task BeimUmhaengenWandertDasInventarMit() {
        await Meldung();
        var andere = ZweiterKunde();
        await Angemeldet();
        Assert.Null(Dienst<Inventar>().Speichern(1, "PC-07", new Inventarangaben("Lager", null, null, null)));
        var antwort = await Absenden(_browser, "/computer", "/computer?handler=Sammel", ("wahl", "1"), ("aktion", "umhaengen"), ("ziel", andere.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.EndsWith("geaendert=1", antwort.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(andere, Dienst<Kunden>().Pc(1)!.KundeId);
        Assert.Equal("Lager", Dienst<Inventar>().Lesen(andere, "PC-07").Standort);
        Assert.True(Dienst<Inventar>().Lesen(1, "PC-07").Leer);
        Assert.Contains("PC umgehängt", await Text("/protokoll"), StringComparison.Ordinal);

        // Mit dem letzten Benutzer verschwindet auch, was zum PC notiert war.
        Assert.True(_dienst.Zugangsloeschung.ArbeitsplatzLoeschen(1));
        foreach (var g in _dienst.Geraete.ZumKunden(andere)) {
            _dienst.Zugangsloeschung.GeraetLoeschen(g.Id);
        }
        Fristenlauf();
        Assert.True(Dienst<Inventar>().Lesen(andere, "PC-07").Leer);
    }

    [Fact]
    public async Task BenutzerStehenJeKundeInEinerListeUndLassenSichUeberallSperren() {
        var (platz, _) = await Meldung();
        await Angemeldet();
        var seite = await Text("/kunden/1?reiter=benutzer");
        Assert.Contains("href=\"/computer/1\"", seite, StringComparison.Ordinal);
        var benutzer = Dienst<Kunden>().Computer(1).Single().Benutzer;
        Assert.Contains(benutzer, seite, StringComparison.Ordinal);
        await Absenden(_browser, "/kunden/1?reiter=benutzer", "/kunden/1?handler=BenutzerSperren", ("benutzer", benutzer.ToUpperInvariant()), ("sperren", "true"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await platz.Melden(_dienst.Meldung())).StatusCode);
        Assert.Contains("Benutzer gesperrt", await Text("/protokoll"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WerEineMeldungUebernimmtIstZustaendigUndDieListeFiltertDanach() {
        var (_, id) = await Meldung();
        var meldungen = Dienst<Meldungen>();
        Dienst<Anmeldung>().Anlegen("Anna");
        var zweite = meldungen.SelbstAnlegen(1, null, Herkunft.Telefon, Dringlichkeit.Frage, "Toner bestellen", null, betreuer: 2)!.Value;
        await Angemeldet();
        Assert.Null(meldungen.Zustaendig(id));
        Assert.Equal(2, meldungen.Zustaendig(zweite)); // Wer notiert, hat sie.
        Assert.Contains("Outlook", await Text($"/meldungen?zustaendig={MeldungenModel_Niemand}"), StringComparison.Ordinal);
        Assert.DoesNotContain("Toner", await Text($"/meldungen?zustaendig={MeldungenModel_Niemand}"), StringComparison.Ordinal);

        await Absenden(_browser, "/meldungen", "/leitstand?handler=Gesehen", ("id", id.ToString()));
        Assert.Equal(1, meldungen.Zustaendig(id));
        var meine = await Text("/meldungen?zustaendig=1");
        Assert.Contains("Outlook", meine, StringComparison.Ordinal);
        Assert.Contains("Zuständig: Daniel", meine, StringComparison.Ordinal);
        Assert.DoesNotContain("Toner", meine, StringComparison.Ordinal);

        // Zuweisen und erledigen für mehrere auf einmal.
        var antwort = await Absenden(_browser, "/meldungen", "/meldungen?handler=Sammel", ("wahl", id.ToString()), ("wahl", zweite.ToString()), ("aktion", "zuweisen"), ("betreuer", "2"));
        Assert.EndsWith("geaendert=2", antwort.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal((2, 2), (meldungen.Zustaendig(id), meldungen.Zustaendig(zweite)));
        await Absenden(_browser, "/meldungen", "/meldungen?handler=Sammel", ("wahl", id.ToString()), ("aktion", "zuweisen"), ("betreuer", "99")); // Den gibt es nicht.
        Assert.Equal(2, meldungen.Zustaendig(id));
        await Absenden(_browser, "/meldungen", "/meldungen?handler=Sammel", ("wahl", id.ToString()), ("wahl", zweite.ToString()), ("wahl", Guid.NewGuid().ToString()), ("aktion", "erledigen"));
        Assert.Equal((MeldungsStatus.Erledigt, MeldungsStatus.Erledigt), (meldungen.Einzelheiten(id)!.Meldung.Status, meldungen.Einzelheiten(zweite)!.Meldung.Status));
        Assert.Equal(2, meldungen.Zustaendig(id)); // Erledigen nimmt sie dem Zuständigen nicht weg.
        Assert.Contains("2 Meldungen an Anna", await Text("/protokoll"), StringComparison.Ordinal);

        // In "Ändern" lässt sie sich einzeln umhängen, auch auf niemanden.
        await Absenden(_browser, $"/meldung/{zweite}/aendern", $"/meldung/{zweite}/aendern", ("dringlichkeit", "Frage"), ("wo", "k1"), ("text", "Toner bestellen"), ("mitZustaendig", "true"), ("zustaendig", ""));
        Assert.Null(meldungen.Zustaendig(zweite));

        var csv = Encoding.UTF8.GetString(await _browser.GetByteArrayAsync("/meldungen?handler=Csv&alle=true"));
        Assert.StartsWith("\uFEFFEingegangen;Kunde;Computer;Benutzer;Dringlichkeit;Stand;Stand seit;Zuständig;Kategorie;Minuten;Text;Notiz", csv, StringComparison.Ordinal);
        Assert.Contains("\"Erledigt\"", csv, StringComparison.Ordinal);
        Assert.Contains("\"Anna\"", csv, StringComparison.Ordinal);
        Assert.Contains("\"Outlook öffnet sich nicht.\"", csv, StringComparison.Ordinal);
    }

    private const long MeldungenModel_Niemand = SendHelp.Server.Web.MeldungenModel.Niemand;

    [Fact]
    public async Task TexteDieWieFormelnBeginnenFuehrtExcelNichtAus() {
        await Meldung();
        Dienst<Meldungen>().SelbstAnlegen(1, null, Herkunft.Telefon, Dringlichkeit.Frage, "=1+1", null, betreuer: 1);
        await Angemeldet();
        Assert.Null(Dienst<Inventar>().Speichern(1, "PC-07", new Inventarangaben("@Empfang", "+49", null, "=HYPERLINK(\"x\")")));
        var meldungen = Encoding.UTF8.GetString(await _browser.GetByteArrayAsync("/meldungen?handler=Csv&alle=true"));
        Assert.Contains(";\"'=1+1\";", meldungen, StringComparison.Ordinal);
        var computer = Encoding.UTF8.GetString(await _browser.GetByteArrayAsync("/computer?handler=Csv"));
        Assert.Contains("\"'@Empfang\";\"'+49\";;\"'=HYPERLINK(\"\"x\"\")\"", computer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DieListeDerMeldungenFiltertNachDemTagDesEingangs() {
        await Meldung(); // Eingegangen am 11.01.2027.
        await Angemeldet();
        Assert.Contains("Outlook", await Text("/meldungen?alle=true&von=2027-01-11&bis=2027-01-11"), StringComparison.Ordinal);
        Assert.DoesNotContain("Outlook", await Text("/meldungen?alle=true&von=2027-01-12"), StringComparison.Ordinal);
        Assert.DoesNotContain("Outlook", await Text("/meldungen?alle=true&bis=2027-01-10"), StringComparison.Ordinal);
        Assert.Contains("Outlook", await Text("/meldungen?alle=true&von=quatsch"), StringComparison.Ordinal); // Unsinn filtert nicht.
    }

    [Fact]
    public async Task DieBetreuerlisteZeigtAnmeldungenUndMeldetAndereAb() {
        var anna = Dienst<Anmeldung>().Anlegen("Anna");
        await Angemeldet();
        var seite = await Text("/betreuer");
        Assert.Contains("Das bist du", seite, StringComparison.Ordinal);
        Assert.Contains("Noch nie", seite, StringComparison.Ordinal); // Anna war noch nie da.

        using var zweiter = Browser();
        var geheimnis = Base32(anna.Geheimnis);
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(zweiter, "/anmelden", "/anmelden", ("name", "Anna"), ("kennwort", anna.Kennwort),
            ("code", Totp.Code(geheimnis, Totp.Schritt(_dienst.Uhr.Jetzt))), ("zurueck", ""))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await zweiter.GetAsync("/leitstand")).StatusCode);
        var stand = Dienst<Anmeldung>().Uebersicht().Single(b => b.Name == "Anna");
        Assert.Equal((1, _dienst.Uhr.Jetzt.UtcDateTime), (stand.Sitzungen, stand.AngemeldetUm));

        await Absenden(_browser, "/betreuer", "/betreuer?handler=Abmelden", ("id", "2"));
        Assert.Equal(HttpStatusCode.Redirect, (await zweiter.GetAsync("/leitstand")).StatusCode); // Zurück zur Anmeldung.
        await Absenden(_browser, "/betreuer", "/betreuer?handler=Abmelden", ("id", "1")); // Sich selbst meldet hier niemand ab.
        Assert.Equal(HttpStatusCode.OK, (await _browser.GetAsync("/leitstand")).StatusCode);
        Assert.Contains("Betreuer abgemeldet", await Text("/protokoll"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EinBetreuerErneuertSeinKennwortSelbst() {
        await Angemeldet();
        using var anderer = Browser();
        Assert.Equal(HttpStatusCode.Redirect, (await Anmelden(anderer, _zugang.Kennwort, NeuerCode())).StatusCode);
        Assert.Contains("2-mal angemeldet", await Text("/profil"), StringComparison.Ordinal);

        Assert.Contains("Einmalcode stimmt nicht", await Text(await Absenden(_browser, "/profil", "/profil?handler=Kennwort", ("code", "000000"))), StringComparison.Ordinal);
        var neu = Einmaliges().Match(await Text(await Absenden(_browser, "/profil", "/profil?handler=Kennwort", ("code", NeuerCode())))).Groups[1].Value;
        Assert.NotEqual(_zugang.Kennwort, neu);
        Assert.Equal(HttpStatusCode.OK, (await _browser.GetAsync("/profil")).StatusCode); // Diese Sitzung bleibt.
        Assert.Equal(HttpStatusCode.Redirect, (await anderer.GetAsync("/profil")).StatusCode); // Die andere ist beendet.

        using var dritter = Browser();
        Assert.Equal(HttpStatusCode.OK, (await Anmelden(dritter, _zugang.Kennwort, NeuerCode())).StatusCode); // Das alte gilt nicht mehr.
        Assert.Equal(HttpStatusCode.Redirect, (await Anmelden(dritter, neu, NeuerCode())).StatusCode);

        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, "/profil", "/profil?handler=Mail", ("mail", "daniel@example.org"))).StatusCode);
        Assert.Equal("daniel@example.org", Dienst<Anmeldung>().Lesen(1)!.Mail);
        Assert.Contains("stimmt nicht", await Text(await Absenden(_browser, "/profil", "/profil?handler=Mail", ("mail", "quatsch"))), StringComparison.Ordinal);
        await Absenden(_browser, "/profil", "/profil?handler=Andere");
        Assert.Equal(HttpStatusCode.Redirect, (await dritter.GetAsync("/profil")).StatusCode);
    }

    [Fact]
    public async Task DasProtokollHaeltFestWasInDerVerwaltungGeschiehtUndVergisstNachEinemJahr() {
        await Meldung();
        await Angemeldet();
        await Absenden(_browser, "/empfaenger", "/empfaenger?handler=Empfaenger", ("name", "Büro"), ("code", NeuerCode()));
        await Absenden(_browser, "/empfaenger", "/empfaenger?handler=Sperren", ("name", "Büro"), ("sperren", "true"));
        await Absenden(_browser, "/kunden/1/einstellungen", "/kunden/1/einstellungen?handler=Code", ("dauer", "1d"));
        await Absenden(_browser, "/loeschen/empfaenger/1", "/loeschen/empfaenger/1", ("name", "Büro"), ("code", NeuerCode()));
        var protokoll = await Text("/protokoll");
        Enthaelt(protokoll, "Empfänger eingerichtet", "Empfänger gesperrt", "Kundencode erzeugt", "Empfänger gelöscht", "Büro");
        Assert.Contains("Empfänger gelöscht", await Text("/verwaltung"), StringComparison.Ordinal); // Das Letzte steht auch vorn.
        Assert.Equal(4, Dienst<Aenderungen>().Liste().Count);

        _dienst.Uhr.Jetzt += TimeSpan.FromDays(Aenderungen.Tage + 1);
        Fristenlauf();
        Assert.Empty(Dienst<Aenderungen>().Liste());
    }
}
