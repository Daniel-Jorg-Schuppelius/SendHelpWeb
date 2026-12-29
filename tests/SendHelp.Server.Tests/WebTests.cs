using System.Net;
using System.Text.RegularExpressions;
using SendHelp.Server.Web;
using SendHelp.Server.Vertrag;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;

namespace SendHelp.Server.Tests;

public sealed partial class WebTests : Webtest {
    [Theory] // Prüfwerte aus RFC 6238, Anhang B, auf sechs Stellen gekürzt.
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(2000000000, "279037")]
    [InlineData(20000000000, "353130")]
    public void EinmalcodeEntsprichtDemStandard(long sekunden, string code) =>
        Assert.Equal(code, Totp.Code("12345678901234567890"u8.ToArray(), sekunden / 30));

    [Fact]
    public void GeheimnisLaesstSichInDieAppUebertragen() {
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Totp.AlsText("12345678901234567890"u8.ToArray()));
        Assert.Equal("12345678901234567890"u8.ToArray(), Base32("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"));
    }

    [Fact]
    public async Task OhneAnmeldungBleibtAllesZu() {
        var (platz, id) = await Meldung();
        (await platz.PutAsync($"/api/v1/meldungen/{id}/screenshot", new ByteArrayContent(Testbild.Png()))).EnsureSuccessStatusCode();
        foreach (var pfad in new[] { "/", "/leitstand", "/meldungen?alle=true", $"/meldung/{id}", $"/meldung/{id}/bild", "/kunden", "/kunden/1", "/kunden/1/einstellungen", "/zeiten",
                     "/zeiten.csv?monat=2027-01", "/verwaltung", "/bausteine", "/auswertung", "/suche", "/neu", "/live", "/loeschen/kunde/1" }) {
            var antwort = await _browser.GetAsync(pfad);
            Assert.Equal(HttpStatusCode.Redirect, antwort.StatusCode);
            Assert.StartsWith("/anmelden?zurueck=", antwort.Headers.Location!.OriginalString, StringComparison.Ordinal);
        }
        // Ein Schlüssel der Schnittstelle öffnet die Webübersicht nicht und eine Sitzung nicht die Schnittstelle.
        Assert.Contains("name=\"kennwort\"", await _dienst.Empfaenger().GetStringAsync("/"), StringComparison.Ordinal);
        await Angemeldet();
        Assert.Equal(HttpStatusCode.Unauthorized, (await _browser.GetAsync("/api/v1/betreuer/meldungen")).StatusCode);
    }

    [Fact]
    public async Task AnmeldungBrauchtBeidesUndJederCodeGiltNurEinmal() {
        Assert.Equal(HttpStatusCode.OK, (await Anmelden(_browser, "falsch", Code())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Anmelden(_browser, _zugang.Kennwort, "000000")).StatusCode);
        var ok = await Anmelden(_browser, _zugang.Kennwort, Code(), "/kunden");
        Assert.Equal("/kunden", ok.Headers.Location!.OriginalString);
        var cookie = ok.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("sendhelp=", StringComparison.Ordinal));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(HttpStatusCode.OK, (await Anmelden(Browser(), _zugang.Kennwort, Code())).StatusCode);
        _dienst.Uhr.Jetzt += TimeSpan.FromSeconds(30);
        Assert.Equal(HttpStatusCode.Redirect, (await Anmelden(Browser(), _zugang.Kennwort, Code())).StatusCode);
    }

    [Theory]
    [InlineData("https://boese.example")]
    [InlineData("//boese.example")]
    [InlineData("/\\boese.example")]
    public async Task NachDerAnmeldungGehtEsNurAufEigeneSeiten(string zurueck) =>
        Assert.Equal("/", (await Anmelden(_browser, _zugang.Kennwort, Code(), zurueck)).Headers.Location!.OriginalString);

    [Fact]
    public async Task NachZehnFehlversuchenIstPauseAuchFuerDasRichtigeKennwort() {
        for (var i = 0; i < Anmeldebremse.Versuche; i++) {
            Assert.Equal(HttpStatusCode.OK, (await Anmelden(_browser, "falsch", "000000")).StatusCode);
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Anmelden(_browser, _zugang.Kennwort, Code())).StatusCode);
        _dienst.Uhr.Jetzt += Anmeldebremse.Pause;
        await Angemeldet();
    }

    [Fact]
    public async Task HinterZweiProxysZaehltDerBesucherUndNichtDerProxy() {
        using var dienst = new Testdienst();
        dienst.Einstellungen["VertrauteProxys:0"] = "192.0.2.10";
        using var server = dienst.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, VomEigenenRechner>()));
        async Task<HttpStatusCode> Versuch(string kette) {
            var browser = server.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
            browser.DefaultRequestHeaders.Add("X-Forwarded-For", kette);
            return (await Anmelden(browser, "falsch", "000000")).StatusCode;
        }
        for (var i = 0; i < Anmeldebremse.Versuche; i++) {
            Assert.Equal(HttpStatusCode.OK, await Versuch("203.0.113.1, 192.0.2.10"));
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, await Versuch("203.0.113.1, 192.0.2.10"));
        // Einen selbst erfundenen Eintrag stellt der Besucher voran; er zählt nicht.
        Assert.Equal(HttpStatusCode.TooManyRequests, await Versuch("198.51.100.9, 203.0.113.1, 192.0.2.10"));
        Assert.Equal(HttpStatusCode.OK, await Versuch("203.0.113.2, 192.0.2.10"));
    }

    private sealed class VomEigenenRechner : IStartupFilter {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app => {
            app.Use((http, weiter) => {
                http.Connection.RemoteIpAddress = IPAddress.Loopback;
                return weiter(http);
            });
            next(app);
        };
    }

    [Fact]
    public async Task UnverschluesseltesWirdUmgeleitetOderAbgelehnt() {
        using var offen = _dienst.CreateClient(new WebApplicationFactoryClientOptions {
            AllowAutoRedirect = false, BaseAddress = new Uri("http://hilfe.example.org"),
        });
        var seite = await offen.GetAsync("/meldung/1?a=b");
        Assert.Equal((HttpStatusCode.TemporaryRedirect, "https://hilfe.example.org/meldung/1?a=b"), (seite.StatusCode, seite.Headers.Location!.OriginalString));
        Assert.Equal(HttpStatusCode.Forbidden, (await offen.GetAsync("/api/v1/info")).StatusCode);
        using var sicher = _dienst.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://hilfe.example.org") });
        Assert.Equal(HttpStatusCode.Unauthorized, (await sicher.GetAsync("/api/v1/info")).StatusCode);
    }

    [Fact]
    public async Task SitzungEndetDurchAbmeldenAblaufUndZuruecksetzen() {
        async Task<HttpStatusCode> Start() => (await _browser.GetAsync("/")).StatusCode;
        await Angemeldet();
        Assert.Equal(HttpStatusCode.OK, await Start());
        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, "/", "/abmelden")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, await Start());

        _dienst.Uhr.Jetzt += TimeSpan.FromMinutes(1);
        await Angemeldet();
        _dienst.Uhr.Jetzt += Anmeldung.Sitzungsdauer;
        Assert.Equal(HttpStatusCode.Redirect, await Start());

        await Angemeldet();
        _dienst.Services.GetRequiredService<Anmeldung>().Zuruecksetzen("Daniel");
        Assert.Equal(HttpStatusCode.Redirect, await Start());
    }

    [Fact]
    public async Task FormularOhneSchutzWirdAbgelehnt() {
        var (platz, id) = await Meldung();
        await Angemeldet();
        var antwort = await _browser.PostAsync($"/meldung/{id}", new FormUrlEncodedContent([new("status", "Erledigt")]));
        Assert.Equal(HttpStatusCode.BadRequest, antwort.StatusCode);
        Assert.Equal(MeldungsStatus.Angekommen, (await platz.Auskunft(id)).Status);
    }

    [GeneratedRegex("<script src=\"/(sendhelp|chart|diagramme)\\.js\" defer></script>")]
    private static partial Regex EigeneSkripte();

    [Fact]
    public async Task FremderTextBleibtTextUndNurGueltigeIdsWerdenZumLink() {
        var (_, id) = await Meldung("<script>alert(1)</script>", """
            {"gruppen":[null,{"schluessel":"fernwartung","titel":"<b>x</b>","werte":[
              {"name":"AnyDesk","wert":"1 234 567 890"},{"name":"Zwei","wert":"987 654 321 (Dienst läuft nicht)"},{"name":"TeamViewer","wert":"246 813 579"},
              {"name":"Falsch","wert":"123 456 789\" onclick=\"x"},{"name":"<i>","wert":null}]},{"titel":"leer"}]}
            """);
        await Angemeldet();
        foreach (var pfad in new[] { "/", "/leitstand", "/meldungen", "/kunden", "/kunden/1", "/kunden/1?reiter=meldungen", "/kunden/1/einstellungen", $"/meldung/{id}" }) {
            var antwort = await _browser.GetAsync(pfad);
            var seite = await antwort.Content.ReadAsStringAsync();
            Assert.Equal(pfad is not ("/kunden" or "/kunden/1/einstellungen"), seite.Contains("&lt;script&gt;", StringComparison.Ordinal));
            // Nur die eigenen Skripte als Datei, nichts mitten in der Seite.
            Assert.DoesNotContain("<script", EigeneSkripte().Replace(seite, ""), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch("(?i)<[^>]+ (on[a-z]+|style)=", seite);
            var regeln = antwort.Headers.GetValues("Content-Security-Policy").Single();
            Assert.Contains("default-src 'none'; script-src 'self';", regeln, StringComparison.Ordinal);
            Assert.DoesNotContain("unsafe", regeln, StringComparison.Ordinal);
            Assert.Contains("Muster &amp; Söhne", seite, StringComparison.Ordinal);
        }
        var meldung = await _browser.GetStringAsync($"/meldung/{id}");
        Assert.Equal(["anydesk:1234567890", "anydesk:987654321", "teamviewer10://control?device=246813579"], Fernlinks().Matches(meldung).Select(t => t.Groups[1].Value));
        Assert.Contains("Dienst läuft nicht", meldung, StringComparison.Ordinal);
    }

    [GeneratedRegex("href=\"((?:anydesk|teamviewer10):[^\"]*)\"")]
    private static partial Regex Fernlinks();

    [Theory]
    [InlineData("{\"gruppen\":5}")]
    [InlineData("{}")]
    [InlineData("{\"gruppen\":[{\"werte\":[null]}]}")]
    public async Task UnbrauchbareDiagnoseVerstecktDieMeldungNicht(string diagnose) {
        var (_, id) = await Meldung(diagnose: diagnose);
        await Angemeldet();
        Assert.Contains("Outlook", await _browser.GetStringAsync($"/meldung/{id}"), StringComparison.Ordinal);
        Assert.Single((await _dienst.Empfaenger().Liste()).Meldungen);
    }

    [Fact]
    public async Task RueckrufGiltInDerZeitzoneDesBetreuers() {
        var (platz, id) = await Meldung();
        await Angemeldet();
        var seite = $"/meldung/{id}";
        Assert.Contains("value=\"2027-01-11T10:30\"", await _browser.GetStringAsync(seite), StringComparison.Ordinal);
        var falsch = await Absenden(_browser, seite, seite, ("status", "Rueckruf"), ("rueckrufUm", "2027-01-11T09:00"), ("hinweis", "Bleibt stehen"));
        var text = await falsch.Content.ReadAsStringAsync();
        Assert.Contains("nächsten 14 Tagen", text, StringComparison.Ordinal);
        Assert.Contains("Bleibt stehen", text, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, seite, seite,
            ("status", "Rueckruf"), ("rueckrufUm", "2027-01-11T11:15"), ("hinweis", "Bis gleich"))).StatusCode);
        var auskunft = await platz.Auskunft(id);
        Assert.Equal((MeldungsStatus.Rueckruf, new DateTime(2027, 1, 11, 10, 15, 0, DateTimeKind.Utc), "Bis gleich"),
            (auskunft.Status, auskunft.RueckrufUm, auskunft.Hinweis));
        Assert.Contains("Rückruf 11:15", await _browser.GetStringAsync("/"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ErledigtesStehtNurUnterAlle() {
        var (_, id) = await Meldung();
        await Angemeldet();
        await Absenden(_browser, $"/meldung/{id}", $"/meldung/{id}", ("status", "Erledigt"));
        Assert.Contains("Nichts offen", await _browser.GetStringAsync("/"), StringComparison.Ordinal);
        Assert.Contains("Outlook", await _browser.GetStringAsync("/meldungen?alle=true&kunde=1"), StringComparison.Ordinal);
        Assert.Contains("Nichts offen", await _browser.GetStringAsync("/meldungen"), StringComparison.Ordinal);
        _dienst.Kundencodes.KundeAnlegen("Andere");
        Assert.DoesNotContain("Outlook", await _browser.GetStringAsync("/meldungen?alle=true&kunde=2"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await _browser.GetAsync("/meldungen?kunde=99")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _browser.GetAsync($"/meldung/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task ArbeitsplatzLaesstSichSperrenUndFreigeben() {
        var (platz, _) = await Meldung();
        await Angemeldet();
        var nummer = Assert.Single(_dienst.Arbeitsplaetze.Liste()).Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await Absenden(_browser, "/kunden/1/einstellungen", "/kunden/1/einstellungen?handler=Sperren", ("platz", nummer), ("sperren", "true"));
        Assert.Equal(HttpStatusCode.Unauthorized, (await platz.GetAsync("/api/v1/info")).StatusCode);
        await Absenden(_browser, "/kunden/1/einstellungen", "/kunden/1/einstellungen?handler=Sperren", ("platz", nummer), ("sperren", "false"));
        Assert.Equal(HttpStatusCode.OK, (await platz.GetAsync("/api/v1/info")).StatusCode);
    }

    [Fact]
    public async Task BildWirdNeuGeschriebenUndNurBildpunkteBleiben() {
        var (platz, id) = await Meldung();
        byte[] mitAnhang = [.. Testbild.Png(), .. "<script>geheim</script>"u8];
        (await platz.PutAsync($"/api/v1/meldungen/{id}/screenshot", new ByteArrayContent(mitAnhang))).EnsureSuccessStatusCode();
        await Angemeldet();
        var antwort = await _browser.GetAsync($"/meldung/{id}/bild");
        var daten = await antwort.Content.ReadAsByteArrayAsync();
        Assert.Equal("image/png", antwort.Content.Headers.ContentType!.MediaType);
        Assert.Equal(-1, daten.AsSpan().IndexOf("geheim"u8));
        using var bild = SKBitmap.Decode(daten);
        Assert.Equal((40, 20, SKColors.Red, SKColors.White), (bild.Width, bild.Height, bild.GetPixel(5, 5), bild.GetPixel(30, 5)));
    }

    [Fact]
    public async Task RiesigesOderKaputtesBildWirdVorDemEntpackenAbgelehnt() {
        var (platz, id) = await Meldung();
        // Nur Kopfdaten: behauptet 60000 x 60000 Bildpunkte.
        var bombe = Testbild.Png();
        bombe[18] = bombe[22] = 0xEA;
        bombe[19] = bombe[23] = 0x60;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bombe.AsSpan(29), Testbild.Crc32(bombe.AsSpan(12, 17)));
        async Task<HttpStatusCode> Senden(byte[] b) =>
            (await platz.PutAsync($"/api/v1/meldungen/{id}/screenshot", new ByteArrayContent(b))).StatusCode;
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await Senden(bombe));
        Assert.Equal(HttpStatusCode.BadRequest, await Senden([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3]));
        Assert.Equal(HttpStatusCode.BadRequest, await Senden("GIF89a"u8.ToArray()));
    }

    [Theory]
    [InlineData("+49 (0)331 12-34", "tel:+493311234")]
    [InlineData("0331 1234", "tel:03311234")]
    [InlineData("12", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData(null, null)]
    public void TelefonlinkEnthaeltNurZiffern(string? nummer, string? link) => Assert.Equal(link, Ansicht.Telefonlink(nummer));
}
