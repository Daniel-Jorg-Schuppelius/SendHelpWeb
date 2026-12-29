namespace SendHelp.Server;

public enum Bundesland {
    BadenWuerttemberg, Bayern, Berlin, Brandenburg, Bremen, Hamburg, Hessen, MecklenburgVorpommern, Niedersachsen, NordrheinWestfalen,
    RheinlandPfalz, Saarland, Sachsen, SachsenAnhalt, SchleswigHolstein, Thueringen,
}

/// <summary>Gesetzliche Feiertage, gerechnet statt gepflegt. Was nur in einzelnen Gemeinden gilt, fehlt.</summary>
public static class Feiertage {
    public static string Name(Bundesland land) => land switch {
        Bundesland.BadenWuerttemberg => "Baden-Württemberg",
        Bundesland.MecklenburgVorpommern => "Mecklenburg-Vorpommern",
        Bundesland.NordrheinWestfalen => "Nordrhein-Westfalen",
        Bundesland.RheinlandPfalz => "Rheinland-Pfalz",
        Bundesland.SachsenAnhalt => "Sachsen-Anhalt",
        Bundesland.SchleswigHolstein => "Schleswig-Holstein",
        Bundesland.Thueringen => "Thüringen",
        _ => land.ToString(),
    };

    public static string? Am(DateOnly tag, Bundesland land) => Im(tag.Year, land).Find(f => f.Tag == tag).Name;

    public static List<(DateOnly Tag, string Name)> Im(int jahr, Bundesland land) {
        var ostern = Ostersonntag(jahr);
        DateOnly Am(int monat, int tag) => new(jahr, monat, tag);
        var liste = new List<(DateOnly Tag, string Name)> {
            (Am(1, 1), "Neujahr"), (ostern.AddDays(-2), "Karfreitag"), (ostern.AddDays(1), "Ostermontag"), (Am(5, 1), "Tag der Arbeit"),
            (ostern.AddDays(39), "Christi Himmelfahrt"), (ostern.AddDays(50), "Pfingstmontag"), (Am(10, 3), "Tag der Deutschen Einheit"),
            (Am(12, 25), "1. Weihnachtstag"), (Am(12, 26), "2. Weihnachtstag"),
        };
        void Nur(DateOnly tag, string name, params ReadOnlySpan<Bundesland> laender) {
            if (laender.Contains(land)) {
                liste.Add((tag, name));
            }
        }
        Nur(Am(1, 6), "Heilige Drei Könige", Bundesland.BadenWuerttemberg, Bundesland.Bayern, Bundesland.SachsenAnhalt);
        Nur(Am(3, 8), "Frauentag", Bundesland.Berlin, Bundesland.MecklenburgVorpommern);
        Nur(ostern, "Ostersonntag", Bundesland.Brandenburg);
        Nur(ostern.AddDays(49), "Pfingstsonntag", Bundesland.Brandenburg);
        Nur(ostern.AddDays(60), "Fronleichnam", Bundesland.BadenWuerttemberg, Bundesland.Bayern, Bundesland.Hessen,
            Bundesland.NordrheinWestfalen, Bundesland.RheinlandPfalz, Bundesland.Saarland);
        Nur(Am(8, 15), "Mariä Himmelfahrt", Bundesland.Saarland);
        Nur(Am(9, 20), "Weltkindertag", Bundesland.Thueringen);
        Nur(Am(10, 31), "Reformationstag", Bundesland.Brandenburg, Bundesland.Bremen, Bundesland.Hamburg, Bundesland.MecklenburgVorpommern,
            Bundesland.Niedersachsen, Bundesland.Sachsen, Bundesland.SachsenAnhalt, Bundesland.SchleswigHolstein, Bundesland.Thueringen);
        Nur(Am(11, 1), "Allerheiligen", Bundesland.BadenWuerttemberg, Bundesland.Bayern, Bundesland.NordrheinWestfalen,
            Bundesland.RheinlandPfalz, Bundesland.Saarland);
        // Der Mittwoch vor dem 23. November.
        Nur(Am(11, 22).AddDays(-(((int)Am(11, 22).DayOfWeek - (int)DayOfWeek.Wednesday + 7) % 7)), "Buß- und Bettag", Bundesland.Sachsen);
        liste.Sort((a, b) => a.Tag.CompareTo(b.Tag));
        return liste;
    }

    /// <summary>Gaußsche Osterformel in der Fassung von Lichtenberg.</summary>
    private static DateOnly Ostersonntag(int jahr) {
        var k = jahr / 100;
        var m = 15 + (3 * k + 3) / 4 - (8 * k + 13) / 25;
        var s = 2 - (3 * k + 3) / 4;
        var a = jahr % 19;
        var d = (19 * a + m) % 30;
        var r = (d + a / 11) / 29;
        var og = 21 + d - r;
        var sz = 7 - (jahr + jahr / 4 + s) % 7;
        return new DateOnly(jahr, 3, 1).AddDays(og + 7 - (og - sz) % 7 - 1);
    }
}
