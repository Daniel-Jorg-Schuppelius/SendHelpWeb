using System.Net;
using System.Net.Http.Json;
using SendHelp.Server.Vertrag;
using Microsoft.Extensions.DependencyInjection;

namespace SendHelp.Server.Tests;

/// <summary>Rückfragen vom Leitstand bis zum Kunden und zurück.</summary>
public sealed class RueckfragenTests : Webtest {
    private Meldungen Meldungen => _dienst.Services.GetRequiredService<Meldungen>();

    private async Task<string> Text(string seite) => WebUtility.HtmlDecode(await _browser.GetStringAsync(seite));

    private Task<HttpResponseMessage> Fragen(Guid id, string text, Guid? kennung = null) =>
        Absenden(_browser, $"/meldung/{id}", $"/meldung/{id}?handler=Rueckfrage", ("text", text), ("kennung", (kennung ?? Guid.NewGuid()).ToString()));

    private static Task<HttpResponseMessage> Antworten(HttpClient platz, Guid id, string? text, Guid? kennung = null) =>
        platz.PostAsJsonAsync($"/api/v1/meldungen/{id}/nachrichten", new NeueNachricht(kennung ?? Guid.NewGuid(), text));

    private BetreuerMeldung Stand(Guid id) => Meldungen.Einzelheiten(id)!.Meldung;

    [Fact]
    public async Task FrageUndAntwortGehenHinUndHer() {
        var (platz, id) = await Meldung();
        await Angemeldet();
        Assert.Null((await platz.Auskunft(id)).Nachrichten);
        var vorher = await Text($"/meldung/{id}");
        Assert.Single(vorher.Split("Nachricht an den Kunden")[1..]); // Schon vor der ersten Nachricht da, und nur einmal.
        Assert.Equal($"/meldung/{id}", (await Fragen(id, "  Welcher <b>Drucker</b>? ")).Headers.Location!.OriginalString);

        // Wer nachfragt, hat gelesen: Es klingelt nicht weiter, und der Kunde weiß es auch.
        var auskunft = await platz.Auskunft(id);
        Assert.Equal((MeldungsStatus.Gesehen, Weg.Pc), (auskunft.Status, auskunft.BestaetigtPer));
        Assert.Equal(new Nachricht(1, _dienst.Uhr.Jetzt.UtcDateTime, false, "Welcher <b>Drucker</b>?"), Assert.Single(auskunft.Nachrichten!));
        Assert.Contains("Wartet auf Antwort des Kunden", await Text("/leitstand"), StringComparison.Ordinal);
        Assert.Contains("&lt;b&gt;Drucker", await _browser.GetStringAsync($"/meldung/{id}"), StringComparison.Ordinal);

        var danach = await Antworten(platz, id, "Der im Flur").Lesen<MeldungAuskunft>();
        Assert.Equal([(1, false), (2, true)], danach.Nachrichten!.Select(n => (n.Nr, n.VomKunden)));
        Assert.Equal("Der im Flur", Stand(id).Antwort);
        var seite = await Text("/leitstand");
        Assert.Contains("Neue Antwort", seite, StringComparison.Ordinal);
        Assert.Contains($"antwort{id:N}.2", seite, StringComparison.Ordinal); // Löst den Ton aus.
        Assert.Contains("(1) ", seite, StringComparison.Ordinal);

        await Absenden(_browser, $"/meldung/{id}", $"/meldung/{id}", ("status", "Gesehen"));
        Assert.Null(Stand(id).AntwortUm);
        Assert.DoesNotContain($"antwort{id:N}", await Text("/"), StringComparison.Ordinal);
        Assert.Contains("Der im Flur", await Text($"/meldung/{id}"), StringComparison.Ordinal);
        Assert.Contains("Muster & Söhne", Assert.Single(Meldungen.Liste(false, suche: "flur")).Meldung.Kunde, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AngekommenHeisstBeimClientGespeichert() {
        var (platz, id) = await Meldung();
        await Angemeldet();
        await Fragen(id, "Welcher Drucker?");
        await platz.Auskunft(id); // Ausgeliefert, aber noch nicht bestätigt. So verhält sich auch ein alter Client.
        Assert.Null(Assert.Single(Meldungen.Gespraech(id)).AngekommenUm);
        Assert.Contains("noch nicht beim Kunden", await Text($"/meldung/{id}"), StringComparison.Ordinal);
        Assert.DoesNotContain("vor Version 0.5", await Text($"/meldung/{id}"), StringComparison.Ordinal);
        _dienst.Uhr.Jetzt += TimeSpan.FromMinutes(2);
        Assert.Contains("vor Version 0.5", await Text($"/meldung/{id}"), StringComparison.Ordinal);

        var live = _dienst.Services.GetRequiredService<Live>();
        var marke = live.Marke();
        await platz.GetAsync($"/api/v1/meldungen/{id}?bekannt=1").Lesen<MeldungAuskunft>();
        Assert.NotNull(Assert.Single(Meldungen.Gespraech(id)).AngekommenUm);
        Assert.NotEqual(marke, live.Marke());
        marke = live.Marke();
        await platz.GetAsync($"/api/v1/meldungen/{id}?bekannt=1").Lesen<MeldungAuskunft>();
        Assert.Equal(marke, live.Marke()); // Danach schreibt die Abfrage nichts mehr.
    }

    [Fact]
    public async Task DoppeltGesendetesKommtEinmalAn() {
        var (platz, id) = await Meldung();
        await Angemeldet();
        var (frage, antwort) = (Guid.NewGuid(), Guid.NewGuid());
        await Fragen(id, "Welcher?", frage);
        await Fragen(id, "Welcher?", frage);
        await Antworten(platz, id, "Der im Flur", antwort).Lesen<MeldungAuskunft>();
        Assert.Equal(2, (await Antworten(platz, id, "Der im Flur", antwort).Lesen<MeldungAuskunft>()).Nachrichten!.Count);
        Meldungen.StatusSetzen(id, MeldungsStatus.Erledigt, null, null, Weg.Pc);
        // Auch wenn die Bestätigung erst nach dem Abschluss noch einmal gefragt wird.
        Assert.Equal(HttpStatusCode.OK, (await Antworten(platz, id, "Der im Flur", antwort)).StatusCode);
    }

    [Fact]
    public async Task KundeSchreibtNurAufRueckfrageUndNurInSeinerMeldung() {
        var (platz, id) = await Meldung();
        await Angemeldet();
        Assert.Equal(HttpStatusCode.Conflict, (await Antworten(platz, id, "Hallo")).StatusCode);
        await Fragen(id, "Welcher?");
        var fremder = await _dienst.Arbeitsplatz(_dienst.Kundencodes.KundeAnlegen("Anderer"));
        Assert.Equal(HttpStatusCode.NotFound, (await Antworten(fremder, id, "Hallo")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await fremder.GetAsync($"/api/v1/meldungen/{id}?bekannt=1")).StatusCode);
        Assert.Null(Assert.Single(Meldungen.Gespraech(id)).AngekommenUm);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Antworten(_dienst.CreateClient(), id, "Hallo")).StatusCode);
        foreach (var falsch in new[] { null, "", "  ", new string('x', Grenzen.Nachricht + 1) }) {
            Assert.Equal(HttpStatusCode.BadRequest, (await Antworten(platz, id, falsch)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await Antworten(platz, id, "Hallo", Guid.Empty)).StatusCode);
        Meldungen.StatusSetzen(id, MeldungsStatus.Erledigt, null, null, Weg.Pc);
        Assert.Equal(HttpStatusCode.Conflict, (await Antworten(platz, id, "Hallo")).StatusCode);
        Assert.Single(Meldungen.Gespraech(id));
    }

    [Fact]
    public async Task ZuVieleAntwortenWerdenGebremst() {
        var (platz, id) = await Meldung();
        Meldungen.Nachfragen(id, Guid.NewGuid(), "Welcher?");
        for (var i = 0; i < 40; i++) {
            Assert.Equal(HttpStatusCode.OK, (await Antworten(platz, id, $"Antwort {i}")).StatusCode);
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Antworten(platz, id, "Noch eine")).StatusCode);
        _dienst.Uhr.Jetzt += TimeSpan.FromMinutes(11);
        Assert.Equal(HttpStatusCode.OK, (await Antworten(platz, id, "Noch eine")).StatusCode);
        for (var i = 42; i < Meldungen.NachrichtenHoechstens; i++) {
            Meldungen.Nachfragen(id, Guid.NewGuid(), "Und?");
        }
        Assert.Throws<ApiFehler>(() => Meldungen.Nachfragen(id, Guid.NewGuid(), "Eine zu viel"));
    }

    [Fact]
    public async Task ZugesagterRueckrufBleibtBeiFrageUndGelesenerAntwort() {
        var (platz, id) = await Meldung();
        await Angemeldet();
        await Absenden(_browser, $"/meldung/{id}", $"/meldung/{id}", ("wann", "15"));
        await Fragen(id, "Unter welcher Nummer?");
        await Antworten(platz, id, "0331 1").Lesen<MeldungAuskunft>();
        var empfaenger = _dienst.Empfaenger();
        Assert.Equal("0331 1", Assert.Single((await empfaenger.Liste()).Meldungen).Antwort);
        var danach = await empfaenger.Setzen(id, MeldungsStatus.Gesehen).Lesen<BetreuerMeldung>();
        Assert.Equal((MeldungsStatus.Rueckruf, null), (danach.Status, danach.AntwortUm));
        Assert.NotNull((await platz.Auskunft(id)).RueckrufUm);
        // Ohne ungelesene Antwort gilt wieder die alte Regel.
        Assert.Equal(HttpStatusCode.Conflict, (await empfaenger.Setzen(id, MeldungsStatus.Gesehen)).StatusCode);
    }

    [Fact]
    public async Task AmTelefonBestaetigtLaesstAntwortenUngelesen() {
        var (platz, id) = await Meldung();
        Meldungen.Nachfragen(id, Guid.NewGuid(), "Geht es wieder?");
        Meldungen.StatusSetzen(id, MeldungsStatus.Erledigt, null, null, Weg.Pc);
        await platz.PostAsync($"/api/v1/meldungen/{id}/wieder-oeffnen", null);
        await Antworten(platz, id, "Nein").Lesen<MeldungAuskunft>();
        Meldungen.AmTelefonBestaetigt([id], MeldungsStatus.Gesehen, null);
        Assert.Equal("Nein", Stand(id).Antwort);
        Meldungen.StatusSetzen(id, MeldungsStatus.Erledigt, null, null, Weg.Pc);
        Assert.Null(Stand(id).Antwort);
    }

    [Fact]
    public async Task FalscheEingabenBleibenStehenUndSelbstNotiertesHatKeineRueckfrage() {
        var (_, id) = await Meldung();
        await Angemeldet();
        var zuLang = new string('x', Grenzen.Nachricht + 1);
        var seite = await (await Fragen(id, zuLang)).Content.ReadAsStringAsync();
        Assert.Contains("Die Nachricht ist zu lang.", seite, StringComparison.Ordinal);
        Assert.Contains(zuLang, seite, StringComparison.Ordinal);
        Assert.Contains("Bitte eine Nachricht schreiben.", await (await Fragen(id, " ")).Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Empty(Meldungen.Gespraech(id));
        var eigene = Meldungen.SelbstAnlegen(1, null, Herkunft.Telefon, Dringlichkeit.Frage, "Notiert", null)!.Value;
        Assert.DoesNotContain("handler=Rueckfrage", await Text($"/meldung/{eigene}"), StringComparison.Ordinal);
        await Fragen(eigene, "Hallo");
        Assert.Empty(Meldungen.Gespraech(eigene));
        Assert.Equal(HttpStatusCode.NotFound, (await Absenden(_browser, "/neu", $"/meldung/{Guid.NewGuid()}?handler=Rueckfrage", ("text", "Hallo"))).StatusCode);
    }

    [Fact]
    public async Task ChatVomEmpfaengerAusMitZustellungUndGelesen() {
        var (platz, id) = await Meldung();
        var empfaenger = _dienst.Empfaenger();
        Task<HttpResponseMessage> Schreiben(string? text, Guid? kennung = null, Guid? an = null) =>
            empfaenger.PostAsJsonAsync($"/api/v1/betreuer/meldungen/{an ?? id}/nachrichten", new NeueNachricht(kennung ?? Guid.NewGuid(), text));
        Assert.Empty(Assert.Single((await empfaenger.Liste()).Meldungen).Gespraech!);

        var kennung = Guid.NewGuid();
        var danach = await Schreiben(" Welcher Drucker? ", kennung).Lesen<BetreuerMeldung>();
        Assert.Equal((MeldungsStatus.Gesehen, Weg.Pc), (danach.Status, danach.BestaetigtPer));
        Assert.Equal(("Welcher Drucker?", false, null), Zeile(Assert.Single(danach.Gespraech!)));
        Assert.Single((await Schreiben("Welcher Drucker?", kennung).Lesen<BetreuerMeldung>()).Gespraech!);

        // Zustellung und Antwort kommen über die normale Abfrage.
        var stand = (await empfaenger.Liste()).Stand;
        await platz.GetAsync($"/api/v1/meldungen/{id}?bekannt=1").Lesen<MeldungAuskunft>();
        await Antworten(platz, id, "Der im Flur").Lesen<MeldungAuskunft>();
        var neu = Assert.Single((await empfaenger.Liste(stand)).Meldungen);
        Assert.NotNull(neu.Gespraech![0].AngekommenUm);
        Assert.Equal(("Der im Flur", true, null), Zeile(neu.Gespraech[1]));
        // Wer weiterschreibt, hat die Antwort gelesen.
        danach = await Schreiben("Ist er an?").Lesen<BetreuerMeldung>();
        Assert.Equal((3, null), (danach.Gespraech!.Count, danach.AntwortUm));

        foreach (var falsch in new[] { null, " ", new string('x', Grenzen.Nachricht + 1) }) {
            Assert.Equal(HttpStatusCode.BadRequest, (await Schreiben(falsch)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await Schreiben("Hallo", Guid.Empty)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Schreiben("Hallo", an: Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await platz.PostAsJsonAsync($"/api/v1/betreuer/meldungen/{id}/nachrichten", new NeueNachricht(Guid.NewGuid(), "Hallo"))).StatusCode);
        var eigene = Meldungen.SelbstAnlegen(1, null, Herkunft.Telefon, Dringlichkeit.Frage, "Notiert", null)!.Value;
        Assert.Null((await empfaenger.Liste()).Meldungen.Single(m => m.Id == eigene).Gespraech);
        Assert.Equal(HttpStatusCode.Conflict, (await Schreiben("Hallo", an: eigene)).StatusCode);
        Assert.Null((await empfaenger.Setzen(id, MeldungsStatus.Erledigt).Lesen<BetreuerMeldung>()).Gespraech);
        Assert.Equal(HttpStatusCode.Conflict, (await Schreiben("Hallo")).StatusCode);

        static (string, bool, DateTime?) Zeile(Gespraechszeile z) => (z.Nachricht.Text, z.Nachricht.VomKunden, z.AngekommenUm);
    }

    [Fact]
    public async Task EmpfaengerBekommtComputerUndBild() {
        var platz = await _dienst.Arbeitsplatz(_dienst.Kundencodes.KundeAnlegen("Praxis"));
        var empfaenger = _dienst.Empfaenger();
        var mit = _dienst.Meldung() with {
            Diagnose = System.Text.Json.JsonSerializer.SerializeToElement(new Diagnose([
                new(DiagnoseSchluessel.Windows, "Windows", [new("Ausgabe", "Windows 11 Pro"), new("Neustart ausstehend", "ja")])]), System.Text.Json.JsonSerializerOptions.Web),
        };
        Task<Computerangaben> Computer(Guid id) => empfaenger.GetAsync($"/api/v1/betreuer/meldungen/{id}/computer").Lesen<Computerangaben>();
        var davor = _dienst.Meldung();
        await platz.Melden(davor);
        _dienst.Uhr.Jetzt += TimeSpan.FromMinutes(1);
        await platz.Melden(mit);
        var zeit = _dienst.Uhr.Jetzt.UtcDateTime;
        _dienst.Uhr.Jetzt += TimeSpan.FromMinutes(1);
        var ohne = _dienst.Meldung();
        await platz.Melden(ohne);

        var c = await Computer(mit.Id);
        Assert.Equal(("PC-07", "anna", zeit), (c.Rechner, c.Benutzer, c.Stand));
        Assert.Equal("Neustart steht aus", Assert.Single(c.Auffaellig));
        Assert.Equal("Windows 11 Pro", Assert.Single(c.Gruppen).Werte[0].Wert);
        Assert.Equal((zeit, 1), ((await Computer(ohne.Id)).Stand, (await Computer(ohne.Id)).Gruppen.Count)); // Aus der Meldung davor.
        Assert.Equal((null, 0), ((await Computer(davor.Id)).Stand, (await Computer(davor.Id)).Gruppen.Count)); // Spätere gelten nicht rückwirkend.
        Assert.All((await empfaenger.Liste()).Meldungen, m => Assert.Equal("PC-07", m.Rechner));

        var bild = $"/api/v1/betreuer/meldungen/{mit.Id}/bild";
        Assert.Equal(HttpStatusCode.NotFound, (await empfaenger.GetAsync(bild)).StatusCode);
        Meldungen.ScreenshotSpeichern(_dienst.Arbeitsplaetze.ZumSchluessel(platz.DefaultRequestHeaders.Authorization!.Parameter!)!, mit.Id, "image/png", [1, 2, 3]);
        Assert.Equal([1, 2, 3], await empfaenger.GetByteArrayAsync(bild));
        foreach (var pfad in new[] { bild, $"/api/v1/betreuer/meldungen/{mit.Id}/computer" }) {
            Assert.Equal(HttpStatusCode.Unauthorized, (await platz.GetAsync(pfad)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await _dienst.CreateClient().GetAsync(pfad)).StatusCode);
        }
        var eigene = Meldungen.SelbstAnlegen(1, null, Herkunft.Telefon, Dringlichkeit.Frage, "Notiert", null)!.Value;
        Assert.Null((await empfaenger.Liste()).Meldungen.Single(m => m.Id == eigene).Rechner);
        Assert.Equal(HttpStatusCode.NotFound, (await empfaenger.GetAsync($"/api/v1/betreuer/meldungen/{eigene}/computer")).StatusCode);
    }

    [Fact]
    public async Task NachrichtenVerschwindenMitDerMeldung() {
        var (platz, id) = await Meldung();
        Meldungen.Nachfragen(id, Guid.NewGuid(), "Geheim gefragt");
        await Antworten(platz, id, "Geheim geantwortet").Lesen<MeldungAuskunft>();
        _dienst.Zugangsloeschung.KundeLoeschen("Muster & Söhne");
        Assert.Empty(Meldungen.Gespraech(id));
    }
}
