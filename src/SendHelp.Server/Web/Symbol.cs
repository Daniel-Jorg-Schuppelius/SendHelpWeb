using System.Collections.Frozen;
using Microsoft.AspNetCore.Html;

namespace SendHelp.Server.Web;

/// <summary>Die Strichsymbole der Oberfläche. Daneben steht immer Text, deshalb überspringen Vorleser sie.</summary>
public static class Symbol {
    private static readonly FrozenDictionary<string, string> Striche = new Dictionary<string, string> {
        ["suche"] = "<circle cx=\"11\" cy=\"11\" r=\"7\"/><path d=\"M16 16l5 5\"/>",
        ["haus"] = "<path d=\"M4 11l8-7 8 7v9h-5v-6H9v6H4z\"/>",
        ["eingang"] = "<path d=\"M4 13V5h16v8M4 13v6h16v-6M4 13h5l1 2h4l1-2h5\"/>",
        ["chat"] = "<path d=\"M4 5h16v11H9l-5 4z\"/>",
        ["kalender"] = "<path d=\"M4 6h16v14H4zM4 10h16M8 3v4M16 3v4\"/>",
        ["person"] = "<circle cx=\"12\" cy=\"8\" r=\"4\"/><path d=\"M4 21c0-4 3.5-6 8-6s8 2 8 6\"/>",
        ["computer"] = "<path d=\"M3 5h18v11H3zM9 20h6M12 16v4\"/>",
        ["uhr"] = "<circle cx=\"12\" cy=\"12\" r=\"9\"/><path d=\"M12 7v5l3 2\"/>",
        ["saeulen"] = "<path d=\"M4 20V11M10 20V4M16 20v-7M21 20H3\"/>",
        ["regler"] = "<path d=\"M4 7h9M19 7h1M4 17h1M11 17h9\"/><circle cx=\"16\" cy=\"7\" r=\"3\"/><circle cx=\"8\" cy=\"17\" r=\"3\"/>",
        ["warnung"] = "<path d=\"M12 4l9 16H3zM12 10v4M12 17v.5\"/>",
        ["telefon"] = "<path d=\"M6 3h4l1.5 5-2.5 2c1 2.5 2.5 4 5 5l2-2.5 5 1.5v4c0 1.5-1 2-2 2C10 20 4 13 4 5c0-1 .5-2 2-2z\"/>",
        ["mail"] = "<path d=\"M3 6h18v13H3zM3 7l9 7 9-7\"/>",
        ["fern"] = "<path d=\"M3 5h18v11H3zM9 20h6M9.5 8l5 2.5-5 2.5z\"/>",
        ["plus"] = "<path d=\"M12 5v14M5 12h14\"/>",
        ["glocke"] = "<path d=\"M6 16V11a6 6 0 0 1 12 0v5l2 2H4zM10 21h4\"/>",
        ["haken"] = "<path d=\"M5 12.5l4.5 4.5L19 7.5\"/>",
        ["ort"] = "<path d=\"M12 21c-5-6-7-9-7-12a7 7 0 0 1 14 0c0 3-2 6-7 12z\"/><circle cx=\"12\" cy=\"9\" r=\"2.5\"/>",
        ["einklappen"] = "<path d=\"M4 5h16v14H4zM9 5v14M16 9l-3 3 3 3\"/>",
        ["blatt"] = "<path d=\"M5 3h10l4 4v14H5zM9 12h6M9 16h6\"/>",
    }.ToFrozenDictionary();

    /// <summary>Das Logo, dieselbe Datei wie im Reiter des Browsers. Dort stehen die Ringe, in der Seite dreht sie das Stylesheet.</summary>
    public static IHtmlContent Logo { get; } = LogoLesen();

    private static HtmlString LogoLesen() {
        using var leser = new StreamReader(typeof(Symbol).Assembly.GetManifestResourceStream("symbol.svg")!);
        return new HtmlString(leser.ReadToEnd());
    }

    public static IHtmlContent Zeichnen(string name, string klasse = "size-4") =>
        new HtmlString($"<svg viewBox=\"0 0 24 24\" class=\"symbol {klasse}\" aria-hidden=\"true\">{Striche[name]}</svg>");
}
