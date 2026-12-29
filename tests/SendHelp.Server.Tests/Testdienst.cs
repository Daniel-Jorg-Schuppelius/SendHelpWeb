using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace SendHelp.Server.Tests;

public sealed class Testuhr : TimeProvider {
    // Ein Montag, 10:00 Uhr in Berlin.
    public DateTimeOffset Jetzt { get; set; } = new(2027, 1, 11, 9, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Jetzt;
}

/// <summary>
/// Der echte Dienst im Speicher, mit eigener Datenbankdatei und stellbarer Uhr je Test. Auch die Tests von SendHelp und GetHelp
/// benutzen diese Datei, aber mit ihren eigenen Datenklassen. Welche gelten, steht deshalb im Testprojekt.
/// </summary>
public sealed class Testdienst : WebApplicationFactory<Program> {
    private readonly string _ordner = Directory.CreateTempSubdirectory("sendhelp-test-").FullName;

    public Testuhr Uhr { get; } = new();
    public Dictionary<string, string> Einstellungen { get; } = new() { ["Grenzwerte:RegistrierungenJeMinute"] = "1000" };
    public string Datenbankpfad => Path.Combine(_ordner, "test.db");
    public Kunden Kunden => Services.GetRequiredService<Kunden>();
    public Kundencodes Kundencodes => Services.GetRequiredService<Kundencodes>();
    public Geraete Geraete => Services.GetRequiredService<Geraete>();
    public Arbeitsplaetze Arbeitsplaetze => Services.GetRequiredService<Arbeitsplaetze>();
    public Empfaengerzugaenge Empfaengerzugaenge => Services.GetRequiredService<Empfaengerzugaenge>();
    public Zugangsloeschung Zugangsloeschung => Services.GetRequiredService<Zugangsloeschung>();

    protected override void ConfigureWebHost(IWebHostBuilder builder) {
        builder.UseSetting("Datenbank", Datenbankpfad);
        foreach (var (name, wert) in Einstellungen) {
            builder.UseSetting(name, wert);
        }
        builder.ConfigureTestServices(s => s.AddSingleton<TimeProvider>(Uhr));
    }

    public HttpClient MitSchluessel(string schluessel) {
        var http = CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", schluessel);
        return http;
    }

    public async Task<HttpClient> Arbeitsplatz(string kundencode, string rechner = "PC-07") {
        var antwort = await CreateClient().PostAsJsonAsync("/api/v1/registrierung", new Registrierung(kundencode, rechner, "anna"));
        antwort.EnsureSuccessStatusCode();
        return MitSchluessel((await antwort.Content.ReadFromJsonAsync<RegistrierungAntwort>())!.Schluessel);
    }

    public HttpClient Empfaenger() => MitSchluessel(Empfaengerzugaenge.Anlegen("Büro"));

    public NeueMeldung Meldung(Dringlichkeit dringlichkeit = Dringlichkeit.Stoert, string text = "Outlook öffnet sich nicht.") =>
        new(Guid.NewGuid(), Uhr.Jetzt, dringlichkeit, text, "+49 331 0000000", null);

    protected override void Dispose(bool disposing) {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(_ordner)) {
            using (var db = new SqliteConnection($"Data Source={Datenbankpfad};Foreign Keys=True")) {
                SqliteConnection.ClearPool(db);
            }
            Directory.Delete(_ordner, recursive: true);
        }
    }
}

internal static class HttpErweiterungen {
    public static async Task<T> Lesen<T>(this Task<HttpResponseMessage> anfrage) {
        var antwort = await anfrage;
        Assert.True(antwort.IsSuccessStatusCode, $"{antwort.StatusCode}: {await antwort.Content.ReadAsStringAsync()}");
        return (await antwort.Content.ReadFromJsonAsync<T>())!;
    }

    public static Task<HttpResponseMessage> Melden(this HttpClient http, NeueMeldung m) => http.PostAsJsonAsync("/api/v1/meldungen", m);

    public static Task<HttpResponseMessage> Setzen(
        this HttpClient http, Guid id, MeldungsStatus status, DateTimeOffset? rueckrufUm = null, string? hinweis = null) =>
        http.PostAsJsonAsync($"/api/v1/betreuer/meldungen/{id}/status", new StatusAenderung(status, rueckrufUm, hinweis));

    public static Task<MeldungAuskunft> Auskunft(this HttpClient http, Guid id) =>
        http.GetAsync($"/api/v1/meldungen/{id}").Lesen<MeldungAuskunft>();

    public static Task<BetreuerListe> Liste(this HttpClient http, long seit = 0) =>
        http.GetAsync($"/api/v1/betreuer/meldungen?seit={seit}").Lesen<BetreuerListe>();
}
