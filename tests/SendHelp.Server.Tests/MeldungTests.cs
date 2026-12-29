using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using SendHelp.Server.Vertrag;

namespace SendHelp.Server.Tests;

public sealed class MeldungTests : IDisposable {
    private static readonly byte[] Png = Testbild.Png();
    private readonly Testdienst _dienst = new();
    public void Dispose() => _dienst.Dispose();

    private Task<HttpClient> Platz(string kunde = "Muster GmbH") => _dienst.Arbeitsplatz(_dienst.Kundencodes.KundeAnlegen(kunde));

    [Fact]
    public async Task BeispielAusDemKonzeptFunktioniertAlsRohesJson() {
        var platz = await Platz();
        const string json = """
            {"id":"6f1c1f9e-0000-4000-8000-000000000001","geschriebenUm":"2027-01-11T08:59:00Z","dringlichkeit":"arbeitsunfaehig",
             "text":"Outlook öffnet sich nicht mehr.","rueckruf":"+49 331 0000000",
             "diagnose":{"rechner":"PC-07","speicherFreiGB":{"C":3.2}}}
            """;
        var antwort = await platz.PostAsync("/api/v1/meldungen", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, antwort.StatusCode);
        using var inhalt = JsonDocument.Parse(await antwort.Content.ReadAsStringAsync());
        Assert.Equal("angekommen", inhalt.RootElement.GetProperty("status").GetString());
        Assert.Equal("2027-01-11T09:00:00Z", inhalt.RootElement.GetProperty("statusUm").GetString());
        Assert.Matches("^[0-9]{4}$", inhalt.RootElement.GetProperty("abgleichnummer").GetString());
    }

    [Fact]
    public async Task MailadresseKommtBeimEmpfaengerAnUndDarfFehlen() {
        var platz = await Platz();
        var empfaenger = _dienst.Empfaenger();
        (await platz.Melden(_dienst.Meldung() with { Mail = " anna@example.org " })).EnsureSuccessStatusCode();
        (await platz.Melden(_dienst.Meldung(text: "Ohne") with { Mail = " " })).EnsureSuccessStatusCode();
        var liste = (await empfaenger.Liste()).Meldungen;
        Assert.Equal("anna@example.org", liste.Single(m => m.Text != "Ohne").Mail);
        Assert.Null(liste.Single(m => m.Text == "Ohne").Mail);
    }

    [Theory]
    [InlineData("anna@example.org", "mailto:anna@example.org?subject=Deine%20Meldung%208499")]
    [InlineData("a+b'c@müller.de", "mailto:a%2Bb%27c@m%C3%BCller.de?subject=Deine%20Meldung%208499")]
    [InlineData("anna", null)]
    [InlineData("anna@example", null)]
    [InlineData("a@b.de,c@d.de", null)]
    [InlineData("Anna <a@b.de>", null)]
    [InlineData("a@b.de&attach=C:/x", null)]
    [InlineData("a%0A@b.de", null)]
    [InlineData("a@b.de\n", null)]
    [InlineData(null, null)]
    public void MaillinkEnthaeltGenauEineAdresse(string? adresse, string? link) => Assert.Equal(link, Mailadresse.Link(adresse, "8499"));

    [Fact]
    public async Task DoppeltGesendetErgibtEineMeldung() {
        var platz = await Platz();
        var empfaenger = _dienst.Empfaenger();
        var meldung = _dienst.Meldung();
        // Gleichzeitig, wie nach einem Verbindungsabbruch mit Wiederholung.
        var antworten = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => platz.Melden(meldung)));
        Assert.Single(antworten, a => a.StatusCode == HttpStatusCode.Created);
        Assert.Equal(7, antworten.Count(a => a.StatusCode == HttpStatusCode.OK));
        Assert.Single((await empfaenger.Liste()).Meldungen);
    }

    [Fact]
    public async Task FremdeMeldungBleibtVerborgenAuchBeimSelbenKunden() {
        var code = _dienst.Kundencodes.KundeAnlegen("Muster GmbH");
        var anna = await _dienst.Arbeitsplatz(code);
        var bernd = await _dienst.Arbeitsplatz(code, "PC-08");
        var meldung = _dienst.Meldung();
        await anna.Melden(meldung);
        var pfad = $"/api/v1/meldungen/{meldung.Id}";
        Assert.Equal(HttpStatusCode.NotFound, (await bernd.GetAsync(pfad)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bernd.PostAsync(pfad + "/wieder-oeffnen", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bernd.PutAsync(pfad + "/screenshot", new ByteArrayContent(Png))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await bernd.Melden(meldung)).StatusCode);
    }

    [Theory]
    [InlineData("""{"geschriebenUm":"2027-01-11T09:00:00Z","dringlichkeit":"stoert","text":"x"}""")]
    [InlineData("""{"id":"6f1c1f9e-0000-4000-8000-000000000001","dringlichkeit":"stoert","text":"x"}""")]
    [InlineData("""{"id":"6f1c1f9e-0000-4000-8000-000000000001","geschriebenUm":"2027-01-11T09:00:00Z","text":"x"}""")]
    [InlineData("""{"id":"6f1c1f9e-0000-4000-8000-000000000001","geschriebenUm":"2027-01-11T09:00:00Z","dringlichkeit":"eilig","text":"x"}""")]
    [InlineData("""{"id":"6f1c1f9e-0000-4000-8000-000000000001","geschriebenUm":"2027-01-11T09:00:00Z","dringlichkeit":"stoert","text":"  "}""")]
    [InlineData("""{"id":"6f1c1f9e-0000-4000-8000-000000000001","geschriebenUm":"2027-01-11T09:00:00Z","dringlichkeit":"stoert","text":"x","diagnose":[1]}""")]
    [InlineData("""{"id":"6f1c1f9e-0000-4000-8000-000000000001","geschriebenUm":"2027-01-11T09:00:00Z","dringlichkeit":"stoert","text":"x","mail":"anna@example.org?bcc=x@example.org"}""")]
    [InlineData("kein json")]
    [InlineData("")]
    public async Task UngueltigeMeldungErgibtFehlertext(string json) {
        var platz = await Platz();
        var antwort = await platz.PostAsync("/api/v1/meldungen", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, antwort.StatusCode);
        Assert.NotEmpty((await antwort.Content.ReadFromJsonAsync<FehlerAntwort>())!.Fehler);
    }

    [Fact]
    public async Task AuchFehlerVonAspNetHabenEinenText() {
        var platz = await Platz();
        var unbekannt = await platz.GetAsync("/api/v1/gibt-es-nicht");
        var keinJson = await platz.PostAsync("/api/v1/meldungen", new StringContent("x", Encoding.UTF8, "text/plain"));
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.UnsupportedMediaType), (unbekannt.StatusCode, keinJson.StatusCode));
        Assert.NotEmpty((await unbekannt.Content.ReadFromJsonAsync<FehlerAntwort>())!.Fehler);
        Assert.NotEmpty((await keinJson.Content.ReadFromJsonAsync<FehlerAntwort>())!.Fehler);
    }

    [Fact]
    public async Task ZuLangerTextUndZuGrosseDiagnoseWerdenAbgelehnt() {
        var platz = await Platz();
        Assert.Equal(HttpStatusCode.BadRequest, (await platz.Melden(_dienst.Meldung(text: new string('x', Grenzen.Text + 1)))).StatusCode);
        var diagnose = JsonSerializer.SerializeToElement(new { x = new string('x', Grenzen.DiagnoseZeichen) });
        Assert.Equal(HttpStatusCode.BadRequest, (await platz.Melden(_dienst.Meldung() with { Diagnose = diagnose })).StatusCode);
    }

    [Fact]
    public async Task VerspaeteteMeldungBehaeltIhreZeitUndZukunftWirdGekappt() {
        var platz = await Platz();
        var empfaenger = _dienst.Empfaenger();
        var spaet = _dienst.Meldung() with { GeschriebenUm = _dienst.Uhr.Jetzt.AddHours(-3) };
        var zukunft = _dienst.Meldung() with { GeschriebenUm = _dienst.Uhr.Jetzt.AddHours(3) };
        await platz.Melden(spaet);
        await platz.Melden(zukunft);
        var liste = (await empfaenger.Liste()).Meldungen;
        Assert.Equal(TimeSpan.FromHours(3), liste[0].EingegangenUm - liste[0].GeschriebenUm);
        Assert.Equal(liste[1].EingegangenUm, liste[1].GeschriebenUm);
    }

    [Fact]
    public async Task KompletterAblaufMitRueckrufErledigtUndWiederOeffnen() {
        var platz = await Platz();
        var empfaenger = _dienst.Empfaenger();
        var meldung = _dienst.Meldung(Dringlichkeit.Arbeitsunfaehig);
        var abgleich = (await platz.Melden(meldung).Lesen<MeldungAuskunft>()).Abgleichnummer;

        var beimBetreuer = Assert.Single((await empfaenger.Liste()).Meldungen);
        Assert.Equal(("Muster GmbH", Dringlichkeit.Arbeitsunfaehig, abgleich), (beimBetreuer.Kunde, beimBetreuer.Dringlichkeit, beimBetreuer.Abgleichnummer));

        await empfaenger.Setzen(meldung.Id, MeldungsStatus.Gesehen).Lesen<BetreuerMeldung>();
        Assert.Equal((MeldungsStatus.Gesehen, Weg.Pc), await StatusUndWeg());

        var um = _dienst.Uhr.Jetzt.AddMinutes(10);
        await empfaenger.Setzen(meldung.Id, MeldungsStatus.Rueckruf, um, "PC bitte anlassen.").Lesen<BetreuerMeldung>();
        var auskunft = await platz.Auskunft(meldung.Id);
        Assert.Equal((um.UtcDateTime, "PC bitte anlassen."), (auskunft.RueckrufUm!.Value, auskunft.Hinweis!));

        await empfaenger.Setzen(meldung.Id, MeldungsStatus.Erledigt).Lesen<BetreuerMeldung>();
        Assert.Equal(HttpStatusCode.Conflict, (await empfaenger.Setzen(meldung.Id, MeldungsStatus.Gesehen)).StatusCode);

        var stand = (await empfaenger.Liste()).Stand;
        var offen = await platz.PostAsync($"/api/v1/meldungen/{meldung.Id}/wieder-oeffnen", null);
        Assert.Equal(HttpStatusCode.OK, offen.StatusCode);
        auskunft = await platz.Auskunft(meldung.Id);
        Assert.Equal((MeldungsStatus.Angekommen, null, abgleich), (auskunft.Status, auskunft.RueckrufUm, auskunft.Abgleichnummer));
        Assert.Equal(meldung.Id, Assert.Single((await empfaenger.Liste(stand)).Meldungen).Id);

        async Task<(MeldungsStatus, Weg)> StatusUndWeg() {
            var a = await platz.Auskunft(meldung.Id);
            return (a.Status, a.BestaetigtPer!.Value);
        }
    }

    [Fact]
    public async Task TelefonischBestaetigteMeldungKannAmPcGelesenWerdenAberNichtUmgekehrt() {
        var platz = await Platz();
        var meldung = _dienst.Meldung();
        await platz.Melden(meldung);
        var speicher = (Meldungen)_dienst.Services.GetService(typeof(Meldungen))!;
        speicher.StatusSetzen(meldung.Id, MeldungsStatus.Gesehen, null, null, Weg.Telefon);
        Assert.Equal(Weg.Telefon, (await platz.Auskunft(meldung.Id)).BestaetigtPer);
        speicher.StatusSetzen(meldung.Id, MeldungsStatus.Gesehen, null, null, Weg.Pc);
        speicher.StatusSetzen(meldung.Id, MeldungsStatus.Gesehen, null, null, Weg.Telefon);
        Assert.Equal(Weg.Pc, (await platz.Auskunft(meldung.Id)).BestaetigtPer);
    }

    [Fact]
    public async Task UngueltigeStatusaenderungenWerdenAbgelehnt() {
        var platz = await Platz();
        var empfaenger = _dienst.Empfaenger();
        var meldung = _dienst.Meldung();
        await platz.Melden(meldung);
        var jetzt = _dienst.Uhr.Jetzt;
        Assert.Equal(HttpStatusCode.BadRequest, (await empfaenger.Setzen(meldung.Id, MeldungsStatus.Angekommen)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await empfaenger.Setzen(meldung.Id, MeldungsStatus.Rueckruf)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await empfaenger.Setzen(meldung.Id, MeldungsStatus.Rueckruf, jetzt.AddHours(-1))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await empfaenger.Setzen(meldung.Id, MeldungsStatus.Gesehen, jetzt.AddHours(1))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await empfaenger.Setzen(meldung.Id, MeldungsStatus.Gesehen, null, new string('x', 301))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await empfaenger.Setzen(Guid.NewGuid(), MeldungsStatus.Gesehen)).StatusCode);
        Assert.Equal(MeldungsStatus.Angekommen, (await platz.Auskunft(meldung.Id)).Status);
    }

    [Fact]
    public async Task EmpfaengerErhaeltNurAenderungenUndBeimStartNurOffenes() {
        var platz = await Platz();
        var empfaenger = _dienst.Empfaenger();
        var (a, b) = (_dienst.Meldung(), _dienst.Meldung());
        await platz.Melden(a);
        await platz.Melden(b);
        var stand = (await empfaenger.Liste()).Stand;
        Assert.Empty((await empfaenger.Liste(stand)).Meldungen);

        await empfaenger.Setzen(a.Id, MeldungsStatus.Erledigt);
        Assert.Equal(MeldungsStatus.Erledigt, Assert.Single((await empfaenger.Liste(stand)).Meldungen).Status);
        Assert.Equal(b.Id, Assert.Single((await empfaenger.Liste()).Meldungen).Id);
    }

    [Fact]
    public async Task LangeListeKommtInTeilenOhneLuecke() {
        _dienst.Einstellungen["Grenzwerte:AlarmeJeArbeitsplatz"] = "1000";
        _dienst.Einstellungen["Grenzwerte:AlarmeJeKunde"] = "1000";
        var platz = await Platz();
        var empfaenger = _dienst.Empfaenger();
        for (var i = 0; i < 205; i++) {
            (await platz.Melden(_dienst.Meldung())).EnsureSuccessStatusCode();
        }
        var erste = await empfaenger.Liste();
        var zweite = await empfaenger.Liste(erste.Stand);
        Assert.Equal((200, true, 5, false), (erste.Meldungen.Count, erste.Weitere, zweite.Meldungen.Count, zweite.Weitere));
        Assert.Equal(205, erste.Meldungen.Concat(zweite.Meldungen).Select(m => m.Id).Distinct().Count());
    }

    [Fact]
    public async Task ZuVieleAlarmeWerdenGebremstWiederholungenNicht() {
        var platz = await Platz();
        var erste = _dienst.Meldung();
        await platz.Melden(erste);
        for (var i = 1; i < 10; i++) {
            Assert.Equal(HttpStatusCode.Created, (await platz.Melden(_dienst.Meldung())).StatusCode);
        }
        var antwort = await platz.Melden(_dienst.Meldung());
        Assert.Equal(HttpStatusCode.TooManyRequests, antwort.StatusCode);
        Assert.Equal(TimeSpan.FromMinutes(10), antwort.Headers.RetryAfter!.Delta);
        Assert.Equal(HttpStatusCode.OK, (await platz.Melden(erste)).StatusCode);

        _dienst.Uhr.Jetzt = _dienst.Uhr.Jetzt.AddMinutes(11);
        Assert.Equal(HttpStatusCode.Created, (await platz.Melden(_dienst.Meldung())).StatusCode);
    }

    [Fact]
    public async Task GrenzeJeKundeBremstNurDiesenKunden() {
        _dienst.Einstellungen["Grenzwerte:AlarmeJeKunde"] = "2";
        var code = _dienst.Kundencodes.KundeAnlegen("Muster GmbH");
        await (await _dienst.Arbeitsplatz(code, "A")).Melden(_dienst.Meldung());
        await (await _dienst.Arbeitsplatz(code, "B")).Melden(_dienst.Meldung());
        Assert.Equal(HttpStatusCode.TooManyRequests, (await (await _dienst.Arbeitsplatz(code, "C")).Melden(_dienst.Meldung())).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await (await Platz("Andere AG")).Melden(_dienst.Meldung())).StatusCode);
    }

    [Fact]
    public async Task ScreenshotWirdAmInhaltErkanntUndBegrenzt() {
        var platz = await Platz();
        var empfaenger = _dienst.Empfaenger();
        var meldung = _dienst.Meldung();
        await platz.Melden(meldung);
        var pfad = $"/api/v1/meldungen/{meldung.Id}/screenshot";

        var getarnt = new ByteArrayContent(Encoding.UTF8.GetBytes("<script>"));
        getarnt.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        Assert.Equal(HttpStatusCode.BadRequest, (await platz.PutAsync(pfad, getarnt)).StatusCode);
        var zuGross = new byte[Grenzen.ScreenshotBytes + 1];
        Png.CopyTo(zuGross, 0);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await platz.PutAsync(pfad, new ByteArrayContent(zuGross))).StatusCode);
        Assert.False(Assert.Single((await empfaenger.Liste()).Meldungen).HatScreenshot);

        Assert.Equal(HttpStatusCode.NoContent, (await platz.PutAsync(pfad, new ByteArrayContent(Png))).StatusCode);
        Assert.True(Assert.Single((await empfaenger.Liste()).Meldungen).HatScreenshot);

        await empfaenger.Setzen(meldung.Id, MeldungsStatus.Erledigt);
        Assert.Equal(HttpStatusCode.Conflict, (await platz.PutAsync(pfad, new ByteArrayContent(Png))).StatusCode);
    }

    [Fact]
    public async Task InfoKommtMitServicezeiten() {
        var info = await (await Platz()).GetAsync("/api/v1/info").Lesen<Info>();
        Assert.True(info.Besetzt);
        Assert.Equal(5, info.Tage.Count);
    }
}
