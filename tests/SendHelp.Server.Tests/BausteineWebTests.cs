using System.Net;
using SendHelp.Server.Vertrag;
using Microsoft.Extensions.DependencyInjection;

namespace SendHelp.Server.Tests;

public sealed class BausteineWebTests : Webtest {
    private Bausteine Bausteine => _dienst.Services.GetRequiredService<Bausteine>();
    private Meldungen Meldungen => _dienst.Services.GetRequiredService<Meldungen>();

    private async Task<string> Text(string seite) => WebUtility.HtmlDecode(await _browser.GetStringAsync(seite));

    private Task<HttpResponseMessage> Speichern(params (string, string)[] felder) =>
        Absenden(_browser, "/bausteine", "/bausteine?handler=Speichern", felder);

    private Guid Erledigt(long kunde, string problem, string notiz) {
        var id = Meldungen.SelbstAnlegen(kunde, null, Herkunft.Telefon, Dringlichkeit.Stoert, problem, null)!.Value;
        Meldungen.StatusSetzen(id, MeldungsStatus.Erledigt, null, null, Weg.Pc);
        Meldungen.NotizSetzen(id, notiz);
        _dienst.Uhr.Jetzt += TimeSpan.FromMinutes(1);
        return id;
    }

    [Fact]
    public async Task AnlegenAendernEinfuegenUndLoeschen() {
        var (_, id) = await Meldung();
        await Angemeldet();
        Assert.Contains("Textbausteine anlegen", await Text($"/meldung/{id}"), StringComparison.Ordinal);
        await Speichern(("art", "Antwort"), ("titel", "Behoben <b>"), ("text", "Alles \"gut\" <script>x</script>"));
        await Speichern(("art", "Loesung"), ("titel", "Treiber"), ("text", "Treiber neu installiert"));
        var roh = await _browser.GetStringAsync($"/meldung/{id}");
        Assert.DoesNotContain("<script>x", roh, StringComparison.Ordinal);
        var seite = WebUtility.HtmlDecode(roh);
        Assert.Equal(4, seite.Split("data-einfuegen=\"Alles").Length); // Unter beiden Hinweisfeldern und der Rückfrage.
        Assert.Equal(2, seite.Split("data-einfuegen=\"Treiber neu").Length); // Nur unter der Notiz.

        var nummer = Bausteine.Liste()[1].Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await Speichern(("id", nummer), ("art", "Loesung"), ("titel", "Treiber"), ("text", "Neuer Text"));
        Assert.Equal("Neuer Text", Bausteine.Liste()[1].Text);
        await Absenden(_browser, "/bausteine", "/bausteine?handler=Loeschen", ("id", nummer));
        Assert.Equal(Bausteinart.Antwort, Assert.Single(Bausteine.Liste()).Art);
    }

    [Fact]
    public async Task UngueltigesWirdAbgelehntUndBleibtImFormular() {
        await Angemeldet();
        await Speichern(("art", "Antwort"), ("titel", "Da"), ("text", "Text"));
        foreach (var (art, titel, text) in new[] {
                     ("Antwort", "", "Getippt"), ("Antwort", "Neu", " "), ("Antwort", "Da", "Getippt"), ("7", "Neu", "Getippt"),
                     ("Antwort", "Lang", new string('x', Grenzen.Hinweis + 1)), ("Antwort", new string('t', Bausteine.TitelZeichen + 1), "Getippt") }) {
            var antwort = WebUtility.HtmlDecode(await (await Speichern(("art", art), ("titel", titel), ("text", text))).Content.ReadAsStringAsync());
            Assert.Contains("role=\"alert\"", antwort, StringComparison.Ordinal);
            Assert.Contains(text, antwort, StringComparison.Ordinal);
        }
        Assert.Contains("gibt es nicht mehr", Bausteine.Speichern(99, Bausteinart.Antwort, "Weg", "Text"), StringComparison.Ordinal);
        Assert.Single(Bausteine.Liste());
        Assert.Null(Bausteine.Speichern(null, Bausteinart.Loesung, "Da", new string('x', Grenzen.Hinweis + 1))); // Eigene Art, eigene Länge.
    }

    [Fact]
    public async Task VorschlaegePassenUndUeberschreibenNichts() {
        await Angemeldet();
        Assert.Null(Bausteine.Speichern(null, Bausteinart.Antwort, "Behoben", "Meins"));
        for (var i = 0; i < 2; i++) {
            await Absenden(_browser, "/bausteine", "/bausteine?handler=Vorschlaege");
        }
        Assert.Equal(5, Bausteine.Liste().Count);
        Assert.Equal("Meins", Bausteine.Liste().Single(b => b.Titel == "Behoben").Text);
    }

    [Fact]
    public async Task AehnlicheMeldungenBringenIhreNotizMit() {
        await Meldung();
        _dienst.Kundencodes.KundeAnlegen("Andere");
        Erledigt(2, "Drucker druckt doppelt", "Duplex aus");
        Erledigt(1, "Der DRUCKER, wieder!", "Papierstau");
        Erledigt(2, "Drucker druckt alles doppelt", "duplex aus "); // Gleiche Notiz, zählt einmal.
        Erledigt(1, "Outlook geht nicht mehr", "Konto neu verbunden");
        var fremd = Meldungen.SelbstAnlegen(1, null, Herkunft.Mail, Dringlichkeit.Frage, "Drucker druckt doppelt", null)!.Value;
        Meldungen.NotizSetzen(fremd, "Noch offen");
        IEnumerable<string> Notizen(string text) => Bausteine.Aehnliche(Guid.NewGuid(), text, "Muster & Söhne", 5).Select(l => l.Notiz.Trim());
        Assert.Equal(["duplex aus", "Papierstau"], Notizen("Druckers druckt doppelt"));
        Assert.Equal(["Papierstau", "duplex aus"], Notizen("Drucker kaputt")); // Gleichstand: erst derselbe Kunde.
        Assert.Empty(Notizen("Es geht nicht mehr, bitte Hilfe"));
        Assert.Empty(Notizen("?!"));

        await Angemeldet();
        var seite = await Text($"/meldung/{fremd}");
        Assert.Contains("(2 ähnliche)", seite, StringComparison.Ordinal);
        Assert.Contains($"/bausteine?aus={fremd}", seite, StringComparison.Ordinal);
        Assert.Contains(">Noch offen</textarea>", await Text($"/bausteine?aus={fremd}"), StringComparison.Ordinal);
        Assert.Empty(Bausteine.Liste()); // Übernommen wird erst nach dem Durchsehen.

        _dienst.Zugangsloeschung.KundeLoeschen("Andere");
        Assert.Equal(["Papierstau"], Notizen("Drucker druckt doppelt"));
    }
}
