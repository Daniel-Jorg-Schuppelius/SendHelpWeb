using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using SendHelp.Server.Vertrag;
using SendHelp.Server.Web;

namespace SendHelp.Server.Tests;

/// <summary>Rollen, Wiederherstellungscodes, Stilllegen, Gerätetausch, Kategorien, zusammengeführte Meldungen, Benutzer als Ansprechpartner und Versionen.</summary>
public sealed partial class VerwaltungRestTests : Webtest {
    private T Dienst<T>() where T : notnull => _dienst.Services.GetRequiredService<T>();

    private async Task<string> Text(string seite) => WebUtility.HtmlDecode(await _browser.GetStringAsync(seite));

    private static async Task<string> Text(HttpResponseMessage antwort) => WebUtility.HtmlDecode(await antwort.Content.ReadAsStringAsync());

    private string NeuerCode() {
        _dienst.Uhr.Jetzt += TimeSpan.FromSeconds(30); // Jeder Code gilt nur einmal.
        return Code();
    }

    [System.Text.RegularExpressions.GeneratedRegex("<code>([^<]+)</code>")]
    private static partial System.Text.RegularExpressions.Regex Einmaliges();

    private static void Enthaelt(string text, params string[] teile) => Assert.All(teile, t => Assert.Contains(t, text, StringComparison.Ordinal));

    private async Task<HttpClient> AngemeldetAls(string name, BetreuerZugang zugang) {
        var browser = Browser();
        var antwort = await Absenden(browser, "/anmelden", "/anmelden", ("name", name), ("kennwort", zugang.Kennwort),
            ("code", Totp.Code(Base32(zugang.Geheimnis), Totp.Schritt(_dienst.Uhr.Jetzt))), ("zurueck", ""));
        Assert.Equal(HttpStatusCode.Redirect, antwort.StatusCode);
        return browser;
    }

    private async Task<HttpClient> Benutzer(string kundencode, string rechner, string benutzer) {
        var antwort = await _dienst.CreateClient().PostAsJsonAsync("/api/v1/registrierung", new Registrierung(kundencode, rechner, benutzer));
        antwort.EnsureSuccessStatusCode();
        return _dienst.MitSchluessel((await antwort.Content.ReadFromJsonAsync<RegistrierungAntwort>())!.Schluessel);
    }

    [Fact]
    public async Task NurVerwalterKommenInDieVerwaltungUndLoeschenKunden() {
        await Meldung();
        using var anna = await AngemeldetAls("Anna", Dienst<Anmeldung>().Anlegen("Anna", verwalter: false));
        foreach (var seite in Sitzung.NurVerwalter) {
            var adresse = seite == "Verwaltung" ? "/verwaltung" : "/" + seite.ToLowerInvariant();
            Assert.Equal(HttpStatusCode.Forbidden, (await anna.GetAsync(adresse)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await anna.GetAsync("/loeschen/kunde/1")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Absenden(anna, "/kunden/1/einstellungen", "/loeschen/kunde/1", ("name", "Muster & Söhne"), ("code", "000000"))).StatusCode);
        Assert.NotNull(Dienst<Kunden>().Lesen(1));
        // Die tägliche Arbeit bleibt offen, auch das Aufräumen von PCs und die Textbausteine.
        foreach (var seite in new[] { "/leitstand", "/kunden", "/computer", "/computer/1", "/kunden/1/einstellungen", "/bausteine", "/profil", "/loeschen/computer/1" }) {
            Assert.Equal(HttpStatusCode.OK, (await anna.GetAsync(seite)).StatusCode);
        }
        var start = WebUtility.HtmlDecode(await anna.GetStringAsync("/kunden/1/einstellungen"));
        Assert.DoesNotContain("href=\"/verwaltung\"", start, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/verwaltung\"", WebUtility.HtmlDecode(await anna.GetStringAsync("/")), StringComparison.Ordinal);
        Assert.DoesNotContain("/loeschen/kunde/1", start, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"/betreuer\"", WebUtility.HtmlDecode(await anna.GetStringAsync("/bausteine")), StringComparison.Ordinal);

        // Der einzige Verwalter bleibt es. Mit Einmalcode macht er eine zweite dazu, danach geht es.
        await Angemeldet();
        Assert.Contains("Mindestens ein Verwalter", await Text(await Absenden(_browser, "/betreuer", "/betreuer?handler=Rolle", ("id", "1"), ("verwalter", "false"), ("code", NeuerCode()))), StringComparison.Ordinal);
        Assert.Contains("Einmalcode stimmt nicht", await Text(await Absenden(_browser, "/betreuer", "/betreuer?handler=Rolle", ("id", "2"), ("verwalter", "true"), ("code", "000000"))), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, "/betreuer", "/betreuer?handler=Rolle", ("id", "2"), ("verwalter", "true"), ("code", NeuerCode()))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anna.GetAsync("/betreuer")).StatusCode); // Gilt sofort, ohne neues Anmelden.
        Assert.True(Dienst<Anmeldung>().VerwalterSetzen(1, false));
        Assert.False(Dienst<Anmeldung>().VerwalterSetzen(2, false));
        Assert.False(Dienst<Anmeldung>().Loeschen(2)); // Die letzte Verwalterin lässt sich auch nicht löschen.
        Assert.Contains("Zum Verwalter gemacht", WebUtility.HtmlDecode(await anna.GetStringAsync("/protokoll")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EinWiederherstellungscodeErsetztEinmalDenEinmalcode() {
        await Angemeldet();
        Assert.Contains("Du hast noch keine.", await Text("/profil"), StringComparison.Ordinal);
        Assert.Contains("Einmalcode stimmt nicht", await Text(await Absenden(_browser, "/profil", "/profil?handler=Notcodes", ("code", "000000"))), StringComparison.Ordinal);
        var codes = Einmaliges().Matches(await Text(await Absenden(_browser, "/profil", "/profil?handler=Notcodes", ("code", NeuerCode())))).Select(m => m.Groups[1].Value).Where(c => c != "betreuer-zuruecksetzen").ToList();
        Assert.Equal(Anmeldung.NotcodeZahl, codes.Distinct().Count());
        Assert.DoesNotContain(codes[0], await Text("/profil"), StringComparison.Ordinal); // Nur einmal gezeigt.

        // Handy weg: Kennwort und ein Code reichen, aber jeder nur einmal und nie ohne das Kennwort.
        using var neu = Browser();
        Assert.Equal(HttpStatusCode.OK, (await Anmelden(neu, "falsch", codes[0])).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await Anmelden(neu, _zugang.Kennwort, codes[0].ToLowerInvariant())).StatusCode);
        using var dritter = Browser();
        Assert.Equal(HttpStatusCode.OK, (await Anmelden(dritter, _zugang.Kennwort, codes[0])).StatusCode);
        Assert.Contains($"Du hast noch {Anmeldung.NotcodeZahl - 1} von", WebUtility.HtmlDecode(await neu.GetStringAsync("/profil")), StringComparison.Ordinal);
        Assert.Contains("Mit Wiederherstellungscode angemeldet", await Text("/protokoll"), StringComparison.Ordinal);

        // Wo es ums Löschen geht, gilt er nicht. Für die neue Authenticator-App schon.
        Assert.Contains("Einmalcode stimmt nicht", WebUtility.HtmlDecode(await (await Absenden(neu, "/profil", "/profil?handler=Kennwort", ("code", codes[1]))).Content.ReadAsStringAsync()), StringComparison.Ordinal);
        var geheimnis = Einmaliges().Match(WebUtility.HtmlDecode(await (await Absenden(neu, "/profil", "/profil?handler=Geheimnis", ("code", codes[1]))).Content.ReadAsStringAsync())).Groups[1].Value;
        Assert.NotEqual(_zugang.Geheimnis, geheimnis);
        Assert.Equal(HttpStatusCode.Redirect, (await _browser.GetAsync("/profil")).StatusCode); // Die andere Sitzung ist beendet.
        using var vierter = Browser();
        Assert.Equal(HttpStatusCode.OK, (await Anmelden(vierter, _zugang.Kennwort, NeuerCode())).StatusCode); // Das alte Geheimnis gilt nicht mehr.
        _dienst.Uhr.Jetzt += TimeSpan.FromSeconds(30);
        Assert.Equal(HttpStatusCode.Redirect, (await Anmelden(vierter, _zugang.Kennwort, Totp.Code(Base32(geheimnis), Totp.Schritt(_dienst.Uhr.Jetzt)))).StatusCode);

        // Zurücksetzen macht auch die Codes in der Schublade wertlos.
        var zugang = Dienst<Anmeldung>().Zuruecksetzen("Daniel");
        using var fuenfter = Browser();
        Assert.Equal(HttpStatusCode.OK, (await Anmelden(fuenfter, zugang.Kennwort, codes[2])).StatusCode);
    }

    [Fact]
    public async Task StillgelegteKundenUndComputerVerschwindenUndKoennenNichtsMelden() {
        var (platz, _) = await Meldung();
        await Angemeldet();
        async Task<HttpStatusCode> Melden() => (await platz.Melden(_dienst.Meldung())).StatusCode;

        // Ein einzelner PC.
        await Absenden(_browser, "/computer/1", "/computer/1?handler=Stilllegen", ("stilllegen", "true"));
        Assert.Equal(HttpStatusCode.Unauthorized, await Melden());
        Assert.DoesNotContain("href=\"/computer/1\"", await Text("/computer"), StringComparison.Ordinal);
        Assert.Contains("href=\"/computer/1\"", await Text("/computer?art=stillgelegt"), StringComparison.Ordinal);
        Assert.Contains("Der Computer ist stillgelegt", await Text("/computer/1"), StringComparison.Ordinal);
        Assert.Empty(Dienst<Kunden>().ComputerSuchen("PC-07", 10));
        Assert.Equal(0, Dienst<Kunden>().Lesen(1)!.Computer);
        var antwort = await Absenden(_browser, "/computer", "/computer?handler=Sammel", ("wahl", "1"), ("aktion", "aktivieren"));
        Assert.EndsWith("geaendert=1", antwort.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.NotEqual(HttpStatusCode.Unauthorized, await Melden());

        // Der ganze Kunde.
        Assert.DoesNotContain("Stillgelegt", await Text("/kunden"), StringComparison.Ordinal);
        await Absenden(_browser, "/kunden/1/einstellungen", "/kunden/1/einstellungen?handler=Stilllegen", ("stilllegen", "true"));
        Assert.Equal(HttpStatusCode.Unauthorized, await Melden());
        Assert.DoesNotContain("href=\"/kunden/1\"", await Text("/kunden"), StringComparison.Ordinal);
        Assert.Contains("href=\"/kunden/1\"", await Text("/kunden?stillgelegt=true"), StringComparison.Ordinal);
        Assert.DoesNotContain("PC-07", await Text("/computer"), StringComparison.Ordinal);
        Assert.Contains("PC-07", await Text("/computer?art=stillgelegt"), StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"k1\"", await Text("/neu"), StringComparison.Ordinal);
        Assert.Empty(Dienst<Kunden>().Liste());
        Assert.Single(Dienst<Kunden>().Liste(mitStillgelegten: true));
        // Auch ein noch gültiger Kundencode öffnet nichts.
        var code = Dienst<Kundencodes>().Anlegen("Muster & Söhne", Kundencodes.Standard);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _dienst.CreateClient().PostAsJsonAsync("/api/v1/registrierung", new Registrierung(code, "PC-08", "bob"))).StatusCode);
        Assert.Contains("Dieser Kunde ruht", await Text("/kunden/1/einstellungen"), StringComparison.Ordinal);
        Assert.Contains("Outlook öffnet sich nicht.", await Text("/meldungen?alle=true"), StringComparison.Ordinal); // Die Geschichte bleibt.

        await Absenden(_browser, "/kunden/1/einstellungen", "/kunden/1/einstellungen?handler=Stilllegen", ("stilllegen", "false"));
        Assert.NotEqual(HttpStatusCode.Unauthorized, await Melden());
        Enthaelt(await Text("/protokoll"), "PC stillgelegt", "PC wieder aktiviert", "Kunde stillgelegt", "Kunde wieder aktiviert");
    }

    [Fact]
    public async Task EinErsetzterComputerGibtSeineGeschichteAnDenNachfolger() {
        var code = _dienst.Kundencodes.KundeAnlegen("Muster & Söhne");
        var alt = await _dienst.Arbeitsplatz(code, "PC-ALT"); // anna, Platz 1
        await _dienst.Arbeitsplatz(code, "PC-NEU");           // anna, Platz 2
        var bob = await Benutzer(code, "PC-ALT", "bob");      // Platz 3, am neuen PC noch nie angemeldet
        (await alt.Melden(_dienst.Meldung(text: "Drucker druckt nicht."))).EnsureSuccessStatusCode();
        (await bob.Melden(_dienst.Meldung(text: "Bildschirm flackert."))).EnsureSuccessStatusCode();
        Assert.Null(Dienst<Inventar>().Speichern(1, "PC-ALT", new Inventarangaben("Empfang", "SN-ALT", "2027-02-01", "Lüfter laut")));
        await Angemeldet();
        Enthaelt(await Text("/computer/1"), "Wurde ersetzt durch", "PC-NEU");

        var antwort = await Absenden(_browser, "/computer/1", "/computer/1?handler=Ersetzen", ("neu", "2"));
        Assert.Equal("/computer/2", antwort.Headers.Location!.ToString());
        var neu = await Text("/computer/2");
        Enthaelt(neu, "Nachfolger von", "PC-ALT", "Drucker druckt nicht.", "Bildschirm flackert.", "bob", "Empfang", "Lüfter laut");
        Assert.DoesNotContain("SN-ALT", neu, StringComparison.Ordinal); // Die Seriennummer gehört zum alten Gerät.
        Assert.Equal(2, Dienst<Meldungen>().VomComputer(1, "PC-NEU", 10).Count);
        Assert.Empty(Dienst<Meldungen>().VomComputer(1, "PC-ALT", 10));

        // Der alte PC ruht und verweist auf den neuen.
        Assert.Equal(HttpStatusCode.Unauthorized, (await alt.Melden(_dienst.Meldung())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await bob.Melden(_dienst.Meldung())).StatusCode);
        Enthaelt(await Text("/computer/1"), "Ersetzt durch", "href=\"/computer/2\"", "Der Computer ist stillgelegt", "SN-ALT");
        Assert.DoesNotContain("PC-ALT", await Text("/computer"), StringComparison.Ordinal);
        Assert.Contains("PC ersetzt", await Text("/protokoll"), StringComparison.Ordinal);

        // Meldet sich bob zum ersten Mal am neuen PC an, übernimmt sein Zugang die alte Meldung. Er steht dort nur einmal.
        var bobNeu = await Benutzer(code, "PC-NEU", "bob");
        var benutzer = Dienst<Kunden>().Pc(2)!.Benutzer;
        Assert.Equal(["anna", "bob"], benutzer.Select(b => b.Benutzer));
        Assert.Equal(1, Dienst<Kunden>().MeldungenJePlatz(1)[benutzer[1].Id]);
        (await bobNeu.Melden(_dienst.Meldung())).EnsureSuccessStatusCode();

        // Sich selbst oder den PC eines anderen Kunden ersetzt keiner.
        Assert.Null(Dienst<Geraetetausch>().Ersetzen(1, "PC-NEU", "pc-neu"));
        Assert.Null(Dienst<Geraetetausch>().Ersetzen(1, "PC-NEU", "PC-FREMD"));
    }

    [Fact]
    public async Task MeldungenBekommenKategorienUndGehenIneinanderAuf() {
        var (platz, erste) = await Meldung("Drucker druckt nicht.");
        var doppelt = _dienst.Meldung(text: "Der Drucker geht immer noch nicht!");
        (await platz.Melden(doppelt)).EnsureSuccessStatusCode();
        await Angemeldet();
        var meldungen = Dienst<Meldungen>();

        Assert.Contains("Noch keine Kategorie", await Text("/kategorien"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, "/kategorien", "/kategorien", ("name", " Drucker "))).StatusCode);
        Assert.Contains("gibt es schon", await Text(await Absenden(_browser, "/kategorien", "/kategorien", ("name", "drucker"))), StringComparison.Ordinal);
        await Absenden(_browser, "/kategorien", "/kategorien", ("name", "E-Mail"));
        await Absenden(_browser, $"/meldung/{erste}/aendern", $"/meldung/{erste}/aendern", ("dringlichkeit", "Stoert"), ("mitKategorie", "true"), ("kategorie", "1"));
        Assert.Equal("Drucker", meldungen.Einzelheiten(erste)!.Kategorie);
        var gefiltert = await Text("/meldungen?kategorie=1");
        Assert.Contains("Drucker druckt nicht.", gefiltert, StringComparison.Ordinal);
        Assert.DoesNotContain("immer noch nicht", gefiltert, StringComparison.Ordinal);
        var antwort = await Absenden(_browser, "/meldungen", "/meldungen?handler=Sammel", ("wahl", doppelt.Id.ToString()), ("aktion", "einordnen"), ("kategorie", "2"));
        Assert.EndsWith("geaendert=1", antwort.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal("E-Mail", meldungen.Einzelheiten(doppelt.Id)!.Kategorie);
        // Mit der Kategorie verschwindet nur die Einordnung.
        await Absenden(_browser, "/kategorien", "/kategorien?handler=Loeschen", ("id", "2"));
        Assert.Null(meldungen.Einzelheiten(doppelt.Id)!.Kategorie);

        // Die zweite Meldung geht in der ersten auf, mit ihrer Zeit.
        Dienst<Zeiten>().Eintragen(1, doppelt.Id, DateOnly.FromDateTime(_dienst.Uhr.Jetzt.UtcDateTime), 15, "Treiber", null, 1);
        Enthaelt(await Text($"/meldung/{doppelt.Id}/aendern"), "Gehört zu einer anderen Meldung", "Drucker druckt nicht.");
        antwort = await Absenden(_browser, $"/meldung/{doppelt.Id}/aendern", $"/meldung/{doppelt.Id}/aendern?handler=Zusammen", ("ziel", erste.ToString()));
        Assert.Equal($"/meldung/{erste}", antwort.Headers.Location!.ToString());
        var aufgegangen = meldungen.Einzelheiten(doppelt.Id)!;
        Assert.Equal(MeldungsStatus.Erledigt, aufgegangen.Meldung.Status);
        Assert.Equal(erste, aufgegangen.GehoertZu);
        Assert.Contains("zusammen mit einer anderen Meldung", aufgegangen.Meldung.Hinweis, StringComparison.Ordinal);
        Assert.Contains("Der Drucker geht immer noch nicht!", meldungen.Einzelheiten(erste)!.Notiz, StringComparison.Ordinal);
        Assert.Equal(15, meldungen.Liste(nurOffene: true, 1).Single().Minuten);
        Assert.Contains("Zur gemeinsamen Meldung", await Text($"/meldung/{doppelt.Id}?reiter=verlauf"), StringComparison.Ordinal);
        Assert.Contains("Zusammengeführt", await Text($"/meldung/{doppelt.Id}/aendern"), StringComparison.Ordinal);
        Assert.NotNull(meldungen.Zusammenfuehren(doppelt.Id, erste, 1));
        Assert.NotNull(meldungen.Zusammenfuehren(erste, erste, 1));
    }

    [Fact]
    public async Task HinterEinemBenutzerStehtEinAnsprechpartner() {
        var (_, id) = await Meldung();
        await Angemeldet();
        var kunden = Dienst<Kunden>();
        Assert.Contains("Erst Kontakt anlegen", await Text("/kunden/1?reiter=benutzer"), StringComparison.Ordinal);
        Assert.Null(kunden.PersonSpeichern(1, null, "Anna Schmidt", "Buchhaltung", "0331 12345", null));
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, "/kunden/1?reiter=benutzer", "/kunden/1?handler=BenutzerPerson", ("benutzer", "ANNA"), ("person", "1"))).StatusCode);
        Assert.Equal("Anna Schmidt", kunden.Benutzerpersonen(1)["anna"].Name);
        Enthaelt(await Text("/computer/1"), "Anna Schmidt, Buchhaltung", "0331 12345");
        Assert.Contains("Anna Schmidt", await Text($"/meldung/{id}?reiter=computer"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await Absenden(_browser, "/kunden/1?reiter=benutzer", "/kunden/1?handler=BenutzerPerson", ("benutzer", "gibtesnicht"), ("person", "1"))).StatusCode);

        // Schickt das angebundene Programm seine Ansprechpartner neu, bleibt die Zuordnung.
        kunden.VonAussenSpeichern(1, new Stammdaten("Muster & Söhne", null, null, null, null, null), "wd-1", null, [new Kontaktperson(0, "anna schmidt", null, "0331 99999", null), new Kontaktperson(0, "Bert Neu", null, null, null)]);
        Assert.Equal("0331 99999", kunden.Benutzerpersonen(1)["anna"].Telefon);
        Assert.Equal("Buchhaltung", kunden.Benutzerpersonen(1)["anna"].Aufgabe);
        // Mit dem Ansprechpartner verschwindet sie.
        kunden.VonAussenSpeichern(1, new Stammdaten("Muster & Söhne", null, null, null, null, null), "wd-1", null, [new Kontaktperson(0, "Bert Neu", null, null, null)]);
        Assert.Empty(kunden.Benutzerpersonen(1));
    }

    [Theory]
    [InlineData("SendHelp/1.2.3", "1.2.3")]
    [InlineData("SendHelp/<b>", null)]
    [InlineData("Mozilla/5.0", null)]
    public async Task DerEmpfaengerNenntSeineVersion(string kennung, string? erwartet) {
        using var empfaenger = _dienst.Empfaenger();
        empfaenger.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", kennung);
        (await empfaenger.GetAsync("/api/v1/betreuer/meldungen")).EnsureSuccessStatusCode();
        Assert.Equal(erwartet, _dienst.Empfaengerzugaenge.Liste().Single().Version);
        await Angemeldet();
        Assert.Contains(erwartet is null ? "ohne Angabe der Version" : "SendHelp 1.2.3", await Text("/empfaenger"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("workDiary-plugin/sendhelp", true)]
    [InlineData("<script>alert(1)</script>", false)]
    public async Task DieAnbindungZeigtWomitSichDasProgrammMeldet(string kennung, bool gezeigt) {
        using var programm = _dienst.MitSchluessel(Dienst<Anbindungen>().Anlegen("workDiary"));
        programm.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", kennung);
        (await programm.GetAsync("/api/v1/anbindung/betreuer")).EnsureSuccessStatusCode();
        Assert.Equal(gezeigt ? kennung : null, Dienst<Anbindungen>().Liste().Single().Programm);
        await Angemeldet();
        Assert.Equal(gezeigt, (await Text("/anbindungen")).Contains($"Meldet sich als {kennung}", StringComparison.Ordinal));
    }
}
