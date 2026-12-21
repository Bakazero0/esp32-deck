namespace EspDeck.Core.Diagnostics;

/// <summary>
/// Compare les positions touchées aux cibles de la mire (1 à 4, dans le sens des aiguilles d'une montre depuis le
/// coin en haut à gauche) et devine le défaut du tactile : axes inversés ou échangés, décalage.
/// </summary>
public static class TouchCheck
{
    public const int Size = 480;

    /// <summary>Centres des cibles, comme le firmware les dessine.</summary>
    public static readonly (int X, int Y)[] Targets = [(40, 40), (440, 40), (440, 440), (40, 440)];

    private const int Tolerance = 70;

    private static readonly (string Name, Func<int, int, (int, int)> Map)[] Transforms =
    [
        ("correct", (x, y) => (x, y)),
        ("axe horizontal inversé (gauche ↔ droite)", (x, y) => (Size - x, y)),
        ("axe vertical inversé (haut ↔ bas)", (x, y) => (x, Size - y)),
        ("les deux axes inversés (image retournée)", (x, y) => (Size - x, Size - y)),
        ("axes échangés", (x, y) => (y, x)),
        ("axes échangés, puis horizontal inversé", (x, y) => (Size - y, x)),
        ("axes échangés, puis vertical inversé", (x, y) => (y, Size - x)),
        ("axes échangés et inversés", (x, y) => (Size - y, Size - x)),
    ];

    /// <summary>Verdict en une phrase, avec l'écart le plus grand en pixels.</summary>
    public static string Analyze(IReadOnlyList<(int X, int Y)> touches)
    {
        if (touches.Count < Targets.Length) return $"test incomplet ({touches.Count} cible(s) touchée(s) sur {Targets.Length})";
        var best = Transforms
            .Select(t => (t.Name, Error: Targets.Zip(touches, (target, touch) =>
            {
                var (x, y) = t.Map(touch.X, touch.Y);
                return Math.Sqrt(Math.Pow(x - target.X, 2) + Math.Pow(y - target.Y, 2));
            }).Max()))
            .MinBy(t => t.Error);
        int error = (int)Math.Round(best.Error);
        if (best.Error > Tolerance)
            return $"positions incohérentes (écart d'au moins {error} px) : tactile décalé, mal étalonné ou mauvais ordre de touche";
        return best.Name == "correct" ? $"tactile correct (écart maximal {error} px)" : $"{best.Name} (écart {error} px une fois corrigé)";
    }
}
