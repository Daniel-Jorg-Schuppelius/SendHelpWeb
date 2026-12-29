using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Html;

namespace SendHelp.Server.Web;

/// <param name="Saeulen">Senkrecht, für Zeiträume.</param>
/// <param name="Balken">Waagerecht, für lange Namen.</param>
/// <param name="Linie">Für Mittelwerte, bei denen eine Lücke etwas anderes ist als null.</param>
public enum Diagrammart { Saeulen, Balken, Linie }

/// <summary>
/// Legt die Zahlen für Chart.js an eine Zeichenfläche und schreibt sie darunter noch einmal als Tabelle. Die ist
/// für die Tastatur, für Vorleser und für Browser ohne Skript.
/// </summary>
public static class Diagramm {
    /// <param name="titel">Beschreibt das Bild für Vorleser, gefolgt von allen Werten.</param>
    /// <param name="anzeige">Wie ein Wert als Text dasteht.</param>
    /// <param name="flach">Für eine schmale Karte neben anderem.</param>
    public static IHtmlContent Zeichnen(Diagrammart art, string titel, IReadOnlyList<Punkt> punkte, Func<int, string> anzeige, bool flach = false) {
        string Wert(Punkt p) => p.Wert is not { } wert ? "keine Angabe" : p.Dringend > 0 ? $"{anzeige(wert)}, davon {p.Dringend} dringend" : anzeige(wert);
        string? Ziel(Punkt p) => p.Wert > 0 ? p.Ziel : null;
        var daten = JsonSerializer.Serialize(new {
            art = art.ToString().ToLowerInvariant(), titel,
            namen = punkte.Select(p => p.Name), beschreibungen = punkte.Select(p => p.Beschreibung), werte = punkte.Select(p => p.Wert),
            dringend = punkte.Select(p => p.Dringend), texte = punkte.Select(p => p.Wert is { } wert ? anzeige(wert) : "keine Angabe"), ziele = punkte.Select(Ziel),
        });
        var html = new StringBuilder("<figure class=\"diagramm\"><div class=\"zeichenflaeche").Append(flach ? " flach" : "")
            .Append(CultureInfo.InvariantCulture, $"\"><canvas role=\"img\" aria-label=\"{Text($"{titel}. {string.Join(", ", punkte.Select(p => $"{p.Beschreibung}: {Wert(p)}"))}")}\" data-diagramm=\"{Text(daten)}\"></canvas></div>")
            .Append("<details><summary>Als Tabelle</summary><table>");
        foreach (var p in punkte) {
            var (name, wert) = (Text(p.Beschreibung), Text(Wert(p)));
            html.Append(CultureInfo.InvariantCulture, $"<tr><th scope=\"row\">{(Ziel(p) is { } ziel ? $"<a href=\"{Text(ziel)}\" aria-label=\"{name}: {wert}\">{name}</a>" : name)}</th><td>{wert}</td></tr>");
        }
        return new HtmlString(html.Append("</table></details></figure>").ToString());
    }

    /// <summary>Wie voll ein Laufwerk ist. Der Wert steht daneben als Text, deshalb ist der Balken für Vorleser unsichtbar.</summary>
    public static IHtmlContent Belegt(Laufwerk l) => new HtmlString(string.Create(CultureInfo.InvariantCulture,
        $"<svg class=\"balken\" viewBox=\"0 0 100 6\" preserveAspectRatio=\"none\" aria-hidden=\"true\"><rect class=\"spur\" width=\"100\" height=\"6\"/><rect class=\"{(l.Knapp ? "dringend" : "wert")}\" width=\"{100 - l.Frei}\" height=\"6\"/></svg>"));

    private static string Text(string text) => WebUtility.HtmlEncode(text);
}
