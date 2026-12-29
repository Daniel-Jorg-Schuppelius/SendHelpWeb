using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace SendHelp.Server.Tests;

/// <summary>Ein Browser vor dem echten Dienst, dazu ein Betreuer mit Kennwort und Einmalcodes.</summary>
public abstract partial class Webtest : IDisposable {
    private protected readonly Testdienst _dienst = new();
    private protected readonly HttpClient _browser;
    private protected readonly BetreuerZugang _zugang;

    protected Webtest() {
        _browser = Browser();
        _zugang = _dienst.Services.GetRequiredService<Anmeldung>().Anlegen("Daniel");
    }

    public void Dispose() {
        _dienst.Dispose();
        GC.SuppressFinalize(this);
    }

    protected HttpClient Browser() => _dienst.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex Formularschutz();

    protected static byte[] Base32(string text) {
        var (bits, wert, aus) = (0, 0, new List<byte>());
        foreach (var z in text) {
            wert = (wert << 5 | "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(z, StringComparison.Ordinal)) & 0xFFFF;
            if ((bits += 5) >= 8) {
                aus.Add((byte)(wert >> (bits -= 8)));
            }
        }
        return [.. aus];
    }

    protected string Code() => Totp.Code(Base32(_zugang.Geheimnis), Totp.Schritt(_dienst.Uhr.Jetzt));

    protected static async Task<HttpResponseMessage> Absenden(HttpClient browser, string seite, string ziel, params (string, string)[] felder) {
        var schutz = Formularschutz().Match(await browser.GetStringAsync(seite)).Groups[1].Value;
        return await browser.PostAsync(ziel, new FormUrlEncodedContent(
            felder.Append(("__RequestVerificationToken", schutz)).Select(f => KeyValuePair.Create(f.Item1, f.Item2))));
    }

    protected static Task<HttpResponseMessage> Anmelden(HttpClient browser, string kennwort, string code, string zurueck = "") =>
        Absenden(browser, "/anmelden", "/anmelden", ("name", "Daniel"), ("kennwort", kennwort), ("code", code), ("zurueck", zurueck));

    protected async Task Angemeldet() =>
        Assert.Equal(HttpStatusCode.Redirect, (await Anmelden(_browser, _zugang.Kennwort, Code())).StatusCode);

    protected async Task<(HttpClient Platz, Guid Id)> Meldung(string text = "Outlook öffnet sich nicht.", string? diagnose = null) {
        var platz = await _dienst.Arbeitsplatz(_dienst.Kundencodes.KundeAnlegen("Muster & Söhne"));
        var m = _dienst.Meldung(text: text) with { Diagnose = diagnose is null ? null : JsonElement.Parse(diagnose) };
        (await platz.Melden(m)).EnsureSuccessStatusCode();
        return (platz, m.Id);
    }
}
