using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;

namespace SendHelp.Server.Tests;

/// <summary>Die Seite „Betreuer“: Zugänge anlegen, ändern, zurücksetzen und löschen.</summary>
public sealed partial class BetreuerWebTests : Webtest {
    private T Dienst<T>() where T : notnull => _dienst.Services.GetRequiredService<T>();

    private void Spaeter() => _dienst.Uhr.Jetzt += TimeSpan.FromMinutes(1); // Ein Einmalcode gilt nur einmal.

    [GeneratedRegex("<code>([A-Z2-9]{4}(?:-[A-Z2-9]{4}){4})</code>.*?<code>([A-Z2-7]{16,})</code>", RegexOptions.Singleline)]
    private static partial Regex Zugangsdaten();

    private static async Task<string> Text(HttpResponseMessage antwort) => WebUtility.HtmlDecode(await antwort.Content.ReadAsStringAsync());

    private Task<HttpResponseMessage> AnmeldenAls(HttpClient browser, string name, string kennwort, string geheimnis) =>
        Absenden(browser, "/anmelden", "/anmelden", ("name", name), ("kennwort", kennwort),
            ("code", Totp.Code(Base32(geheimnis), Totp.Schritt(_dienst.Uhr.Jetzt))), ("zurueck", ""));

    [Fact]
    public async Task EinNeuerBetreuerEntstehtNurMitEinmalcodeUndKannSichDannAnmelden() {
        await Angemeldet();
        var seite = await Text(await _browser.GetAsync("/betreuer"));
        Assert.Contains("Daniel", seite, StringComparison.Ordinal);
        Assert.DoesNotContain("/loeschen/betreuer/1", seite, StringComparison.Ordinal); // Sich selbst löscht niemand.
        Assert.Contains("href=\"/betreuer\"", await Text(await _browser.GetAsync("/verwaltung")), StringComparison.Ordinal);

        Spaeter();
        Assert.Contains("Einmalcode stimmt nicht", await Text(await Absenden(_browser, "/betreuer", "/betreuer?handler=Anlegen", ("name", "Anna"), ("code", "000000"))), StringComparison.Ordinal);
        Assert.Contains("gibt es schon", await Text(await Absenden(_browser, "/betreuer", "/betreuer?handler=Anlegen", ("name", "Daniel"), ("code", Code()))), StringComparison.Ordinal);
        Assert.Single(Dienst<Anmeldung>().Liste());

        Spaeter();
        var angelegt = await Text(await Absenden(_browser, "/betreuer", "/betreuer?handler=Anlegen", ("name", " Anna "), ("code", Code())));
        var daten = Zugangsdaten().Match(angelegt);
        Assert.True(daten.Success, "Kennwort und Geheimnis stehen nach dem Anlegen auf der Seite.");
        Assert.Contains("otpauth://totp/SendHelp:Anna?secret=" + daten.Groups[2].Value, angelegt, StringComparison.Ordinal);
        Assert.Contains("/loeschen/betreuer/2", angelegt, StringComparison.Ordinal);
        // Danach stehen sie nirgends mehr.
        Assert.DoesNotContain(daten.Groups[1].Value, await Text(await _browser.GetAsync("/betreuer")), StringComparison.Ordinal);

        using var anna = Browser();
        Assert.Equal(HttpStatusCode.Redirect, (await AnmeldenAls(anna, "Anna", daten.Groups[1].Value, daten.Groups[2].Value)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anna.GetAsync("/leitstand")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await anna.GetAsync("/betreuer")).StatusCode); // Ohne das Häkchen ist sie kein Verwalter.
    }

    [Fact]
    public async Task NameUndAdresseLassenSichAendern() {
        Dienst<Anmeldung>().Anlegen("Anna");
        await Angemeldet();

        Assert.Equal(HttpStatusCode.Redirect, (await Absenden(_browser, "/betreuer", "/betreuer?handler=Speichern", ("id", "2"), ("name", " Anna Beispiel "), ("mail", "anna@example.org"))).StatusCode);
        Assert.Equal(new Betreuerkonto(2, "Anna Beispiel", "anna@example.org") { Verwalter = true }, Dienst<Anmeldung>().Lesen(2));

        Assert.Contains("gibt es schon", await Text(await Absenden(_browser, "/betreuer", "/betreuer?handler=Speichern", ("id", "2"), ("name", "Daniel"), ("mail", ""))), StringComparison.Ordinal);
        Assert.Contains("E-Mail-Adresse stimmt nicht", await Text(await Absenden(_browser, "/betreuer", "/betreuer?handler=Speichern", ("id", "2"), ("name", "Anna"), ("mail", "quatsch"))), StringComparison.Ordinal);
        Assert.Contains("Bitte einen Namen", await Text(await Absenden(_browser, "/betreuer", "/betreuer?handler=Speichern", ("id", "2"), ("name", " "), ("mail", ""))), StringComparison.Ordinal);
        Assert.Equal("Anna Beispiel", Dienst<Anmeldung>().Lesen(2)!.Name);

        // Der eigene Name: Die Sitzung bleibt, die Seite nennt den neuen.
        await Absenden(_browser, "/betreuer", "/betreuer?handler=Speichern", ("id", "1"), ("name", "Daniel S."), ("mail", ""));
        Assert.Contains("Daniel S.", await Text(await _browser.GetAsync("/betreuer")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ZuruecksetzenVergibtNeueZugangsdatenUndBeendetDieSitzungen() {
        var alt = Dienst<Anmeldung>().Anlegen("Anna");
        using var anna = Browser();
        Assert.Equal(HttpStatusCode.Redirect, (await AnmeldenAls(anna, "Anna", alt.Kennwort, alt.Geheimnis)).StatusCode);
        await Angemeldet();

        Spaeter();
        Assert.Contains("Einmalcode stimmt nicht", await Text(await Absenden(_browser, "/betreuer", "/betreuer?handler=Zuruecksetzen", ("id", "2"), ("code", "000000"))), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await anna.GetAsync("/betreuer")).StatusCode);

        var neu = Zugangsdaten().Match(await Text(await Absenden(_browser, "/betreuer", "/betreuer?handler=Zuruecksetzen", ("id", "2"), ("code", Code()))));
        Assert.True(neu.Success);
        Assert.NotEqual(alt.Kennwort, neu.Groups[1].Value);

        Assert.Equal(HttpStatusCode.Redirect, (await anna.GetAsync("/betreuer")).StatusCode); // Annas Sitzung ist beendet.
        Spaeter();
        Assert.Equal(HttpStatusCode.OK, (await AnmeldenAls(anna, "Anna", alt.Kennwort, alt.Geheimnis)).StatusCode); // Das alte Kennwort gilt nicht mehr.
        Assert.Equal(HttpStatusCode.Redirect, (await AnmeldenAls(anna, "Anna", neu.Groups[1].Value, neu.Groups[2].Value)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _browser.GetAsync("/betreuer")).StatusCode); // Daniels Sitzung bleibt.
        Assert.Equal(HttpStatusCode.NotFound, (await Absenden(_browser, "/betreuer", "/betreuer?handler=Zuruecksetzen", ("id", "99"), ("code", "000000"))).StatusCode);
    }

    [Fact]
    public async Task EinGeloeschterBetreuerKommtNichtMehrHereinUndSeineZeitenBleiben() {
        _dienst.Kundencodes.KundeAnlegen("Muster");
        var zugang = Dienst<Anmeldung>().Anlegen("Anna");
        using var anna = Browser();
        await AnmeldenAls(anna, "Anna", zugang.Kennwort, zugang.Geheimnis);
        Dienst<Zeiten>().Eintragen(1, null, new DateOnly(2027, 1, 11), 30, "Drucker", null, 2);
        _dienst.Empfaengerzugaenge.Anlegen("Lager", 2);
        await Angemeldet();

        Assert.Contains("Anna", await Text(await _browser.GetAsync("/loeschen/betreuer/2")), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await _browser.GetAsync("/loeschen/betreuer/1")).StatusCode); // Sich selbst nicht.
        Spaeter();
        Assert.Contains("Einmalcode stimmt nicht", await Text(await Absenden(_browser, "/loeschen/betreuer/2", "/loeschen/betreuer/2", ("name", "Anna"), ("code", "000000"))), StringComparison.Ordinal);
        Assert.Equal(2, Dienst<Anmeldung>().Liste().Count);

        var antwort = await Absenden(_browser, "/loeschen/betreuer/2", "/loeschen/betreuer/2", ("name", "Anna"), ("code", Code()));
        Assert.Equal("/betreuer", antwort.Headers.Location!.OriginalString);
        Assert.Equal(["Daniel"], Dienst<Anmeldung>().Liste().Select(b => b.Name));
        Assert.Equal(HttpStatusCode.Redirect, (await anna.GetAsync("/betreuer")).StatusCode);

        var zeit = Assert.Single(Dienst<Zeiten>().NichtAbgerechnet());
        Assert.Equal((30, null, null), (zeit.Minuten, zeit.BetreuerId, zeit.Betreuer));
        Assert.Null(_dienst.Empfaengerzugaenge.Liste().Single().BetreuerId);
        Assert.False(Dienst<Anmeldung>().Loeschen(1)); // Der letzte Betreuer bleibt, auch am Speicher vorbei.
    }
}
