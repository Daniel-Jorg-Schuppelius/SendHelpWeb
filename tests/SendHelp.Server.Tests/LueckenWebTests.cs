using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SendHelp.Server.Alarm;
using SendHelp.Server.Vertrag;

namespace SendHelp.Server.Tests;

/// <summary>Was sich früher nur in der Einstellungsdatei oder gar nicht ändern ließ.</summary>
public sealed partial class LueckenWebTests : Webtest {
    private T Dienst<T>() where T : notnull => _dienst.Services.GetRequiredService<T>();

    /// <summary>Ein Einmalcode gilt nur einmal.</summary>
    private string NeuerCode() {
        _dienst.Uhr.Jetzt += TimeSpan.FromMinutes(1);
        return Code();
    }

    [GeneratedRegex("<code>([0-9a-f]{64})</code>")]
    private static partial Regex Gezeigt();

    private static async Task<string> Text(HttpResponseMessage antwort) => WebUtility.HtmlDecode(await antwort.Content.ReadAsStringAsync());

    private Task<HttpResponseMessage> Einstellen(string handler, params (string, string)[] felder) =>
        Absenden(_browser, "/einstellungen", "/einstellungen?handler=" + handler, felder);

    [Fact]
    public async Task AnrufUndMailLassenSichEinstellenUndGeltenSofort() {
        await Angemeldet();
        var (anruf, mail) = (Dienst<Anrufeinstellungen>(), Dienst<Maileinstellungen>());
        Assert.False(Dienst<ITelefon>().Eingerichtet || Dienst<IMailversand>().Eingerichtet);

        (string, string)[] konto = [("sipServer", "sip.example.org:5060"), ("benutzer", "sendhelp"), ("kennwort", "streng-geheim"), ("nummer", "+4930111, +49170222"), ("testtag", "Tuesday"), ("testzeit", "10:15")];
        Assert.Contains("Einmalcode stimmt nicht", await Text(await Einstellen("Anruf", [.. konto, ("code", "000000")])), StringComparison.Ordinal);
        Assert.Contains("Die Nummer darf nur Ziffern", await Text(await Einstellen("Anruf", [.. konto[..3], ("nummer", "110; rm"), ("testzeit", "10:15"), ("code", NeuerCode())])), StringComparison.Ordinal);
        Assert.False(Dienst<ITelefon>().Eingerichtet);

        Assert.Equal(HttpStatusCode.Redirect, (await Einstellen("Anruf", [.. konto, ("code", NeuerCode())])).StatusCode);
        Assert.Equal(("sip.example.org:5060", "streng-geheim", DayOfWeek.Tuesday, new TimeOnly(10, 15)), (anruf.SipServer, anruf.Kennwort, anruf.Testtag, anruf.Testzeit));
        Assert.Equal(["+4930111", "+49170222"], anruf.Nummern);
        Assert.True(Dienst<ITelefon>().Eingerichtet);
        // Das Kennwort steht nie auf der Seite, und ein leeres Feld lässt es stehen.
        Assert.DoesNotContain("streng-geheim", await Text(await _browser.GetAsync("/einstellungen")), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await Einstellen("Anruf", [.. konto.Where(f => f.Item1 != "kennwort"), ("kennwort", ""), ("code", NeuerCode())])).StatusCode);
        Assert.Equal("streng-geheim", anruf.Kennwort);

        Assert.Contains("unter „An“ stimmt nicht", await Text(await Einstellen("Mail", ("an", "a@example.org, quatsch"), ("server", "127.0.0.1"), ("port", "25"), ("code", NeuerCode()))), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await Einstellen("Mail", ("an", "a@example.org, b@example.org"), ("von", "sendhelp@example.org"), ("server", "smtp.example.org"),
            ("port", "587"), ("benutzer", "post"), ("kennwort", "auch-geheim"), ("verschluesselt", "true"), ("code", NeuerCode()))).StatusCode);
        Assert.Equal((2, "smtp.example.org", 587, "post", "auch-geheim", true), (mail.Empfaenger.Count, mail.Server, mail.Port, mail.Benutzer, mail.Kennwort, mail.Verschluesselt));
        Assert.True(Dienst<IMailversand>().Eingerichtet);

        // Nach einem Neustart gilt, was gespeichert wurde, nicht die Datei.
        var (neuAnruf, neuMail) = (new Anrufeinstellungen { Piper = "/opt/piper" }, new Maileinstellungen());
        new Betriebseinstellungen(Dienst<Ablage>(), neuAnruf, neuMail, new Loeschfristen(), new Grenzwerte(), new ConfigurationBuilder().AddInMemoryCollection().Build()).Laden();
        Assert.Equal(("sendhelp", "streng-geheim", "/opt/piper", "a@example.org, b@example.org"), (neuAnruf.Benutzer, neuAnruf.Kennwort, neuAnruf.Piper, neuMail.An));

        // Ganz leer schaltet den Anruf ab und vergisst das Kennwort.
        Assert.Equal(HttpStatusCode.Redirect, (await Einstellen("Anruf", ("sipServer", ""), ("benutzer", ""), ("kennwort", ""), ("nummer", ""), ("testzeit", "09:30"), ("code", NeuerCode()))).StatusCode);
        Assert.Equal((false, ""), (Dienst<ITelefon>().Eingerichtet, anruf.Kennwort));
    }

    [Fact]
    public async Task FristenGrenzenUndAdresseLassenSichEinstellen() {
        await Angemeldet();
        (string, string)[] fristen = [("bildHoechstens", "60"), ("diagnose", "20"), ("diagnoseHoechstens", "60"), ("meldung", "200"), ("arbeitsplatz", "300"), ("zeit", "2000"), ("termin", "100"), ("zugriff", "14")];
        Assert.Contains("mindestens zwei Tage", await Text(await Einstellen("Fristen", [.. fristen[..7], ("zugriff", "1"), ("code", NeuerCode())])), StringComparison.Ordinal);
        Assert.Contains("nicht länger sein als ihr Höchstalter", await Text(await Einstellen("Fristen", [("diagnose", "61"), .. fristen.Where(f => f.Item1 != "diagnose"), ("code", NeuerCode())])), StringComparison.Ordinal);
        Assert.Equal(365, Dienst<Loeschfristen>().Meldung);
        Assert.Equal(HttpStatusCode.Redirect, (await Einstellen("Fristen", [.. fristen, ("code", NeuerCode())])).StatusCode);
        var f = Dienst<Loeschfristen>();
        Assert.Equal((60, 20, 60, 200, 300, 2000, 100, 14), (f.BildHoechstens, f.Diagnose, f.DiagnoseHoechstens, f.Meldung, f.Arbeitsplatz, f.Zeit, f.Termin, f.Zugriff));

        (string, string)[] grenzen = [("arbeitsplaetzeJeKunde", "1"), ("alarmeJeArbeitsplatz", "5"), ("antwortenJeArbeitsplatz", "20"), ("alarmeJeKunde", "30"), ("registrierungenJeMinute", "1000")];
        Assert.Contains("zwischen 1 und", await Text(await Einstellen("Grenzen", [("arbeitsplaetzeJeKunde", "0"), .. grenzen[1..], ("code", NeuerCode())])), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await Einstellen("Grenzen", [.. grenzen, ("code", NeuerCode())])).StatusCode);
        // Die neue Grenze greift ohne Neustart: Der zweite PC desselben Kunden kommt nicht mehr herein.
        var code = _dienst.Kundencodes.KundeAnlegen("Muster");
        await _dienst.Arbeitsplatz(code);
        var zweiter = await _dienst.CreateClient().PostAsync("/api/v1/registrierung", System.Net.Http.Json.JsonContent.Create(new Registrierung(code, "PC-08", "bernd")));
        Assert.Equal(HttpStatusCode.Conflict, zweiter.StatusCode);

        Assert.Contains("muss mit https:// beginnen", await Text(await Einstellen("Adresse", ("adresse", "javascript:alert(1)"), ("code", NeuerCode()))), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await Einstellen("Adresse", ("adresse", " https://hilfe.example.org "), ("code", NeuerCode()))).StatusCode);
        Assert.Equal("https://hilfe.example.org", Dienst<IConfiguration>()["Adresse"]);
        var seite = await Text(await _browser.GetAsync("/einstellungen"));
        Assert.Contains("value=\"https://hilfe.example.org\"", seite, StringComparison.Ordinal);
        Assert.Contains("href=\"/einstellungen\"", await Text(await _browser.GetAsync("/verwaltung")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EmpfaengerUndAnbindungLassenSichUmbenennenUndBekommenNeueSchluessel() {
        var alt = _dienst.Empfaengerzugaenge.Anlegen("Büro");
        _dienst.Empfaengerzugaenge.Anlegen("Werkstatt");
        var altAnbindung = Dienst<Anbindungen>().Anlegen("workDiary");
        await Angemeldet();

        Assert.Contains("gibt es schon", await Text(await Absenden(_browser, "/empfaenger", "/empfaenger?handler=EmpfaengerName", ("id", "1"), ("name", "Werkstatt"))), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, "/empfaenger", "/empfaenger?handler=EmpfaengerName", ("id", "1"), ("name", " Empfang "))).StatusCode);
        Assert.Equal(["Empfang", "Werkstatt"], _dienst.Empfaengerzugaenge.Liste().Select(e => e.Name));
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, "/anbindungen", "/anbindungen?handler=AnbindungName", ("id", "1"), ("name", "Zeiterfassung"))).StatusCode);
        Assert.Equal("Zeiterfassung", Dienst<Anbindungen>().Liste().Single().Name);

        Assert.Contains("Einmalcode stimmt nicht", await Text(await Absenden(_browser, "/empfaenger", "/empfaenger?handler=EmpfaengerSchluessel", ("id", "1"), ("code", "000000"))), StringComparison.Ordinal);
        Assert.NotNull(_dienst.Empfaengerzugaenge.MeldetSich(alt));
        var neu = Gezeigt().Match(await Text(await Absenden(_browser, "/empfaenger", "/empfaenger?handler=EmpfaengerSchluessel", ("id", "1"), ("code", NeuerCode())))).Groups[1].Value;
        Assert.Null(_dienst.Empfaengerzugaenge.MeldetSich(alt));
        Assert.Equal(1, _dienst.Empfaengerzugaenge.MeldetSich(neu)?.Id);

        var neuAnbindung = Gezeigt().Match(await Text(await Absenden(_browser, "/anbindungen", "/anbindungen?handler=AnbindungSchluessel", ("id", "1"), ("code", NeuerCode())))).Groups[1].Value;
        Assert.Null(Dienst<Anbindungen>().MeldetSich(altAnbindung));
        Assert.Equal(1, Dienst<Anbindungen>().MeldetSich(neuAnbindung));
    }

    [Fact]
    public async Task DieSicherungKommtNurMitEinmalcodeUndIstEineLesbareDatenbank() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        await Angemeldet();
        Assert.Contains("Einmalcode stimmt nicht", await Text(await Absenden(_browser, "/verwaltung", "/verwaltung?handler=Sicherung", ("code", "000000"))), StringComparison.Ordinal);

        var antwort = await Absenden(_browser, "/verwaltung", "/verwaltung?handler=Sicherung", ("code", NeuerCode()));
        Assert.Equal("application/octet-stream", antwort.Content.Headers.ContentType?.MediaType);
        var datei = Path.Combine(Path.GetDirectoryName(_dienst.Datenbankpfad)!, "geholt.db");
        await File.WriteAllBytesAsync(datei, await antwort.Content.ReadAsByteArrayAsync());
        using (var kopie = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = datei, Pooling = false }.ToString())) {
            kopie.Open();
            Assert.Equal("Muster", kopie.Wert<string>("SELECT name FROM kunden"));
        }
        // Die Zwischendatei neben der Datenbank ist wieder weg.
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(_dienst.Datenbankpfad)!, "abruf-*.db"));
    }

    [Fact]
    public void DerBefehlSichernSchreibtGepruefteKopienUndBehaeltNurDieNeuesten() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        var ordner = Path.Combine(Path.GetDirectoryName(_dienst.Datenbankpfad)!, "sicherung");
        using var ausgabe = new StringWriter();
        for (var i = 0; i < 3; i++) {
            Assert.Equal(0, Verwaltung.Ausfuehren(["sichern", ordner, "2"], _dienst.Services, ausgabe));
            _dienst.Uhr.Jetzt += TimeSpan.FromHours(24);
        }
        Assert.Equal(["sendhelp-20270112-090000.db", "sendhelp-20270113-090000.db"], Directory.GetFiles(ordner).Select(Path.GetFileName).Order());
        Assert.Equal(_dienst.Uhr.Jetzt.UtcDateTime.AddHours(-24), File.GetLastWriteTimeUtc(Dienst<Datenbank>().Sicherungsmarke));
        Assert.Contains(Dienst<Betrieb>().Pruefen(), p => p is { Name: "Sicherung", Gut: true });
        Assert.Contains("1 ältere entfernt", ausgabe.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task EineMeldungLaesstSichKorrigierenUndEinzelnLoeschen() {
        var (platz, vomKunden) = await Meldung();
        _dienst.Kundencodes.KundeAnlegen("Zweite GmbH");
        var selbst = Dienst<Meldungen>().SelbstAnlegen(1, null, Herkunft.Telefon, Dringlichkeit.Frage, "Drucker druckt streifig.", null, 1)!.Value;
        Dienst<Zeiten>().Eintragen(1, selbst, new DateOnly(2027, 1, 11), 30, "Am Telefon", betreuer: 1);
        Dienst<Zeiten>().Eintragen(1, selbst, new DateOnly(2027, 1, 10), 15, "Schon abgerechnet");
        Dienst<Zeiten>().Abrechnen([2], _dienst.Uhr.Jetzt.UtcDateTime);
        await Angemeldet();
        Assert.Contains($"/meldung/{selbst}/aendern", await Text(await _browser.GetAsync($"/meldung/{selbst}")), StringComparison.Ordinal);

        // Dringlichkeit bei jeder Meldung, der Kunde nur bei selbst notierten.
        var seite = await Text(await _browser.GetAsync($"/meldung/{vomKunden}/aendern"));
        Assert.DoesNotContain("name=\"wo\"", seite, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, $"/meldung/{vomKunden}/aendern", $"/meldung/{vomKunden}/aendern", ("dringlichkeit", "Arbeitsunfaehig"), ("wo", "k2"))).StatusCode);
        var geaendert = Dienst<Meldungen>().Einzelheiten(vomKunden)!;
        Assert.Equal((Dringlichkeit.Arbeitsunfaehig, 1L), (geaendert.Meldung.Dringlichkeit, geaendert.KundeId));
        Assert.Equal(MeldungsStatus.Angekommen, (await platz.Auskunft(vomKunden)).Status); // Der Kunde fragt weiter unter seinem Schlüssel.

        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, $"/meldung/{selbst}/aendern", $"/meldung/{selbst}/aendern", ("dringlichkeit", "Stoert"), ("wo", "k2"))).StatusCode);
        var umgehaengt = Dienst<Meldungen>().Einzelheiten(selbst)!;
        Assert.Equal((Dringlichkeit.Stoert, 2L, "Zweite GmbH"), (umgehaengt.Meldung.Dringlichkeit, umgehaengt.KundeId, umgehaengt.Meldung.Kunde));
        // Die offene Zeit wandert mit, die abgerechnete bleibt, wo die Rechnung hinging.
        Assert.Equal([(2L, 30), (1L, 15)], Dienst<Zeiten>().ZurMeldung(selbst).OrderBy(z => z.Id).Select(z => (z.KundeId, z.Minuten)));
        Assert.Contains("gibt es nicht mehr", await Text(await Absenden(_browser, $"/meldung/{selbst}/aendern", $"/meldung/{selbst}/aendern", ("dringlichkeit", "Stoert"), ("wo", "k99"))), StringComparison.Ordinal);

        Assert.Contains("Einmalcode stimmt nicht", await Text(await Absenden(_browser, $"/meldung/{selbst}/aendern", $"/meldung/{selbst}/aendern?handler=Loeschen", ("code", "000000"))), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, $"/meldung/{selbst}/aendern", $"/meldung/{selbst}/aendern?handler=Loeschen", ("code", NeuerCode()))).StatusCode);
        Assert.Null(Dienst<Meldungen>().Einzelheiten(selbst));
        Assert.NotNull(Dienst<Meldungen>().Einzelheiten(vomKunden));
        Assert.Equal(45, Dienst<Zeiten>().Monat(new DateOnly(2027, 1, 1)).Sum(z => z.Minuten)); // Die Zeiten bleiben.
        Assert.Equal(HttpStatusCode.NotFound, (await _browser.GetAsync($"/meldung/{selbst}/aendern")).StatusCode);
    }

    [Fact]
    public async Task EinZeiteintragLaesstSichEinemAnderenKundenUndBetreuerZuordnen() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        _dienst.Kundencodes.KundeAnlegen("Zweite GmbH");
        Dienst<Anmeldung>().Anlegen("Anna");
        Dienst<Zeiten>().Eintragen(1, null, new DateOnly(2027, 1, 11), 30, "Server", betreuer: 1);
        var stand = Dienst<Zeiten>().Seit(0).Stand;
        await Angemeldet();

        (string, string)[] felder = [("tag", "2027-01-11"), ("minuten", "45"), ("wofuer", "Server"), ("beginn", ""), ("zurueck", "/zeiten")];
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, "/zeit/1", "/zeit/1", [.. felder, ("kunde", "2"), ("wer", "2")])).StatusCode);
        var z = Dienst<Zeiten>().Eintrag(1)!;
        Assert.Equal((2L, "Zweite GmbH", 2L, "Anna", 45), (z.KundeId, z.Kunde, z.BetreuerId, z.Betreuer, z.Minuten));
        Assert.True(Dienst<Zeiten>().Seit(stand).Zeiten.Count == 1, "Ein angebundenes Programm erfährt von der Änderung.");

        Assert.Contains("gibt es nicht mehr", await Text(await Absenden(_browser, "/zeit/1", "/zeit/1", [.. felder, ("kunde", "99"), ("wer", "")])), StringComparison.Ordinal);
        // Ohne die neuen Felder bleibt alles beim Alten, etwa bei einem Formular von früher.
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, "/zeit/1", "/zeit/1", felder)).StatusCode);
        Assert.Equal((2L, 2L), (Dienst<Zeiten>().Eintrag(1)!.KundeId, Dienst<Zeiten>().Eintrag(1)!.BetreuerId));
    }

    [Fact]
    public async Task EinPcLaesstSichMitSeinenMeldungenZumRichtigenKundenHaengen() {
        var code = _dienst.Kundencodes.KundeAnlegen("Falscher Kunde");
        _dienst.Kundencodes.KundeAnlegen("Richtiger Kunde");
        var schluessel = _dienst.Geraete.Anmelden(code, "PC-07").Schluessel;
        var platz = _dienst.MitSchluessel(Dienst<Arbeitsplaetze>().RegistrierenAmGeraet(schluessel, "PC-07", "anna").Schluessel);
        var m = _dienst.Meldung();
        (await platz.Melden(m)).EnsureSuccessStatusCode();
        Dienst<Zeiten>().Eintragen(1, m.Id, new DateOnly(2027, 1, 11), 20, null);
        var ohne = await _dienst.Arbeitsplatz(code, "PC-ALT");
        using var empfaenger = _dienst.Empfaenger();
        var stand = (await empfaenger.Liste()).Stand;
        await Angemeldet();

        Assert.Contains("Gehört zu einem anderen Kunden", await Text(await _browser.GetAsync("/kunden/1/einstellungen")), StringComparison.Ordinal);
        Assert.Contains("gibt es nicht mehr", await Text(await Absenden(_browser, "/kunden/1/einstellungen", "/kunden/1/einstellungen?handler=PcUmhaengen", ("pc", "1"), ("ziel", "99"))), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, "/kunden/1/einstellungen", "/kunden/1/einstellungen?handler=PcUmhaengen", ("pc", "1"), ("ziel", "2"))).StatusCode);

        Assert.Equal(2, Dienst<Geraete>().Lesen(1)!.KundeId);
        Assert.Equal("Richtiger Kunde", Dienst<Meldungen>().Einzelheiten(m.Id)!.Meldung.Kunde);
        Assert.Equal(2, Dienst<Zeiten>().ZurMeldung(m.Id).Single().KundeId);
        Assert.Equal("Richtiger Kunde", Assert.Single((await empfaenger.Liste(stand)).Meldungen).Kunde); // Der Empfänger erfährt es.
        Assert.Equal(MeldungsStatus.Angekommen, (await platz.Auskunft(m.Id)).Status); // GetHelp bleibt angemeldet.

        // Der früher ohne PC-Zugang angemeldete Benutzer bleibt, bis er eigens umgehängt wird.
        Assert.Equal("PC-ALT", Assert.Single(_dienst.Kunden.Computer(1)).Rechner);
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, "/kunden/1/einstellungen", "/kunden/1/einstellungen?handler=Umhaengen", ("platz", "2"), ("ziel", "2"))).StatusCode);
        Assert.Empty(_dienst.Kunden.Computer(1));
        Assert.Equal(2, _dienst.Kunden.Computer(2).Count);
        (await ohne.Melden(_dienst.Meldung())).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task ProjektUndVerknuepfungStehenInDenEinstellungenDesKunden() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        _dienst.Kunden.VonAussenSpeichern(1, new Stammdaten("Muster", null, null, null, null, null), "wd-17", null);
        await Angemeldet();
        Assert.Contains("Kennung <b>wd-17</b>", await _browser.GetStringAsync("/kunden/1/einstellungen"), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, "/kunden/1/einstellungen", "/kunden/1/einstellungen?handler=Projekt", ("projekt", " P-2027-04 "))).StatusCode);
        Assert.Equal("P-2027-04", _dienst.Kunden.Lesen(1)!.Projekt);
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, "/kunden/1/einstellungen", "/kunden/1/einstellungen?handler=Loesen")).StatusCode);
        Assert.Null(_dienst.Kunden.Lesen(1)!.FremdId);
        Assert.Contains("mit keinem anderen Programm verknüpft", await Text(await _browser.GetAsync("/kunden/1/einstellungen")), StringComparison.Ordinal);
    }
}
