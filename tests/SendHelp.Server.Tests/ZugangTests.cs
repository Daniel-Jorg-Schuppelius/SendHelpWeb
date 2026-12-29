using System.Net;
using System.Net.Http.Json;
using SendHelp.Server.Vertrag;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.Sqlite;

namespace SendHelp.Server.Tests;

public sealed class ZugangTests : IDisposable {
    private readonly Testdienst _dienst = new();
    public void Dispose() => _dienst.Dispose();

    private Task<HttpResponseMessage> Registrieren(string code) =>
        _dienst.CreateClient().PostAsJsonAsync("/api/v1/registrierung", new Registrierung(code, "PC-07", "anna"));

    [Fact]
    public async Task KundencodeMeldetArbeitsplatzAnAuchOhneStricheUndKlein() {
        var code = _dienst.Kundencodes.KundeAnlegen("Muster GmbH");
        var antwort = await Registrieren(code.Replace("-", " ", StringComparison.Ordinal).ToLowerInvariant()).Lesen<RegistrierungAntwort>();
        Assert.Equal("Muster GmbH", antwort.Kunde);
        Assert.Equal(64, antwort.Schluessel.Length);
    }

    [Fact]
    public async Task CodesGeltenNebeneinanderBisZumAblaufOderBeenden() {
        var code = _dienst.Kundencodes.KundeAnlegen("Muster GmbH");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Registrieren("AAAA-BBBB")).StatusCode);

        var kurz = _dienst.Kundencodes.Anlegen("Muster GmbH", "1h");
        var lang = _dienst.Kundencodes.Anlegen("Muster GmbH", "1w");
        foreach (var c in new[] { code, kurz, lang }) {
            Assert.Equal(HttpStatusCode.OK, (await Registrieren(c)).StatusCode);
        }
        Assert.Equal([lang[..4], code[..4], kurz[..4]], _dienst.Kundencodes.Gueltige(1).Select(c => c.Anfang));

        _dienst.Uhr.Jetzt += TimeSpan.FromHours(1);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Registrieren(kurz)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Registrieren(code)).StatusCode);
        _dienst.Uhr.Jetzt += TimeSpan.FromHours(23);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Registrieren(code)).StatusCode);

        var rest = Assert.Single(_dienst.Kundencodes.Gueltige(1));
        Assert.False(_dienst.Kundencodes.Beenden(2, rest.Id)); // Gehört einem anderen Kunden.
        Assert.True(_dienst.Kundencodes.Beenden(1, rest.Id));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Registrieren(lang)).StatusCode);
        Assert.Throws<ApiFehler>(() => _dienst.Kundencodes.Anlegen("Muster GmbH", "1y"));
    }

    private Task<HttpResponseMessage> PcAnmelden(string code, string rechner = "PC-07") =>
        _dienst.CreateClient().PostAsJsonAsync("/api/v1/geraete", new GeraetAnmeldung(code, rechner));

    private Task<HttpResponseMessage> AmPc(string geraet, string benutzer) =>
        _dienst.CreateClient().PostAsJsonAsync("/api/v1/registrierung", new Registrierung(null, "PC-07", benutzer) { Geraet = geraet });

    [Fact]
    public async Task EingerichteterPcNimmtNachAblaufDesCodesNeueBenutzerAn() {
        _dienst.Kundencodes.KundeAnlegen("Anderer");
        var code = _dienst.Kundencodes.KundeAnlegen("Muster GmbH", "1h");
        var pc = await PcAnmelden(code).Lesen<RegistrierungAntwort>();
        Assert.Equal("Muster GmbH", pc.Kunde);
        Assert.Equal(1, Assert.Single(_dienst.Kundencodes.Gueltige(2)).Pcs);
        _dienst.Uhr.Jetzt += TimeSpan.FromDays(200);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PcAnmelden(code)).StatusCode);

        Assert.Equal("Muster GmbH", (await AmPc(pc.Schluessel, "anna").Lesen<RegistrierungAntwort>()).Kunde);
        await AmPc(pc.Schluessel, "bernd").Lesen<RegistrierungAntwort>();
        Assert.All(_dienst.Arbeitsplaetze.Liste(), a => Assert.Equal("Muster GmbH", a.Kunde));
        Assert.Equal(2, Assert.Single(_dienst.Geraete.ZumKunden(2)).Benutzer);
        Assert.Empty(_dienst.Geraete.ZumKunden(1));
        // Der Zugang des PCs meldet nur an, melden oder lesen kann er nichts.
        Assert.Equal(HttpStatusCode.Unauthorized, (await _dienst.MitSchluessel(pc.Schluessel).Melden(_dienst.Meldung())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AmPc(new string('a', 64), "anna")).StatusCode);
    }

    [Fact]
    public async Task GesperrterPcSperrtAlleSeineBenutzerUndLaesstKeineNeuenZu() {
        var pc = (await PcAnmelden(_dienst.Kundencodes.KundeAnlegen("Muster GmbH")).Lesen<RegistrierungAntwort>()).Schluessel;
        var anna = _dienst.MitSchluessel((await AmPc(pc, "anna").Lesen<RegistrierungAntwort>()).Schluessel);
        var id = Assert.Single(_dienst.Geraete.ZumKunden(1)).Id;
        Assert.False(_dienst.Geraete.Sperren(2, id));
        Assert.True(_dienst.Geraete.Sperren(1, id));
        Assert.Equal(HttpStatusCode.Unauthorized, (await anna.GetAsync("/api/v1/info")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AmPc(pc, "bernd")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _dienst.MitSchluessel(pc).GetAsync("/api/v1/geraet")).StatusCode);
        _dienst.Geraete.Sperren(1, id, gesperrt: false);
        Assert.Equal(HttpStatusCode.OK, (await anna.GetAsync("/api/v1/info")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _dienst.MitSchluessel(pc).GetAsync("/api/v1/geraet")).StatusCode);
    }

    [Fact]
    public async Task GesperrterBenutzerKommtAuchUeberDenPcNichtWiederHerein() {
        var pc = (await PcAnmelden(_dienst.Kundencodes.KundeAnlegen("Muster GmbH")).Lesen<RegistrierungAntwort>()).Schluessel;
        await AmPc(pc, "anna").Lesen<RegistrierungAntwort>();
        _dienst.Arbeitsplaetze.Sperren(Assert.Single(_dienst.Arbeitsplaetze.Liste()).Id);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AmPc(pc, "anna")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AmPc(pc, "bernd")).StatusCode);
    }

    [Fact]
    public async Task RegistrierungIstBegrenzt() {
        _dienst.Einstellungen["Grenzwerte:RegistrierungenJeMinute"] = "2";
        await Registrieren("X");
        await Registrieren("X");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Registrieren("X")).StatusCode);
    }

    [Fact]
    public async Task ZahlDerArbeitsplaetzeIstBegrenzt() {
        _dienst.Einstellungen["Grenzwerte:ArbeitsplaetzeJeKunde"] = "1";
        var code = _dienst.Kundencodes.KundeAnlegen("Muster GmbH");
        Assert.Equal(HttpStatusCode.OK, (await Registrieren(code)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Registrieren(code)).StatusCode);
    }

    [Theory]
    [InlineData("GET", "/api/v1/info")]
    [InlineData("GET", "/api/v1/meldungen/6f1c1f9e-0000-4000-8000-000000000001")]
    [InlineData("POST", "/api/v1/meldungen/6f1c1f9e-0000-4000-8000-000000000001/wieder-oeffnen")]
    [InlineData("PUT", "/api/v1/meldungen/6f1c1f9e-0000-4000-8000-000000000001/screenshot")]
    [InlineData("GET", "/api/v1/betreuer/meldungen")]
    public async Task OhneOderMitFalschemSchluesselGibtEsNichts(string methode, string pfad) {
        foreach (var http in new[] { _dienst.CreateClient(), _dienst.MitSchluessel("falsch") }) {
            var antwort = await http.SendAsync(new HttpRequestMessage(new HttpMethod(methode), pfad));
            Assert.Equal(HttpStatusCode.Unauthorized, antwort.StatusCode);
        }
    }

    [Fact]
    public async Task KundeUndBetreuerKommenNichtInDenBereichDesAnderen() {
        var platz = await _dienst.Arbeitsplatz(_dienst.Kundencodes.KundeAnlegen("Muster GmbH"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await platz.GetAsync("/api/v1/betreuer/meldungen")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await platz.Setzen(Guid.NewGuid(), MeldungsStatus.Gesehen)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _dienst.Empfaenger().Melden(_dienst.Meldung())).StatusCode);
    }

    [Fact]
    public async Task GesperrteSchluesselGeltenSofortNichtMehr() {
        var platz = await _dienst.Arbeitsplatz(_dienst.Kundencodes.KundeAnlegen("Muster GmbH"));
        var empfaenger = _dienst.Empfaenger();
        Assert.True(_dienst.Arbeitsplaetze.Sperren(Assert.Single(_dienst.Arbeitsplaetze.Liste()).Id));
        Assert.True(_dienst.Empfaengerzugaenge.Sperren("Büro"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await platz.Melden(_dienst.Meldung())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await empfaenger.GetAsync("/api/v1/betreuer/meldungen")).StatusCode);
    }

    [Fact]
    public async Task SchluesselUndCodeStehenNichtInDerDatenbank() {
        var code = _dienst.Kundencodes.KundeAnlegen("Muster GmbH");
        var antwort = await Registrieren(code).Lesen<RegistrierungAntwort>();
        using var db = new SqliteConnection($"Data Source={_dienst.Datenbankpfad};Pooling=False");
        db.Open();
        using var befehl = db.CreateCommand();
        befehl.CommandText = "SELECT k.code_hash || c.hash || a.schluessel_hash FROM kunden k JOIN codes c ON c.kunde_id = k.id JOIN arbeitsplaetze a ON a.kunde_id = k.id";
        var gespeichert = (string)befehl.ExecuteScalar()!;
        Assert.DoesNotContain(antwort.Schluessel, gespeichert, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(code.Replace("-", "", StringComparison.Ordinal), gespeichert, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void VerwaltungLegtAnUndMeldetFehler() {
        var ausgabe = new StringWriter();
        Assert.Equal(0, Verwaltung.Ausfuehren(["kunde-anlegen", "Muster GmbH"], _dienst.Services, ausgabe));
        Assert.Matches("([A-Z2-9]{4}-){4}[A-Z2-9]{4}", ausgabe.ToString());
        Assert.Equal(1, Verwaltung.Ausfuehren(["kunde-anlegen", "Muster GmbH"], _dienst.Services, ausgabe));
        Assert.Equal(1, Verwaltung.Ausfuehren(["code-anlegen", "Unbekannt"], _dienst.Services, ausgabe));
        Assert.Equal(1, Verwaltung.Ausfuehren(["arbeitsplatz-sperren", "99"], _dienst.Services, ausgabe));
        Assert.Equal(2, Verwaltung.Ausfuehren(["quatsch"], _dienst.Services, ausgabe));
    }
}
