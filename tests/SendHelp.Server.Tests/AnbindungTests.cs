using System.Net;
using System.Net.Http.Json;
using SendHelp.Server.Vertrag;
using Microsoft.Extensions.DependencyInjection;

namespace SendHelp.Server.Tests;

/// <summary>Die Schnittstelle für fremde Programme wie das Plugin in workDiary.</summary>
public sealed class AnbindungTests : Webtest {
    private const string Weg = "/api/v1/anbindung";

    private T Dienst<T>() where T : notnull => _dienst.Services.GetRequiredService<T>();

    private HttpClient Plugin(string name = "workDiary") => _dienst.MitSchluessel(Dienst<Anbindungen>().Anlegen(name));

    private static Task<AnbindungZeiten> Zeiten(HttpClient plugin, long seit = 0) => plugin.GetAsync($"{Weg}/zeiten?seit={seit}").Lesen<AnbindungZeiten>();

    [Fact]
    public async Task NurEinGueltigerSchluesselKommtHinein() {
        var (platz, _) = await Meldung();
        using var empfaenger = _dienst.Empfaenger();
        using var plugin = Plugin();
        Assert.Equal(HttpStatusCode.OK, (await plugin.GetAsync($"{Weg}/zeiten")).StatusCode);
        // Die Schlüssel der Kunden und der Empfänger gelten hier nicht, und der des Plugins nirgends sonst.
        foreach (var fremd in new[] { platz, empfaenger, _dienst.MitSchluessel("falsch"), _dienst.CreateClient() }) {
            Assert.Equal(HttpStatusCode.Unauthorized, (await fremd.GetAsync($"{Weg}/kunden")).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await plugin.GetAsync("/api/v1/betreuer/meldungen")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await plugin.GetAsync("/api/v1/info")).StatusCode);

        var id = Dienst<Anbindungen>().Liste().Single().Id;
        Dienst<Anbindungen>().Sperren(id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await plugin.GetAsync($"{Weg}/zeiten")).StatusCode);
        Dienst<Anbindungen>().Sperren(id, false);
        Assert.Equal(HttpStatusCode.OK, (await plugin.GetAsync($"{Weg}/zeiten")).StatusCode);
        Dienst<Anbindungen>().Loeschen(id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await plugin.GetAsync($"{Weg}/zeiten")).StatusCode);
    }

    [Fact]
    public async Task ZeitenKommenMitJederAenderungWiederUndGeloeschteAlsGeloescht() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        Dienst<Anmeldung>().MailSetzen(1, "daniel@example.org");
        Dienst<Kunden>().ProjektSetzen(1, "P-0042");
        var zeiten = Dienst<Zeiten>();
        zeiten.Eintragen(1, null, new(2027, 1, 7), 30, "Drucker", new TimeOnly(8, 0), 1);
        zeiten.Eintragen(1, null, new(2027, 1, 8), 45, null);
        using var plugin = Plugin();

        var alles = await Zeiten(plugin);
        Assert.Equal((2, false, 2), (alles.Zeiten.Count, alles.Weitere, (int)alles.Stand));
        var erste = alles.Zeiten[0];
        Assert.Equal((1L, "Muster", "P-0042", 1L, "Daniel", "daniel@example.org", new DateOnly(2027, 1, 7), "08:00", 30, "Drucker"),
            (erste.KundeId, erste.Kunde, erste.Projekt, erste.BetreuerId, erste.Betreuer, erste.BetreuerMail, erste.Tag, erste.Beginn, erste.Minuten, erste.Wofuer));
        Assert.Equal((null, null, null), (alles.Zeiten[1].BetreuerId, alles.Zeiten[1].Beginn, alles.Zeiten[1].UebernommenUm));
        Assert.Empty((await Zeiten(plugin, alles.Stand)).Zeiten);

        // Übernehmen sperrt nichts und zählt nicht als Änderung.
        var antwort = await plugin.PostAsJsonAsync($"{Weg}/zeiten/uebernommen", new AnbindungUebernommen([erste.Kennung, erste.Kennung, "gibtesnicht"])).Lesen<AnbindungUebernommenAntwort>();
        Assert.Equal(1, antwort.Uebernommen);
        Assert.Empty((await Zeiten(plugin, alles.Stand)).Zeiten);
        Assert.NotNull(zeiten.Eintrag(1)!.UebernommenUm);
        Assert.Equal(HttpStatusCode.BadRequest, (await plugin.PostAsJsonAsync($"{Weg}/zeiten/uebernommen", new AnbindungUebernommen([]))).StatusCode);

        Assert.True(zeiten.Aendern(1, new(2027, 1, 7), 40, "Drucker und Scanner", new TimeOnly(8, 0)));
        zeiten.Abrechnen([2], _dienst.Uhr.Jetzt.UtcDateTime);
        var geaendert = await Zeiten(plugin, alles.Stand);
        Assert.Equal([(erste.Kennung, 40), (alles.Zeiten[1].Kennung, 45)], geaendert.Zeiten.Select(z => (z.Kennung, z.Minuten)));
        Assert.NotNull(geaendert.Zeiten[0].UebernommenUm);
        Assert.NotNull(geaendert.Zeiten[1].AbgerechnetUm);

        Assert.False(zeiten.Loeschen(2)); // Abgerechnetes bleibt, also auch kein Hinweis auf eine Löschung.
        Assert.True(zeiten.Loeschen(1));
        var danach = await Zeiten(plugin, geaendert.Stand);
        var weg = Assert.Single(danach.Zeiten);
        Assert.Equal((erste.Kennung, true, null, 0), (weg.Kennung, weg.Geloescht, weg.Kunde, weg.Minuten));
        Assert.Equal(2, (await Zeiten(plugin)).Zeiten.Count); // Von vorn: die eine Zeit und der Hinweis auf die gelöschte.
    }

    [Fact]
    public async Task VieleZeitenKommenInSeitenOhneLuecke() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        var zeiten = Dienst<Zeiten>();
        for (var i = 0; i < 7; i++) {
            zeiten.Eintragen(1, null, new(2027, 1, 7), 10 + i, null);
        }
        zeiten.Abrechnen([1, 2, 3, 4, 5, 6, 7], _dienst.Uhr.Jetzt.UtcDateTime); // Alle auf einmal geändert: Jede bekommt trotzdem ihren eigenen Stand.
        var (stand, gesehen) = (0L, new List<int>());
        for (var runde = 0; runde < 5; runde++) {
            var seite = zeiten.Seit(stand, 3);
            gesehen.AddRange(seite.Zeiten.Select(z => z.Minuten));
            stand = seite.Stand;
            if (!seite.Weitere) {
                break;
            }
        }
        Assert.Equal([10, 11, 12, 13, 14, 15, 16], gesehen);
        Assert.Empty(zeiten.Seit(stand, 3).Zeiten);
    }

    [Fact]
    public async Task DasAndereProgrammFuehrtDieStammdaten() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        Dienst<Kunden>().StammdatenSpeichern(1, new Stammdaten("Muster", "Frau Alt", "0331 1", null, null, "Schlüssel liegt beim Nachbarn"));
        using var plugin = Plugin();
        var vorher = Assert.Single(await plugin.GetAsync($"{Weg}/kunden").Lesen<List<AnbindungKunde>>());
        Assert.Equal((1L, "Muster", null, "Frau Alt"), (vorher.Id, vorher.Name, vorher.FremdId, vorher.Ansprechpartner));

        var eingabe = new AnbindungKundeEingabe("Muster GmbH", "wd-17", "Frau Neu", null, "info@example.org", "Weg 1\n14467 Potsdam", "P-0042");
        var danach = await plugin.PutAsJsonAsync($"{Weg}/kunden/1", eingabe).Lesen<AnbindungKunde>();
        Assert.Equal(new AnbindungKunde(1, "Muster GmbH", "wd-17", "Frau Neu", null, "info@example.org", "Weg 1\n14467 Potsdam", "P-0042"), danach with { Personen = [] });
        Assert.Same(danach.Personen, danach.Personen);
        Assert.Equal("Schlüssel liegt beim Nachbarn", Dienst<Kunden>().Lesen(1)!.Notiz); // Die Notiz gehört SendHelp.

        var neu = await plugin.PostAsJsonAsync($"{Weg}/kunden", eingabe with { Name = "Zweiter", FremdId = "wd-18" });
        Assert.Equal(HttpStatusCode.Created, neu.StatusCode);
        Assert.Equal((2L, "wd-18"), ((await neu.Content.ReadFromJsonAsync<AnbindungKunde>())!.Id, Dienst<Kunden>().Lesen(2)!.FremdId));
        Assert.NotNull(_dienst.Kundencodes.Anlegen("Zweiter")); // Einen Kundencode bekommt er wie jeder andere.

        Assert.Equal(HttpStatusCode.Conflict, (await plugin.PostAsJsonAsync($"{Weg}/kunden", eingabe with { Name = "Zweiter", FremdId = "wd-19" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await plugin.PostAsJsonAsync($"{Weg}/kunden", eingabe with { Name = "Dritter" })).StatusCode); // wd-17 ist vergeben.
        Assert.Equal(HttpStatusCode.Conflict, (await plugin.PutAsJsonAsync($"{Weg}/kunden/2", eingabe with { Name = "Zweiter" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await plugin.PostAsJsonAsync($"{Weg}/kunden", eingabe with { Name = "Vierter", FremdId = "wd-20", Mail = "quatsch" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await plugin.PutAsJsonAsync($"{Weg}/kunden/2", eingabe with { Name = " ", FremdId = "wd-18" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await plugin.PutAsJsonAsync($"{Weg}/kunden/99", eingabe with { FremdId = "wd-99" })).StatusCode);
        Assert.Equal(["Muster GmbH", "Zweiter"], Dienst<Kunden>().Liste().Select(k => k.Name)); // Nichts halb Angelegtes bleibt stehen.

        await Angemeldet();
        Assert.Contains("führt ein angebundenes Programm (Kennung wd-17)", WebUtility.HtmlDecode(await _browser.GetStringAsync("/kunden/1?reiter=kontakte")), StringComparison.Ordinal);
        Assert.Equal(new AnbindungBetreuer(1, "Daniel", null), Assert.Single(await plugin.GetAsync($"{Weg}/betreuer").Lesen<List<AnbindungBetreuer>>()));
    }

    [Fact]
    public async Task DieAnsprechpartnerKommenVomAnderenProgrammUndBehaltenIhreAufgabe() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        var kunden = Dienst<Kunden>();
        Assert.Null(kunden.PersonSpeichern(1, null, "Herr Alt", "Buchhaltung", "0331 1", null));
        Assert.Null(kunden.PersonSpeichern(1, null, "Frau Bleibt", "Technik", null, null));
        using var plugin = Plugin();
        var eingabe = new AnbindungKundeEingabe("Muster", "wd-17", null, null, null, null, null);

        // Ohne die Liste bleiben die Ansprechpartner, wie sie sind.
        var unberuehrt = await plugin.PutAsJsonAsync($"{Weg}/kunden/1", eingabe).Lesen<AnbindungKunde>();
        Assert.Equal(["Frau Bleibt", "Herr Alt"], unberuehrt.Personen.Select(p => p.Name));

        var ersetzt = await plugin.PutAsJsonAsync($"{Weg}/kunden/1", eingabe with {
            Personen = [new("frau bleibt", null, " 0331 2 ", "technik@example.org"), new("Herr Neu", "Einkauf", null, null)],
        }).Lesen<AnbindungKunde>();
        Assert.Equal([new AnbindungPerson("frau bleibt", "Technik", "0331 2", "technik@example.org"), new AnbindungPerson("Herr Neu", "Einkauf", null, null)], ersetzt.Personen);
        Assert.Equal(ersetzt.Personen, Assert.Single(await plugin.GetAsync($"{Weg}/kunden").Lesen<List<AnbindungKunde>>()).Personen);

        // Eine fehlerhafte Liste ändert nichts, auch nicht die Stammdaten.
        foreach (var falsch in new AnbindungPerson[] { new(" ", null, null, null), new("Herr X", null, null, "quatsch"), new("Herr X", new string('x', 101), null, null) }) {
            Assert.Equal(HttpStatusCode.BadRequest, (await plugin.PutAsJsonAsync($"{Weg}/kunden/1", eingabe with { Name = "Anders", Personen = [falsch] })).StatusCode);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await plugin.PutAsJsonAsync($"{Weg}/kunden/1", eingabe with { Personen = [.. Enumerable.Range(0, 31).Select(i => new AnbindungPerson($"Person {i}", null, null, null))] })).StatusCode);
        Assert.Equal(("Muster", 2), (kunden.Lesen(1)!.Name, kunden.Personen(1).Count));

        Assert.Empty((await plugin.PutAsJsonAsync($"{Weg}/kunden/1", eingabe with { Personen = [] }).Lesen<AnbindungKunde>()).Personen);
        var neu = await plugin.PostAsJsonAsync($"{Weg}/kunden", eingabe with { Name = "Zweiter", FremdId = "wd-18", Personen = [new("Frau Erste", null, null, null)] }).Lesen<AnbindungKunde>();
        Assert.Equal("Frau Erste", Assert.Single(neu.Personen).Name);
    }

    [Fact]
    public async Task VonMeldungenGibtEsNurVerweise() {
        const string geheim = "UNVERWECHSELBARER-MELDUNGSTEXT";
        var (_, id) = await Meldung(geheim, """{"gruppen":[{"schluessel":"geraet","titel":"Gerät","werte":[{"name":"Name","wert":"GEHEIMGERAET"}]}]}""");
        var selbst = Dienst<Meldungen>().SelbstAnlegen(1, null, Herkunft.Telefon, Dringlichkeit.Frage, geheim, null, 1)!.Value;
        Dienst<Meldungen>().NotizSetzen(id, geheim);
        using var plugin = Plugin();

        var roh = await plugin.GetStringAsync($"{Weg}/meldungen");
        Assert.DoesNotContain("GEHEIM", roh, StringComparison.Ordinal);
        Assert.DoesNotContain(geheim, roh, StringComparison.Ordinal);
        var alle = await plugin.GetAsync($"{Weg}/meldungen").Lesen<AnbindungMeldungen>();
        Assert.Equal([(id, false, MeldungsStatus.Angekommen), (selbst, true, MeldungsStatus.Gesehen)], alle.Meldungen.Select(m => (m.Id, m.SelbstNotiert, m.Status!.Value)));
        Assert.Equal((1L, "Muster & Söhne", Dringlichkeit.Stoert, $"/meldung/{id}"), (alle.Meldungen[0].KundeId, alle.Meldungen[0].Kunde, alle.Meldungen[0].Dringlichkeit, alle.Meldungen[0].Adresse));

        Dienst<Meldungen>().StatusSetzen(id, MeldungsStatus.Erledigt, null, null, Vertrag.Weg.Pc, 1);
        var danach = await plugin.GetAsync($"{Weg}/meldungen?seit={alle.Stand}").Lesen<AnbindungMeldungen>();
        Assert.Equal((id, MeldungsStatus.Erledigt), (Assert.Single(danach.Meldungen).Id, danach.Meldungen[0].Status));

        _dienst.Zugangsloeschung.KundeLoeschen("Muster & Söhne");
        var weg = await plugin.GetAsync($"{Weg}/meldungen?seit={danach.Stand}").Lesen<AnbindungMeldungen>();
        Assert.Equal([id, selbst], weg.Meldungen.Select(m => m.Id).Order().Intersect([id, selbst]).OrderBy(g => g == id ? 0 : 1));
        Assert.All(weg.Meldungen, m => Assert.True(m is { Geloescht: true, Kunde: null, Status: null }));
    }

    private static Task<AnbindungTermine> Termine(HttpClient plugin, long seit = 0) => plugin.GetAsync($"{Weg}/termine?seit={seit}").Lesen<AnbindungTermine>();

    [Fact]
    public async Task EigeneTermineKommenMitJederAenderungAuchAusReihen() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        Dienst<Anmeldung>().MailSetzen(1, "daniel@example.org");
        var (termine, serien) = (Dienst<Termine>(), Dienst<Serien>());
        var um = _dienst.Uhr.Jetzt.UtcDateTime.AddDays(1);
        var einzeln = termine.Speichern(null, 1, null, um, 60, Terminart.VorOrt, "Server", "Schlüssel mitnehmen", 1)!.Value;
        using var plugin = Plugin();

        var erster = Assert.Single((await Termine(plugin)).Termine);
        Assert.Equal((1L, "Muster", 1L, "Daniel", "daniel@example.org", um, 60, Terminart.VorOrt, "Server", "Schlüssel mitnehmen", false, false, $"/termin/{einzeln}"),
            (erster.KundeId, erster.Kunde, erster.BetreuerId, erster.Betreuer, erster.BetreuerMail, erster.Beginn, erster.Minuten, erster.Art, erster.Titel, erster.Notiz,
                erster.Erledigt, erster.Wiederkehrend, erster.Adresse));
        Assert.Contains("\"art\":\"vorOrt\"", await plugin.GetStringAsync($"{Weg}/termine"), StringComparison.Ordinal);

        // Eine Reihe trägt gut ein Jahr im Voraus ein. Jeder Termin kommt einzeln und mit eigenem Stand.
        serien.Beginnen(einzeln, Takt.Monat, true, null);
        var reihe = await Termine(plugin, erster.Stand);
        Assert.True(reihe.Termine.Count >= 13, $"{reihe.Termine.Count}");
        Assert.Equal(reihe.Termine.Count, reihe.Termine.Select(t => t.Stand).Distinct().Count());
        Assert.All(reihe.Termine, t => Assert.True(t is { Wiederkehrend: true, BetreuerId: 1, Titel: "Server", Kennung.Length: 16 }));
        Assert.Equal(erster.Kennung, reihe.Termine.Single(t => t.Beginn == um).Kennung); // Der erste bleibt derselbe.

        termine.Erledigen(einzeln);
        var abgehakt = Assert.Single((await Termine(plugin, reihe.Stand)).Termine);
        Assert.True(abgehakt.Erledigt && abgehakt.Kennung == erster.Kennung);

        // Alle folgenden absagen: Jeder kommt als gelöscht, der abgehakte bleibt.
        var folgender = termine.DerReihe(Dienst<Termine>().Lesen(einzeln)!.SerieId!.Value)[0];
        serien.AbHierAbsagen(folgender.Id);
        var abgesagt = await Termine(plugin, abgehakt.Stand);
        Assert.Equal(reihe.Termine.Count - 1, abgesagt.Termine.Count);
        Assert.All(abgesagt.Termine, t => Assert.True(t is { Geloescht: true, Kunde: null, Beginn: null }));
        Assert.DoesNotContain(erster.Kennung, abgesagt.Termine.Select(t => t.Kennung));
    }

    [Fact]
    public async Task WasNachSeinerFristVerschwindetKommtNichtAlsGeloescht() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        _dienst.Kundencodes.KundeAnlegen("Geht");
        var termine = Dienst<Termine>();
        var um = _dienst.Uhr.Jetzt.UtcDateTime.AddDays(1);
        termine.Speichern(null, 1, null, um, 60, Terminart.VorOrt, "Alt", null);
        termine.Speichern(null, 2, null, um.AddDays(500), 60, Terminart.Telefon, "Beim Kunden, der geht", null);
        var stand = termine.Seit(0, null).Stand;
        _dienst.Uhr.Jetzt += TimeSpan.FromDays(400);
        Assert.Equal(1, Dienst<IEnumerable<Microsoft.Extensions.Hosting.IHostedService>>().OfType<Loeschung>().Single().Loeschen().Termine);
        Assert.Empty(termine.Seit(stand, null).Termine); // Ein angebundenes Programm darf seine Fassung behalten.

        _dienst.Zugangsloeschung.KundeLoeschen("Geht"); // Ein Kunde, der geht, nimmt seine Termine dagegen überall mit.
        Assert.True(Assert.Single(termine.Seit(stand, null).Termine).Geloescht);
    }

    [Fact]
    public async Task TermineAusDemAnderenProgrammStehenInDerWocheUndWarnenVorUeberschneidungen() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        Dienst<Anmeldung>().Anlegen("Anna");
        using var plugin = Plugin();
        using var zweites = Plugin("Zweites");
        var um = new DateTimeOffset(2027, 1, 12, 9, 0, 0, TimeSpan.Zero); // Dienstag, 10 Uhr in Berlin.
        var einsatz = new AnbindungFremdtermin(1, 1, um, 120, "Umzug Büro", "https://workdiary.example.org/einsatz/7");

        var gespeichert = await plugin.PutAsJsonAsync($"{Weg}/fremdtermine/wd-7", einsatz).Lesen<AnbindungFremdtermin>();
        Assert.Equal(einsatz with { FremdId = "wd-7" }, gespeichert);
        await plugin.PutAsJsonAsync($"{Weg}/fremdtermine/wd-7", einsatz with { Minuten = 90 }).Lesen<AnbindungFremdtermin>(); // Dieselbe Kennung ersetzt.
        await plugin.PutAsJsonAsync($"{Weg}/fremdtermine/wd-8", einsatz with { BetreuerId = 2, KundeId = null, Titel = "Schulung", Adresse = null }).Lesen<AnbindungFremdtermin>();
        Assert.Equal([("wd-7", 90), ("wd-8", 120)], (await plugin.GetAsync($"{Weg}/fremdtermine").Lesen<List<AnbindungFremdtermin>>()).Select(t => (t.FremdId!, t.Minuten)));
        Assert.Empty(await zweites.GetAsync($"{Weg}/fremdtermine").Lesen<List<AnbindungFremdtermin>>()); // Jede Anbindung sieht nur ihre.
        Assert.Equal(HttpStatusCode.NotFound, (await zweites.DeleteAsync($"{Weg}/fremdtermine/wd-7")).StatusCode);

        foreach (var falsch in new[] { einsatz with { BetreuerId = 99 }, einsatz with { KundeId = 99 }, einsatz with { Minuten = 0 }, einsatz with { Beginn = null },
                     einsatz with { Adresse = "javascript:alert(1)" }, einsatz with { Titel = new string('x', 201) } }) {
            Assert.Equal(HttpStatusCode.BadRequest, (await plugin.PutAsJsonAsync($"{Weg}/fremdtermine/wd-9", falsch)).StatusCode);
        }

        await Angemeldet();
        var woche = WebUtility.HtmlDecode(await _browser.GetStringAsync("/termine?woche=2027-01-11"));
        Assert.Contains("href=\"https://workdiary.example.org/einsatz/7\"", woche, StringComparison.Ordinal);
        Assert.Contains("Umzug Büro", woche, StringComparison.Ordinal);
        Assert.Contains("Aus workDiary, Anna", woche, StringComparison.Ordinal); // Bei fremden steht, wessen Termin es ist.
        // Heute ist Montag. Am Dienstag steht der Einsatz im eigenen Tag auf der Startseite.
        Assert.DoesNotContain("Umzug Büro", WebUtility.HtmlDecode(await _browser.GetStringAsync("/")), StringComparison.Ordinal);
        _dienst.Uhr.Jetzt += TimeSpan.FromDays(1);
        await Angemeldet(); // Die Sitzung von gestern ist abgelaufen.
        var start = WebUtility.HtmlDecode(await _browser.GetStringAsync("/"));
        Assert.Contains("Umzug Büro", start, StringComparison.Ordinal);
        Assert.DoesNotContain("Schulung", start, StringComparison.Ordinal); // Annas Termin gehört nicht in Daniels Tag.
        _dienst.Uhr.Jetzt -= TimeSpan.FromDays(1);

        // Ein eigener Termin zur selben Zeit: Daniel wird gewarnt, für Anna um 13 Uhr nicht.
        (string, string)[] Felder(string beginn, string wer) => [("kunde", "1"), ("beginn", beginn), ("minuten", "60"), ("art", "VorOrt"), ("betreuer", wer)];
        var gewarnt = WebUtility.HtmlDecode(await (await Absenden(_browser, "/termin", "/termin", Felder("2027-01-12T10:30", "1"))).Content.ReadAsStringAsync());
        Assert.Contains("In workDiary liegt um diese Zeit schon", gewarnt, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, "/termin", "/termin", Felder("2027-01-12T13:00", "2"))).StatusCode);
        var eigener = Assert.Single(Dienst<Termine>().Zwischen(um.UtcDateTime, um.UtcDateTime.AddDays(1)));
        Assert.Equal("Anna", eigener.Betreuer);
        Assert.Empty(Dienst<Termine>().Anstehend(um.UtcDateTime.AddDays(1), 1)); // Daniel wird an Annas Termin nicht erinnert.
        Assert.Single(Dienst<Termine>().Anstehend(um.UtcDateTime.AddDays(1), 2));

        Assert.Equal(HttpStatusCode.NoContent, (await plugin.DeleteAsync($"{Weg}/fremdtermine/wd-7")).StatusCode);
        Dienst<Anbindungen>().Loeschen(1); // Mit der Anbindung verschwindet, was sie gebracht hat.
        Assert.Empty(Dienst<Fremdtermine>().Zwischen(um.UtcDateTime.AddDays(-7), um.UtcDateTime.AddDays(7)));
    }

    [Fact]
    public async Task AufDemServerLegtEinBefehlDieAnbindungAn() {
        using var ausgabe = new StringWriter();
        Assert.Equal(0, Verwaltung.Ausfuehren(["anbindung-anlegen", "workDiary"], _dienst.Services, ausgabe));
        using var plugin = _dienst.MitSchluessel(System.Text.RegularExpressions.Regex.Match(ausgabe.ToString(), "[0-9a-f]{64}").Value);
        Assert.Equal(HttpStatusCode.OK, (await plugin.GetAsync($"{Weg}/zeiten")).StatusCode);
        Assert.Equal(1, Verwaltung.Ausfuehren(["anbindung-anlegen", "workDiary"], _dienst.Services, ausgabe)); // Den Namen gibt es schon.
    }

    [Fact]
    public async Task AnbindungenEntstehenInDerVerwaltungNurMitEinmalcode() {
        await Angemeldet();
        _dienst.Uhr.Jetzt += TimeSpan.FromMinutes(1); // Der Code von der Anmeldung gilt nicht noch einmal.
        var ohne = WebUtility.HtmlDecode(await (await Absenden(_browser, "/anbindungen", "/anbindungen?handler=Anbindung", ("name", "workDiary"), ("code", "000000"))).Content.ReadAsStringAsync());
        Assert.Contains("Einmalcode stimmt nicht", ohne, StringComparison.Ordinal);
        Assert.Empty(Dienst<Anbindungen>().Liste());

        var seite = WebUtility.HtmlDecode(await (await Absenden(_browser, "/anbindungen", "/anbindungen?handler=Anbindung", ("name", "workDiary"), ("code", Code()))).Content.ReadAsStringAsync());
        var schluessel = System.Text.RegularExpressions.Regex.Match(seite, "[0-9a-f]{64}").Value;
        using var plugin = _dienst.MitSchluessel(schluessel);
        Assert.Equal(HttpStatusCode.OK, (await plugin.GetAsync($"{Weg}/zeiten")).StatusCode);
        Assert.Contains("Zuletzt abgeholt", WebUtility.HtmlDecode(await _browser.GetStringAsync("/anbindungen")), StringComparison.Ordinal);

        await Absenden(_browser, "/anbindungen", "/anbindungen?handler=AnbindungSperren", ("id", "1"), ("sperren", "true"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await plugin.GetAsync($"{Weg}/zeiten")).StatusCode);
        _dienst.Uhr.Jetzt += TimeSpan.FromMinutes(1);
        await Absenden(_browser, "/loeschen/anbindung/1", "/loeschen/anbindung/1", ("name", "workDiary"), ("code", Code()));
        Assert.Empty(Dienst<Anbindungen>().Liste());
    }
}
