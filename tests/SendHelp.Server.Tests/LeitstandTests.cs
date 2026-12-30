using System.Net;
using System.Text.RegularExpressions;
using SendHelp.Server.Alarm;
using SendHelp.Server.Vertrag;
using Microsoft.Extensions.DependencyInjection;

namespace SendHelp.Server.Tests;

/// <summary>Leitstand, Uhr, selbst angelegte Meldungen, Suche und das Warten auf Änderungen.</summary>
public sealed partial class LeitstandTests : Webtest {
    private T Dienst<T>() where T : notnull => _dienst.Services.GetRequiredService<T>();

    private async Task<string> Text(string seite) => WebUtility.HtmlDecode(await _browser.GetStringAsync(seite));

    private void Spaeter(double minuten) => _dienst.Uhr.Jetzt += TimeSpan.FromMinutes(minuten);

    private Task<HttpResponseMessage> UhrSetzen(Guid id, bool starten) =>
        Absenden(_browser, $"/meldung/{id}", $"/meldung/{id}?handler=Uhr", ("starten", starten ? "true" : "false"));

    private async Task<Guid> Notieren(params (string, string)[] felder) {
        var antwort = await Absenden(_browser, "/neu", "/neu", felder);
        Assert.Equal(HttpStatusCode.Redirect, antwort.StatusCode);
        return Guid.Parse(antwort.Headers.Location!.OriginalString["/meldung/".Length..]);
    }

    [Fact]
    public async Task StartZeigtWasAlsNaechstesDranIstUndHeuteErledigtes() {
        var (platz, erste) = await Meldung("Drucker klemmt");
        await Angemeldet();
        Spaeter(5);
        var dringend = _dienst.Meldung(text: "Nichts geht mehr") with { Dringlichkeit = Dringlichkeit.Arbeitsunfaehig };
        (await platz.Melden(dringend)).EnsureSuccessStatusCode();
        Assert.Contains($"data-quelle=\"/meldung/{dringend.Id}\"", await Text("/leitstand"), StringComparison.Ordinal);
        var andere = await Text($"/meldung/{erste}");
        Assert.Contains($"data-quelle=\"/meldung/{erste}\"", andere, StringComparison.Ordinal);
        Assert.Contains("Nichts geht mehr", andere, StringComparison.Ordinal); // Die Liste bleibt daneben stehen.

        // Rechts steht sie auch unter dem, was derselbe Computer sonst gemeldet hat.
        static string Liste(string seite) => seite[seite.IndexOf("id=\"liste\"", StringComparison.Ordinal)..seite.IndexOf("id=\"einzeln\"", StringComparison.Ordinal)];
        // Nach dem Erledigen geht es mit der nächsten weiter.
        var fertig = await Absenden(_browser, "/leitstand", $"/meldung/{dringend.Id}?handler=Abschliessen", ("erledigt", "true"));
        Assert.Equal("/leitstand", fertig.Headers.Location!.OriginalString);
        var start = await Text("/leitstand");
        Assert.Contains($"data-quelle=\"/meldung/{erste}\"", start, StringComparison.Ordinal);
        Assert.DoesNotContain("Nichts geht mehr", Liste(start), StringComparison.Ordinal);
        Assert.Contains("Nichts geht mehr", Liste(await Text("/leitstand?liste=heute")), StringComparison.Ordinal);
        // Wer eine heute erledigte öffnet, behält die Liste, in der sie steht.
        Assert.Contains("Nichts geht mehr", Liste(await Text($"/meldung/{dringend.Id}")), StringComparison.Ordinal);
        Spaeter(24 * 60);
        await Angemeldet(); // Die Sitzung ist inzwischen abgelaufen.
        Assert.DoesNotContain("Nichts geht mehr", await Text("/leitstand?liste=heute"), StringComparison.Ordinal);
        Assert.Empty(Dienst<Meldungen>().ErledigtSeit(_dienst.Uhr.Jetzt.UtcDateTime.AddHours(-10), 20));
    }

    [Fact]
    public async Task StartseiteSagtWasDranIstUndGibtDenNaechstenSchritt() {
        await Angemeldet();
        Assert.Contains("Nichts ist offen.", await Text("/"), StringComparison.Ordinal);
        var (platz, id) = await Meldung("Drucker klemmt");
        Assert.Contains("Eine neue Meldung wartet.", await Text("/"), StringComparison.Ordinal);
        (await platz.Melden(_dienst.Meldung(text: "Nichts geht mehr") with { Dringlichkeit = Dringlichkeit.Arbeitsunfaehig })).EnsureSuccessStatusCode();
        Dienst<Meldungen>().StatusSetzen(id, MeldungsStatus.Rueckruf, _dienst.Uhr.Jetzt.UtcDateTime.AddMinutes(5), null, Weg.Pc);
        Spaeter(10);
        var seite = await Text("/");
        Assert.Contains("Ein Kunde kann nicht arbeiten und ein Rückruf ist überfällig.", seite, StringComparison.Ordinal);
        Assert.Contains("Übernehmen", seite, StringComparison.Ordinal);
        Assert.True(seite.IndexOf("Nichts geht mehr", StringComparison.Ordinal) < seite.IndexOf("Drucker klemmt", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("breit", false)]
    [InlineData("schmal", true)]
    [InlineData("\"><script>", false)]
    public async Task MenueBleibtAufJederSeiteSoBreitWieGewaehlt(string? wahl, bool schmal) {
        await Angemeldet();
        foreach (var pfad in new[] { "/", "/leitstand" }) {
            using var anfrage = new HttpRequestMessage(HttpMethod.Get, pfad);
            if (wahl is not null) {
                anfrage.Headers.Add("Cookie", $"leiste={Uri.EscapeDataString(wahl)}");
            }
            var seite = await (await _browser.SendAsync(anfrage)).Content.ReadAsStringAsync();
            Assert.Contains("id=\"leistenknopf\"", seite, StringComparison.Ordinal);
            Assert.Equal(schmal, seite.Contains("enge-leiste", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(null, "light dark")]
    [InlineData("hell", "light")]
    [InlineData("dunkel", "dark")]
    [InlineData("\"><script>", "light dark")]
    public async Task FarbenGeltenWieGewaehltAuchBeimAnmelden(string? wahl, string schema) {
        for (var i = 0; i < 2; i++) {
            using var anfrage = new HttpRequestMessage(HttpMethod.Get, i == 0 ? "/anmelden" : "/");
            if (wahl is not null) {
                anfrage.Headers.Add("Cookie", $"farben={Uri.EscapeDataString(wahl)}");
            }
            var seite = await (await _browser.SendAsync(anfrage)).Content.ReadAsStringAsync();
            Assert.Contains($"name=\"color-scheme\" content=\"{schema}\"", seite, StringComparison.Ordinal);
            Assert.Equal(schema != "light dark", seite.Contains($"data-farben=\"{wahl ?? "hell"}\"", StringComparison.Ordinal));
            if (i == 0) {
                await Angemeldet();
            }
        }
    }

    [Fact]
    public async Task ReiterDerMeldungStehtInDerAdresse() {
        var (_, id) = await Meldung();
        await Angemeldet();
        Assert.Contains($"data-quelle=\"/meldung/{id}\"", await Text($"/meldung/{id}"), StringComparison.Ordinal);
        var verlauf = await Text($"/meldung/{id}?reiter=verlauf");
        Assert.Contains($"data-quelle=\"/meldung/{id}?reiter=verlauf\"", verlauf, StringComparison.Ordinal);
        // Kein Bildschirmfoto, also auch kein Blatt dafür. Dann liegt das erste vorn.
        Assert.Contains($"data-quelle=\"/meldung/{id}\"", await Text($"/meldung/{id}?reiter=foto"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EsLaeuftHoechstensEineUhrUndPausenZaehlenNicht() {
        var (platz, a) = await Meldung("Erste");
        var zweite = _dienst.Meldung(text: "Zweite");
        (await platz.Melden(zweite)).EnsureSuccessStatusCode();
        await Angemeldet();
        var uhren = Dienst<Uhren>();
        await UhrSetzen(a, true);
        Spaeter(10);
        await UhrSetzen(a, true); // Ein zweiter Klick beginnt nicht von vorn.
        Spaeter(2);
        await UhrSetzen(zweite.Id, true);
        Assert.Equal(zweite.Id, uhren.Laufende(1)!.MeldungId);
        Spaeter(30);
        await UhrSetzen(zweite.Id, false);
        Assert.Null(uhren.Laufende(1));
        Spaeter(60);
        await UhrSetzen(a, true);
        Spaeter(3);
        Assert.Equal((15, true), (uhren.Stand(a, 1)!.Minuten, uhren.Stand(a, 1)!.Laeuft));
        Assert.Equal((30, false), (uhren.Stand(zweite.Id, 1)!.Minuten, uhren.Stand(zweite.Id, 1)!.Laeuft));
        var seite = await Text("/kunden"); // Auf jeder Seite zu sehen.
        Assert.Contains("0:15:00", seite, StringComparison.Ordinal);
        Assert.False(uhren.Starten(Guid.NewGuid(), 1));
    }

    [Fact]
    public async Task JederBetreuerHatSeineUhrUndBekommtSeineZeit() {
        var (platz, id) = await Meldung("Erste");
        var andere = _dienst.Meldung(text: "Andere");
        (await platz.Melden(andere)).EnsureSuccessStatusCode();
        Dienst<Anmeldung>().Anlegen("Anna");
        await Angemeldet();
        var uhren = Dienst<Uhren>();
        await UhrSetzen(id, true);
        uhren.Starten(andere.Id, 2);
        Spaeter(10);
        uhren.Starten(id, 2); // Hält nur Annas andere Uhr an, nicht die von Daniel.
        Spaeter(20);
        Assert.Equal((30, 20, 10), (uhren.Stand(id, 1)!.Minuten, uhren.Stand(id, 2)!.Minuten, uhren.Stand(andere.Id, 2)!.Minuten));
        Assert.Equal((true, true, false), (uhren.Stand(id, 1)!.Laeuft, uhren.Stand(id, 2)!.Laeuft, uhren.Stand(andere.Id, 2)!.Laeuft));
        Assert.Contains("0:30:00", await Text("/kunden"), StringComparison.Ordinal); // In der Leiste steht die eigene.

        await Absenden(_browser, $"/meldung/{id}", $"/meldung/{id}", ("status", "Erledigt"));
        Assert.Equal([("Daniel", 30), ("Anna", 20)], Dienst<Zeiten>().ZurMeldung(id).OrderBy(z => z.BetreuerId).Select(z => (z.Betreuer!, z.Minuten)));
        Assert.Empty(uhren.ZurMeldung(id));
        Assert.Equal(10, uhren.Stand(andere.Id, 2)!.Minuten); // Die Uhr an der anderen Meldung bleibt.
        Assert.Equal("Daniel", Dienst<Meldungen>().Einzelheiten(id)!.Verlauf[^1].Betreuer);
        Assert.EndsWith(";\"Anna\";10:10;;ja\r\n", System.Text.Encoding.UTF8.GetString(await _browser.GetByteArrayAsync("/zeiten.csv?offen=true")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WasAmEmpfaengerGeschiehtZaehltFuerSeinenBetreuer() {
        var (platz, id) = await Meldung("Erste");
        var zweite = _dienst.Meldung(text: "Zweite");
        (await platz.Melden(zweite)).EnsureSuccessStatusCode();
        var zugaenge = _dienst.Empfaengerzugaenge;
        using var buero = _dienst.MitSchluessel(zugaenge.Anlegen("Büro", 1));
        using var lager = _dienst.MitSchluessel(zugaenge.Anlegen("Lager"));
        (await buero.Setzen(id, MeldungsStatus.Gesehen)).EnsureSuccessStatusCode();
        (await lager.Setzen(zweite.Id, MeldungsStatus.Gesehen)).EnsureSuccessStatusCode();
        Assert.Equal("Daniel", Dienst<Meldungen>().Einzelheiten(id)!.Verlauf[^1].Betreuer);
        Assert.Null(Dienst<Meldungen>().Einzelheiten(zweite.Id)!.Verlauf[^1].Betreuer);

        await Angemeldet();
        Assert.Contains("Noch niemandem zugeordnet", await Text("/empfaenger"), StringComparison.Ordinal);
        await Absenden(_browser, "/empfaenger", "/empfaenger?handler=Zuordnen", ("id", "2"), ("betreuer", "1"));
        Assert.All(zugaenge.Liste(), e => Assert.Equal("Daniel", e.Betreuer));
        await Absenden(_browser, "/empfaenger", "/empfaenger?handler=Zuordnen", ("id", "2"), ("betreuer", "99")); // Den gibt es nicht.
        Assert.All(zugaenge.Liste(), e => Assert.Equal("Daniel", e.Betreuer));
        (await lager.Setzen(zweite.Id, MeldungsStatus.Erledigt)).EnsureSuccessStatusCode();
        Assert.Equal("Daniel", Dienst<Meldungen>().Einzelheiten(zweite.Id)!.Verlauf[^1].Betreuer);

        await Absenden(_browser, "/betreuer", "/betreuer?handler=Speichern", ("id", "1"), ("name", "Daniel"), ("mail", "quatsch"));
        Assert.Null(Dienst<Anmeldung>().Lesen(1)!.Mail);
        await Absenden(_browser, "/betreuer", "/betreuer?handler=Speichern", ("id", "1"), ("name", "Daniel"), ("mail", " daniel@example.org "));
        Assert.Equal("daniel@example.org", Dienst<Anmeldung>().Lesen(1)!.Mail);
    }

    [Fact]
    public async Task UebergabeNenntJeZeitDieAdresseIhresBetreuers() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        var anmeldung = Dienst<Anmeldung>();
        anmeldung.Anlegen("Anna");
        anmeldung.MailSetzen(2, "anna@example.org");
        await Angemeldet();
        var zeiten = Dienst<Zeiten>();
        zeiten.Eintragen(1, null, new(2027, 1, 7), 30, "Anna", new TimeOnly(8, 0), 2);
        zeiten.Eintragen(1, null, new(2027, 1, 7), 30, "Daniel", new TimeOnly(9, 0), 1);
        zeiten.Eintragen(1, null, new(2027, 1, 7), 30, "Von früher", new TimeOnly(10, 0));
        Assert.Contains("fehlt oben noch deine E-Mail-Adresse", await Text("/zeiten/uebergabe"), StringComparison.Ordinal);
        var gespeichert = await Absenden(_browser, "/zeiten/uebergabe", "/zeiten/uebergabe?handler=Zuordnung", ("mail", "daniel@example.org"));
        Assert.True(gespeichert.StatusCode == HttpStatusCode.Redirect, $"{gespeichert.StatusCode} {await gespeichert.Content.ReadAsStringAsync()}");
        var datei = await (await Absenden(_browser, "/zeiten/uebergabe", "/zeiten/uebergabe?handler=Datei", ("ids", "1,2,3"))).Content.ReadAsStringAsync();
        // Wo kein Betreuer steht, gilt die Adresse dessen, der die Datei holt.
        Assert.Equal(["\"anna@example.org\"", "\"daniel@example.org\"", "\"daniel@example.org\""], datei.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(z => z.Split(';')[0]));
    }

    [Theory]
    [InlineData("20", "20", "false", 0, true)]   // Nur die Notiz gespeichert: Die Uhr läuft weiter.
    [InlineData("20", "20", "true", 20, false)]  // Erledigt mit der Zeit der Uhr.
    [InlineData("35", "20", "true", 35, false)]  // Von Hand geändert.
    [InlineData("35", "20", "false", 35, false)] // Eingetragen, damit ist die Zeit der Uhr verbraucht.
    [InlineData("", "20", "true", 0, false)]     // Absichtlich geleert.
    [InlineData("", "", "true", 20, false)]      // Die Uhr lief erst nach dem Laden der Seite los.
    public async Task UhrUndEingetrageneMinutenZaehlenNieDoppelt(string minuten, string ausUhr, string erledigt, int eingetragen, bool uhrBleibt) {
        var (_, id) = await Meldung();
        await Angemeldet();
        await UhrSetzen(id, true);
        Spaeter(20);
        Assert.Contains("name=\"ausUhr\" value=\"20\"", await Text($"/meldung/{id}"), StringComparison.Ordinal);
        await Absenden(_browser, $"/meldung/{id}", $"/meldung/{id}?handler=Abschliessen",
            ("notiz", "Notiz"), ("minuten", minuten), ("ausUhr", ausUhr), ("erledigt", erledigt));
        Assert.Equal(eingetragen, Dienst<Zeiten>().ZurMeldung(id).Sum(z => z.Minuten));
        Assert.Equal(uhrBleibt, Dienst<Uhren>().Stand(id, 1) is not null);
        Assert.Equal("Notiz", Dienst<Meldungen>().Einzelheiten(id)!.Notiz);
    }

    [Fact]
    public async Task ErledigtKlapptDieNotizAufUndBeiFehlernBleibtSieOffen() {
        var (_, id) = await Meldung();
        await Angemeldet();
        var seite = $"/meldung/{id}";
        const string Zu = "<details class=\"menue abschliessen\">", Offen = "<details class=\"menue abschliessen\" open=\"open\">";
        Assert.Contains(Zu, await Text(seite), StringComparison.Ordinal);
        Assert.DoesNotContain("Deine Notiz", await Text(seite), StringComparison.Ordinal);

        var fehler = await Absenden(_browser, seite, seite + "?handler=Abschliessen", ("notiz", "Patrone leer"), ("minuten", "0"), ("erledigt", "true"));
        var text = await fehler.Content.ReadAsStringAsync();
        Assert.Contains(Offen, text, StringComparison.Ordinal);
        Assert.Contains("Patrone leer</textarea>", text, StringComparison.Ordinal);

        // Zwischendurch gespeichert: Die Notiz steht im Verlauf, das Menü ist wieder zu.
        var gespeichert = await Absenden(_browser, seite, seite + "?handler=Abschliessen", ("notiz", "Patrone leer"), ("erledigt", "false"));
        Assert.Equal(seite, gespeichert.Headers.Location!.OriginalString);
        text = await Text(seite);
        Assert.Contains(Zu, text, StringComparison.Ordinal);
        Assert.Contains("Deine Notiz, nur für dich</small>Patrone leer", text, StringComparison.Ordinal);
    }

    /// <summary>Das Stylesheet wird aus stil/ erzeugt. Wer danach eine Seite ändert und es vergisst, merkt es hier.</summary>
    [Fact]
    public async Task ErzeugtesStylesheetKenntAlleKlassenDerSeiten() {
        var (_, id) = await Meldung();
        await Angemeldet();
        var css = (await _browser.GetStringAsync("/uebersicht.css")).Replace("\\", "", StringComparison.Ordinal);
        var fehlend = new SortedSet<string>();
        foreach (var pfad in new[] { "/", "/leitstand", $"/meldung/{id}", "/meldungen", "/termine", "/kunden", "/kunden/1", "/kunden/1?reiter=meldungen", "/kunden/1?reiter=computer", "/kunden/1?reiter=zeiten", "/kunden/1?reiter=termine", "/kunden/1?reiter=kontakte", "/kunden/1/einstellungen", "/computer", "/zeiten", "/auswertung", "/verwaltung", "/servicezeiten", "/bausteine", "/zugriffe", "/zeiten/uebergabe", "/neu" }) {
            foreach (Match m in Klassen().Matches(await _browser.GetStringAsync(pfad))) {
                fehlend.UnionWith(m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(k => char.IsLetter(k[0]) && k != "frage" && !css.Contains("." + k, StringComparison.Ordinal)));
            }
        }
        Assert.Empty(fehlend); // "frage" ist die gewöhnliche Marke ohne eigene Farbe, Klassen mit Ziffer vorn stehen im Stylesheet anders geschrieben.
    }

    [GeneratedRegex("class=\"([^\"]*)\"")]
    private static partial Regex Klassen();

    [Fact]
    public async Task ImEmpfaengerErledigtTraegtDieGelaufeneZeitEin() {
        var (_, id) = await Meldung();
        Dienst<Uhren>().Starten(id, 1);
        Spaeter(12);
        var empfaenger = _dienst.Empfaenger();
        for (var i = 0; i < 2; i++) { // Ein wiederholtes "Erledigt" trägt nichts doppelt ein.
            (await empfaenger.Setzen(id, MeldungsStatus.Erledigt)).EnsureSuccessStatusCode();
        }
        Assert.Equal(12, Assert.Single(Dienst<Zeiten>().ZurMeldung(id)).Minuten);
        Assert.Null(Dienst<Uhren>().Laufende(1));
        Assert.False(Dienst<Uhren>().Starten(id, 1));
    }

    [Fact]
    public async Task SelbstNotiertesLoestKeinenAlarmAusUndZaehltNichtAlsComputer() {
        var (platz, _) = await Meldung();
        await Angemeldet();
        Assert.Contains("PC-07, anna", await Text("/neu"), StringComparison.Ordinal);
        var id = await Notieren(("wo", "k1"), ("text", "Ruft wegen der Rechnung an"), ("herkunft", "Telefon"), ("dringlichkeit", "Arbeitsunfaehig"), ("uhrStarten", "true"));
        Assert.Equal(id, Dienst<Uhren>().Laufende(1)!.MeldungId);
        Assert.DoesNotContain(Dienst<Alarmspeicher>().Offene(), o => o.Id == id);
        var kunde = Dienst<Kunden>().Lesen(1)!;
        Assert.Equal((1, 2), (kunde.Computer, kunde.Offene));
        Assert.Single(Dienst<Kunden>().Computer(1));
        Assert.Single(_dienst.Arbeitsplaetze.Liste());
        Assert.Equal(1, _dienst.Zugangsloeschung.KundeUmfang("Muster & Söhne")!.Arbeitsplaetze);

        // Eine zweite ohne Computer nimmt denselben internen Platz, eine mit Computer den echten.
        await Notieren(("wo", "k1"), ("text", "Noch etwas"), ("herkunft", "Mail"), ("dringlichkeit", "Frage"));
        var nummer = _dienst.Arbeitsplaetze.Liste()[0].Id;
        var amPc = await Notieren(("wo", $"c1-{nummer}"), ("text", "Maus klemmt"), ("herkunft", "Persoenlich"), ("dringlichkeit", "Frage"));
        using (var db = Dienst<Datenbank>().Oeffnen()) {
            Assert.Equal(2, db.Wert<long>("SELECT COUNT(*) FROM arbeitsplaetze"));
        }
        Assert.Contains("<b>PC-07</b>", await Text($"/meldung/{amPc}"), StringComparison.Ordinal);
        var seite = await Text($"/meldung/{id}");
        Assert.Contains("Von dir notiert", seite, StringComparison.Ordinal);
        Assert.DoesNotContain("Hinweis an den Kunden", seite, StringComparison.Ordinal);
        // Der Kunde kommt nicht daran, der Empfänger am PC zeigt sie als schon gesehen.
        Assert.Equal(HttpStatusCode.NotFound, (await platz.GetAsync($"/api/v1/meldungen/{id}")).StatusCode);
        Assert.Equal(3, (await _dienst.Empfaenger().Liste()).Meldungen.Count(m => m.Status == MeldungsStatus.Gesehen));
        Assert.Null(Dienst<Statistik>().Rechnen().Monat.Reaktion);
        (await platz.GetAsync("/api/v1/info")).EnsureSuccessStatusCode();
    }

    [Theory]
    [InlineData("", "Text")]
    [InlineData("k99", "Text")]
    [InlineData("c1-99", "Text")]
    [InlineData("c2-1", "Text")] // Computer eines anderen Kunden
    [InlineData("k1x", "Text")]
    [InlineData("k1", "  ")]
    public async Task UnvollstaendigeEigeneMeldungWirdNichtAngelegt(string wo, string text) {
        await Meldung();
        _dienst.Kundencodes.KundeAnlegen("Andere");
        await Angemeldet();
        var antwort = await Absenden(_browser, "/neu", "/neu", ("wo", wo), ("text", text), ("rueckruf", "0331 99"));
        var seite = await antwort.Content.ReadAsStringAsync();
        Assert.Contains("role=\"alert\"", seite, StringComparison.Ordinal);
        Assert.Contains("0331 99", seite, StringComparison.Ordinal);
        Assert.Single(Dienst<Meldungen>().Liste(nurOffene: false));
    }

    [Fact]
    public async Task SucheFindetKundeNummerComputerUndMeldung() {
        var (_, id) = await Meldung("Drucker im Flur klemmt");
        Dienst<Kunden>().StammdatenSpeichern(1, new Stammdaten(Dienst<Kunden>().Lesen(1)!.Name, "Frau Beispiel", "+49 (0)331 1234-56", null, null, null));
        await Angemeldet();
        async Task<string> Suchen(string suche) =>
            WebUtility.HtmlDecode(await (await Absenden(_browser, "/suche", "/suche", ("suche", suche))).Content.ReadAsStringAsync());
        foreach (var suche in new[] { "söhne", "BEISPIEL", "0331 123456", "0049331123456", "331/1234" }) {
            Assert.Contains("href=\"/kunden/1\"", await Suchen(suche), StringComparison.Ordinal);
        }
        Assert.Contains("href=\"/kunden/1?reiter=computer\"", await Suchen("pc-07"), StringComparison.Ordinal);
        Assert.Contains($"href=\"/meldung/{id}\"", await Suchen("flur drucker"), StringComparison.Ordinal);
        foreach (var suche in new[] { "0332 123456", "gibtesnicht" }) {
            Assert.Contains("Nichts gefunden", await Suchen(suche), StringComparison.Ordinal);
        }
        Assert.DoesNotContain("href=\"/kunden/1\"", await Suchen("s"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OffeneSeiteErfaehrtSofortVonNeuem() {
        var (platz, id) = await Meldung();
        await Angemeldet();
        var marke = await _browser.GetStringAsync("/live?marke=alt");
        Assert.Contains($"data-marke=\"{marke}\"", await _browser.GetStringAsync("/"), StringComparison.Ordinal);
        async Task<string> Nach(Func<Task> tun) {
            var warten = _browser.GetStringAsync($"/live?marke={marke}");
            await Task.Delay(100);
            Assert.False(warten.IsCompleted);
            await tun();
            var neu = await warten.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotEqual(marke, neu);
            return neu;
        }
        marke = await Nach(async () => (await platz.Melden(_dienst.Meldung())).EnsureSuccessStatusCode());
        marke = await Nach(() => { Dienst<Uhren>().Starten(id, 1); return Task.CompletedTask; });
        await Nach(() => { Dienst<Uhren>().Anhalten(id, 1); return Task.CompletedTask; });
    }
}
