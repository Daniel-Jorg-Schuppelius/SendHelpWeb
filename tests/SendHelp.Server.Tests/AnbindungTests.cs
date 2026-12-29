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
        Assert.Equal(new AnbindungKunde(1, "Muster GmbH", "wd-17", "Frau Neu", null, "info@example.org", "Weg 1\n14467 Potsdam", "P-0042"), danach);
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

    [Fact]
    public async Task AnbindungenEntstehenInDerVerwaltungNurMitEinmalcode() {
        await Angemeldet();
        _dienst.Uhr.Jetzt += TimeSpan.FromMinutes(1); // Der Code von der Anmeldung gilt nicht noch einmal.
        var ohne = WebUtility.HtmlDecode(await (await Absenden(_browser, "/verwaltung", "/verwaltung?handler=Anbindung", ("name", "workDiary"), ("code", "000000"))).Content.ReadAsStringAsync());
        Assert.Contains("Einmalcode stimmt nicht", ohne, StringComparison.Ordinal);
        Assert.Empty(Dienst<Anbindungen>().Liste());

        var seite = WebUtility.HtmlDecode(await (await Absenden(_browser, "/verwaltung", "/verwaltung?handler=Anbindung", ("name", "workDiary"), ("code", Code()))).Content.ReadAsStringAsync());
        var schluessel = System.Text.RegularExpressions.Regex.Match(seite, "[0-9a-f]{64}").Value;
        using var plugin = _dienst.MitSchluessel(schluessel);
        Assert.Equal(HttpStatusCode.OK, (await plugin.GetAsync($"{Weg}/zeiten")).StatusCode);
        Assert.Contains("Zuletzt abgeholt", WebUtility.HtmlDecode(await _browser.GetStringAsync("/verwaltung")), StringComparison.Ordinal);

        await Absenden(_browser, "/verwaltung", "/verwaltung?handler=AnbindungSperren", ("id", "1"), ("sperren", "true"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await plugin.GetAsync($"{Weg}/zeiten")).StatusCode);
        _dienst.Uhr.Jetzt += TimeSpan.FromMinutes(1);
        await Absenden(_browser, "/loeschen/anbindung/1", "/loeschen/anbindung/1", ("name", "workDiary"), ("code", Code()));
        Assert.Empty(Dienst<Anbindungen>().Liste());
    }
}
