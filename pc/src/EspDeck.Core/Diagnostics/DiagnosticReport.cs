using System.Text;

namespace EspDeck.Core.Diagnostics;

/// <summary>
/// Rapport texte à envoyer pour comprendre une carte qui marche mal. Rien de secret dedans : ni mot de passe,
/// ni jeton, ni contenu du profil ; le nom de la session Windows est masqué.
/// </summary>
public sealed class DiagnosticReport
{
    private readonly List<(string Title, List<string> Lines)> _sections = [];

    public void Add(string title, IEnumerable<string> lines) => _sections.Add((title, lines.ToList()));

    public void Add(string title, params string[] lines) => Add(title, (IEnumerable<string>)lines);

    public string ToText()
    {
        var text = new StringBuilder();
        text.AppendLine("ESP32 Deck — rapport de diagnostic");
        foreach (var (title, lines) in _sections)
        {
            text.AppendLine().AppendLine($"== {title} ==");
            foreach (var line in lines) text.AppendLine(line);
        }
        return Anonymize(text.ToString());
    }

    /// <summary>Remplace le dossier et le nom de la session Windows, qui apparaissent dans les chemins du journal.</summary>
    public static string Anonymize(string text)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 3) text = text.Replace(home, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        var user = Environment.UserName;
        if (user.Length >= 3) text = text.Replace(user, "<utilisateur>", StringComparison.OrdinalIgnoreCase);
        return text;
    }
}
