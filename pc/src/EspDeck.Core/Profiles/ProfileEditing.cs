namespace EspDeck.Core.Profiles;

/// <summary>Modifications du profil qui touchent plusieurs pages à la fois.</summary>
public static class ProfileEditing
{
    /// <summary>Nom d'un dossier qui n'a pas encore été nommé.</summary>
    public const string DefaultFolderName = "Dossier";

    /// <summary>Identifiant court et unique (les retours d'état désignent une touche par son seul identifiant).</summary>
    public static string NewId(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..(prefix.Length + 9)];

    /// <summary>Répare un profil incomplet ou modifié à la main, pour que l'éditeur et l'appareil s'y retrouvent.</summary>
    public static void Normalize(this Profile profile)
    {
        profile.Pages ??= [];
        if (profile.Pages.Count == 0) profile.Pages.Add(new PageDef { Id = NewId("page"), Name = "Accueil" });
        if (profile.Grid != "3x3") profile.Grid = "4x3";
        profile.Brightness = Math.Clamp(profile.Brightness, 5, 100);

        // Un programme ne mène qu'à une seule page : la première qui le cite
        var linked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in profile.Pages)
        {
            page.Apps = page.Apps?.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()).Where(linked.Add).ToList();
            if (page.Apps is { Count: 0 }) page.Apps = null;
        }

        foreach (var page in profile.Pages)
        {
            page.Buttons ??= [];
            // Parent inconnu ou chaîne de parents qui tourne en rond : page principale
            var seen = new HashSet<PageDef> { page };
            for (var p = page; !string.IsNullOrEmpty(p.Parent);)
            {
                var parent = profile.FindPage(p.Parent);
                if (parent is null || !seen.Add(parent))
                {
                    page.Parent = null;
                    break;
                }
                p = parent;
            }
            if (page.Parent == "") page.Parent = null;
            foreach (var button in page.Buttons.Where(b => !string.IsNullOrEmpty(b.Nav) && profile.FindPage(b.Nav) is null))
                button.Nav = "";
        }
        foreach (var page in profile.Pages)
            foreach (var button in page.Buttons)
                if (profile.FolderPage(page, button) is { Name: DefaultFolderName } folder && button.Label.Length > 0)
                    folder.Name = button.Label;

        if (profile.FindPage(profile.StartPage) is null) profile.StartPage = profile.Pages[0].Id;
    }

    /// <summary>Sous-page ouverte par une touche dossier. Null si la touche mène à une page rangée ailleurs.</summary>
    private static PageDef? FolderPage(this Profile profile, PageDef page, ButtonDef button) =>
        button.Nav is null ? null : profile.Pages.FirstOrDefault(p => p.Id == button.Nav && p.Parent == page.Id);

    /// <summary>
    /// Change le libellé d'une touche. La sous-page qu'elle ouvre prend le même nom,
    /// sauf si on lui en a donné un autre. Renvoie la page renommée, ou null.
    /// </summary>
    public static PageDef? RenameButton(this Profile profile, PageDef page, ButtonDef button, string label)
    {
        var old = button.Label;
        button.Label = label;
        if (profile.FolderPage(page, button) is not { } folder || (folder.Name != old && folder.Name != DefaultFolderName)) return null;
        folder.Name = label;
        return folder;
    }

    public static PageDef? FindPage(this Profile profile, string? id) => profile.Pages.FirstOrDefault(p => p.Id == id);

    /// <summary>Pages dans l'ordre d'affichage : chaque page principale suivie de ses sous-pages.</summary>
    public static IEnumerable<(PageDef Page, int Depth)> PageTree(this Profile profile, string? parent = null, int depth = 0)
    {
        foreach (var page in profile.Pages.Where(p => p.Parent == parent))
        {
            yield return (page, depth);
            foreach (var child in profile.PageTree(page.Id, depth + 1)) yield return child;
        }
    }

    public static PageDef AddPage(this Profile profile, string name, string? parent = null)
    {
        var page = new PageDef { Id = NewId("page"), Name = name, Parent = parent };
        profile.Pages.Add(page);
        return page;
    }

    /// <summary>Supprime une page ; ses sous-pages remontent d'un niveau. La dernière page ne se supprime pas.</summary>
    public static void RemovePage(this Profile profile, PageDef page)
    {
        if (profile.Pages.Count < 2 || !profile.Pages.Remove(page)) return;
        foreach (var child in profile.Pages.Where(p => p.Parent == page.Id)) child.Parent = page.Parent;
        foreach (var button in profile.Pages.SelectMany(p => p.Buttons).Where(b => b.Nav == page.Id)) button.Nav = "";
        if (profile.StartPage == page.Id) profile.StartPage = profile.PageTree().First().Page.Id;
    }

    /// <summary>Page voisine de même niveau, avant (-1) ou après (+1).</summary>
    public static PageDef? Sibling(this Profile profile, PageDef page, int offset)
    {
        var siblings = profile.Pages.Where(p => p.Parent == page.Parent).ToList();
        return siblings.ElementAtOrDefault(siblings.IndexOf(page) + offset);
    }

    public static void MovePage(this Profile profile, PageDef page, int offset)
    {
        if (profile.Sibling(page, offset) is not { } other) return;
        int a = profile.Pages.IndexOf(page), b = profile.Pages.IndexOf(other);
        (profile.Pages[a], profile.Pages[b]) = (other, page);
    }

    /// <summary>
    /// Page de même niveau que <paramref name="page"/> à laquelle se rapporte <paramref name="target"/> :
    /// la cible elle-même, ou celle de ses ancêtres qui est sœur de la page. Null si aucune (autre branche, ou la page elle-même).
    /// </summary>
    public static PageDef? DropAnchor(this Profile profile, PageDef page, PageDef target)
    {
        for (var p = target; p is not null; p = profile.FindPage(p.Parent))
            if (p.Parent == page.Parent) return p == page ? null : p;
        return null;
    }

    /// <summary>Place une page juste avant ou juste après une page de même niveau (ses sous-pages la suivent).</summary>
    public static bool MovePageNear(this Profile profile, PageDef page, PageDef target, bool after)
    {
        if (target == page || target.Parent != page.Parent || !profile.Pages.Remove(page)) return false;
        profile.Pages.Insert(profile.Pages.IndexOf(target) + (after ? 1 : 0), page);
        return true;
    }

    /// <summary>Déplace une touche ; si la place est prise, les deux touches s'échangent.</summary>
    public static void MoveButton(this PageDef page, int from, int to)
    {
        var moved = page.Buttons.Where(b => b.Pos == from).ToList();
        var replaced = page.Buttons.Where(b => b.Pos == to).ToList();
        foreach (var b in moved) b.Pos = to;
        foreach (var b in replaced) b.Pos = from;
    }
}
