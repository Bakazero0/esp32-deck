using System.Text.Json;
using System.Text.Json.Serialization;

namespace EspDeck.Core.Diagnostics;

/// <summary>
/// Ce que le firmware peut mesurer d'une carte. L'écran ne se détecte pas : deux cartes de même signature
/// peuvent avoir des écrans différents, ce sont les tests guidés qui tranchent.
/// </summary>
public sealed record BoardSignature(string Chip, int FlashMb, int PsramMb, string Touch)
{
    /// <summary>Signature tirée de la réponse du firmware à DIAG ; null si elle est illisible.</summary>
    public static BoardSignature? FromDiag(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("chip", out var chip) || !root.TryGetProperty("mem", out var mem)) return null;
            long Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.TryGetInt64(out var n) ? n : 0;
            string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

            string touch = "aucun";
            if (root.TryGetProperty("touch", out var t) && Num(t, "addr") != 0)
                touch = $"GT911 {Str(t, "id").TrimEnd('?').Trim()}".TrimEnd();
            return new BoardSignature(Str(chip, "model"), Megabytes(Num(mem, "flash")), Megabytes(Num(mem, "psram")), touch);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Taille de la puce mémoire en Mo : la PSRAM de 8 Mo se présente avec ~7,3 Mo utilisables.</summary>
    private static int Megabytes(long bytes)
    {
        if (bytes <= 0) return 0;
        int mb = 1;
        while (mb * 1024L * 1024 < bytes) mb *= 2;
        return mb;
    }

    /// <summary>Ce qui diffère d'une autre signature, en phrases.</summary>
    public List<string> DifferencesFrom(BoardSignature other)
    {
        var diffs = new List<string>();
        if (!string.Equals(Chip, other.Chip, StringComparison.OrdinalIgnoreCase)) diffs.Add($"puce {Chip} au lieu de {other.Chip}");
        if (FlashMb != other.FlashMb) diffs.Add($"flash {FlashMb} Mo au lieu de {other.FlashMb} Mo");
        if (PsramMb != other.PsramMb) diffs.Add($"PSRAM {PsramMb} Mo au lieu de {other.PsramMb} Mo");
        if (!string.Equals(Touch, other.Touch, StringComparison.OrdinalIgnoreCase)) diffs.Add($"tactile « {Touch} » au lieu de « {other.Touch} »");
        return diffs;
    }

    public string ToJson() => JsonSerializer.Serialize(this, BoardCatalog.Json);

    /// <summary>Relit <see cref="ToJson"/> ; null si le texte n'est pas une signature.</summary>
    public static BoardSignature? FromJson(string json)
    {
        try
        {
            var signature = JsonSerializer.Deserialize<BoardSignature>(json, BoardCatalog.Json);
            return signature is { Chip: not null, Touch: not null } ? signature : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Carte de la liste des cartes compatibles (docs/cartes.json).</summary>
public sealed record KnownBoard(string Id, string Name, string Status, string Added, string? Notes, BoardSignature Signature)
{
    public bool IsValidated => Status == "validee";
}

/// <summary>Où en est une carte par rapport à la liste, et ce qu'il faut en faire.</summary>
public sealed record BoardVerdict(string Summary, bool NeedsDeclaration, KnownBoard? Board);

/// <summary>
/// Liste des cartes compatibles. Une copie est livrée avec le logiciel ; la liste à jour est lue sur GitHub,
/// pour qu'une carte ajoutée soit reconnue sans attendre une nouvelle version.
/// </summary>
public static class BoardCatalog
{
    public const string FileName = "cartes.json";
    public static readonly Uri Online = new("https://raw.githubusercontent.com/Bakazero0/esp32-deck/main/docs/cartes.json");

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record CatalogFile(List<KnownBoard>? Boards);

    public static IReadOnlyList<KnownBoard> Parse(string json)
    {
        var file = JsonSerializer.Deserialize<CatalogFile>(json, Json);
        return (file?.Boards ?? []).Where(b => b is { Id: not null, Name: not null, Signature: { Chip: not null, Touch: not null } }).ToList();
    }

    public static IReadOnlyList<KnownBoard> Embedded()
    {
        using var stream = typeof(BoardCatalog).Assembly.GetManifestResourceStream(FileName)
                           ?? throw new InvalidOperationException($"{FileName} manque dans le logiciel");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Liste à jour si GitHub répond vite, sinon celle livrée avec le logiciel.</summary>
    public static async Task<IReadOnlyList<KnownBoard>> LoadAsync(HttpClient http, Uri? url = null, CancellationToken ct = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var boards = Parse(await http.GetStringAsync(url ?? Online, timeout.Token));
            if (boards.Count > 0) return boards;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException)
        {
            // hors ligne : la copie livrée suffit
        }
        return Embedded();
    }

    /// <summary>
    /// Compare la carte à la liste. <paramref name="testsPassed"/> : couleurs et tactile corrects ; null si les tests
    /// n'ont pas été faits jusqu'au bout.
    /// </summary>
    public static BoardVerdict Judge(IReadOnlyList<KnownBoard> boards, BoardSignature signature, bool? testsPassed)
    {
        var same = boards.FirstOrDefault(b => b.IsValidated && signature.DifferencesFrom(b.Signature).Count == 0)
                   ?? boards.FirstOrDefault(b => signature.DifferencesFrom(b.Signature).Count == 0);
        if (same is not null)
        {
            var state = same.IsValidated ? "compatible" : "dans la liste, pas encore validée";
            return testsPassed switch
            {
                true => new($"Carte reconnue : {same.Name} ({state}). Tests guidés réussis.", !same.IsValidated, same),
                false => new($"Carte qui ressemble à {same.Name} ({state}), mais les tests guidés échouent : " +
                             "sans doute un autre écran ou un autre câblage du tactile.", true, same),
                null => new($"Carte qui ressemble à {same.Name} ({state}). Tests guidés incomplets : impossible de confirmer.", false, same),
            };
        }

        var closest = boards.OrderBy(b => signature.DifferencesFrom(b.Signature).Count).FirstOrDefault();
        var near = closest is null ? "" : $" La plus proche : {closest.Name} ({string.Join(", ", signature.DifferencesFrom(closest.Signature))}).";
        return testsPassed == true
            ? new("Carte pas encore dans la liste des cartes compatibles, mais les tests guidés sont réussis : " +
                  "envoyez ce rapport pour qu'elle y soit ajoutée." + near, true, null)
            : new("Carte pas encore dans la liste des cartes compatibles." + near, true, null);
    }
}
