using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace SendHelp.Server.Web;

/// <summary>Die Kategorien, in die Betreuer Meldungen einordnen.</summary>
public sealed class KategorienModel(Kategorien kategorien, Aenderungen aenderungen) : PageModel {
    public IReadOnlyList<Kategorie> Liste { get; private set; } = [];
    public string? Fehler { get; private set; }
    public string? Name { get; private set; }

    public void OnGet() => Liste = kategorien.Liste();

    /// <param name="id">Null legt eine neue an.</param>
    public IActionResult OnPost(long? id, string? name) {
        var alt = id is { } da ? kategorien.Liste().Find(k => k.Id == da)?.Name : null;
        if ((Fehler = kategorien.Speichern(id, name)) is not null) {
            Name = id is null ? name : null;
            OnGet();
            return Page();
        }
        aenderungen.Von(User, id is null ? "Kategorie angelegt" : "Kategorie umbenannt", id is null ? name?.Trim() : $"{alt} heißt jetzt {name?.Trim()}");
        return RedirectToPage();
    }

    public IActionResult OnPostLoeschen(long id) {
        if (kategorien.Liste().Find(k => k.Id == id) is { } k && kategorien.Loeschen(id)) {
            aenderungen.Von(User, "Kategorie gelöscht", k.Name);
        }
        return RedirectToPage();
    }
}
