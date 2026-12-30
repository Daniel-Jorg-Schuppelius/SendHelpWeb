using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace SendHelp.Server.Tests;

public sealed class ZugriffsprotokollTests : Webtest {
    private string Ordner => Path.Combine(Path.GetDirectoryName(_dienst.Datenbankpfad)!, "protokoll");

    private string[] Zeilen() => [.. Directory.GetFiles(Ordner).Order(StringComparer.Ordinal).SelectMany(File.ReadAllLines)];

    private Zugriffsprotokoll Neu(long hoechstens = 1000) =>
        new(Ordner, new Loeschfristen(), _dienst.Uhr, NullLogger<Zugriffsprotokoll>.Instance) { Hoechstens = hoechstens };

    private static DefaultHttpContext Anfrage(string pfad = "/", string? adresse = null) {
        var http = new DefaultHttpContext();
        http.Request.Method = "GET";
        http.Request.Path = pfad;
        http.Connection.RemoteIpAddress = adresse is null ? null : IPAddress.Parse(adresse);
        return http;
    }

    [Theory]
    [InlineData("203.0.113.1, 192.0.2.10", "203.0.113.1")]
    [InlineData("198.51.100.9, 203.0.113.1, 192.0.2.10", "203.0.113.1")] // Selbst Erfundenes steht vorn und zählt nicht.
    [InlineData("2001:db8::7, 192.0.2.10", "2001:db8::7")]
    public async Task HinterDemProxyStehtDerBesucher(string kette, string erwartet) {
        using var dienst = new Testdienst();
        dienst.Einstellungen["VertrauteProxys:0"] = "192.0.2.10";
        using var server = dienst.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter, VomEigenenRechner>()));
        var browser = server.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        browser.DefaultRequestHeaders.Add("X-Forwarded-For", kette);
        await browser.GetAsync("/anmelden");
        var datei = Assert.Single(Directory.GetFiles(Path.Combine(Path.GetDirectoryName(dienst.Datenbankpfad)!, "protokoll")));
        Assert.EndsWith($" {erwartet} GET /anmelden 200", Assert.Single(File.ReadAllLines(datei)), StringComparison.Ordinal);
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
    public async Task JedeAntwortStehtDrinAberKeineEingaben() {
        await Anmelden(_browser, "falsch", "000000");
        await Angemeldet();
        await _browser.GetAsync("/zeiten.csv?monat=geheim");
        await _browser.GetAsync("/gibt/es/nicht");
        await _dienst.CreateClient().GetAsync("/api/v1/info");
        var ende = Zeilen().Select(z => z.Split(' ', 3)[2]).ToArray();
        // Falsches Kennwort und Erfolg lassen sich am Ergebnis unterscheiden.
        Assert.Equal(["GET /anmelden 200", "POST /anmelden 200", "GET /anmelden 200", "POST /anmelden 302"], ende[..4]);
        Assert.Contains("GET /gibt/es/nicht 404 Daniel", ende); // Angemeldet steht dabei, wer es war.
        Assert.Contains("GET /api/v1/info 401", ende);
        Assert.Contains(ende, z => z.StartsWith("GET /zeiten.csv ", StringComparison.Ordinal));
        Assert.DoesNotContain(Zeilen(), z => z.Contains("geheim", StringComparison.Ordinal) || z.Contains("falsch", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OffeneLiveVerbindungStehtSofortDrin() {
        await Angemeldet();
        using var antwort = await _browser.GetAsync("/live", HttpCompletionOption.ResponseHeadersRead);
        Assert.Contains(Zeilen(), z => z.EndsWith("GET /live 200 Daniel", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ZeilenumbruchImPfadErzeugtKeineFremdeZeile() {
        foreach (var anfrage in new[] { Anfrage("/a\n2027-01-11 1.2.3.4 GET /b 200", "::ffff:203.0.113.5"), Anfrage("/" + new string('x', 500)) }) {
            await Assert.ThrowsAsync<InvalidOperationException>(() => Neu().Mitschreiben(anfrage, _ => throw new InvalidOperationException()));
        }
        Assert.Equal(2, Zeilen().Length);
        Assert.Contains(" 203.0.113.5 GET /a%0A2027", Zeilen()[0], StringComparison.Ordinal);
        Assert.EndsWith("x 500", Zeilen()[1], StringComparison.Ordinal);
        Assert.True(Zeilen()[1].Length < 260);
    }

    [Fact]
    public async Task VollesOderGesperrtesProtokollHaeltDenDienstNichtAuf() {
        for (var i = 0; i < 100; i++) {
            await Neu().Mitschreiben(Anfrage(), _ => throw new OperationCanceledException()).ContinueWith(_ => { }, TaskScheduler.Default);
        }
        Assert.InRange(new FileInfo(Directory.GetFiles(Ordner).Single()).Length, 1000, 1100);

        Directory.Delete(Ordner, recursive: true);
        await File.WriteAllTextAsync(Ordner, "Eine Datei, wo der Ordner hingehört");
        Assert.Equal(HttpStatusCode.OK, (await _browser.GetAsync("/anmelden")).StatusCode);
    }

    [Fact]
    public async Task KeinEintragWirdAelterAlsDreissigTage() {
        await _browser.GetAsync("/anmelden");
        var fremd = Path.Combine(Ordner, "zugriff-notiz.log");
        await File.WriteAllTextAsync(fremd, "");
        var protokoll = _dienst.Services.GetRequiredService<Zugriffsprotokoll>();
        _dienst.Uhr.Jetzt += TimeSpan.FromDays(28);
        Assert.Equal(0, protokoll.Aufraeumen());
        _dienst.Uhr.Jetzt += TimeSpan.FromDays(1);
        await _browser.GetAsync("/anmelden");
        Assert.Equal(1, protokoll.Aufraeumen());
        Assert.Single(Zeilen()); // Der neue Tag bleibt.
        Assert.True(File.Exists(fremd));
    }
}
