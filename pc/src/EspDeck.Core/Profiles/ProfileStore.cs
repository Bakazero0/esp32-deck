using System.Text.Json;
using System.Text.Json.Serialization;
using EspDeck.Core.Icons;
using EspDeck.Core.Protocol;
using SkiaSharp;

namespace EspDeck.Core.Profiles;

/// <summary>Lecture et écriture du profil dans le dossier de l'application.</summary>
public sealed class ProfileStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        AllowOutOfOrderMetadataProperties = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public string Folder { get; }
    public string ProfilePath => Path.Combine(Folder, "profile.json");

    public ProfileStore(string? folder = null)
    {
        Folder = folder ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "EspDeck");
        Directory.CreateDirectory(Folder);
    }

    /// <summary>Charge le profil ; en crée un par défaut au premier lancement.</summary>
    public Profile Load()
    {
        if (!File.Exists(ProfilePath))
        {
            var profile = DefaultProfile.Create();
            Save(profile);
            return profile;
        }
        return Deserialize(File.ReadAllText(ProfilePath));
    }

    public static string Serialize(Profile profile) => JsonSerializer.Serialize(profile, Json);

    public static Profile Deserialize(string json)
    {
        var profile = JsonSerializer.Deserialize<Profile>(json, Json)
                      ?? throw new InvalidDataException("profil vide");
        profile.Normalize();
        return profile;
    }

    /// <summary>Met de côté un profil illisible ; le prochain <see cref="Load"/> en créera un neuf.</summary>
    public string SetAside()
    {
        var target = Path.Combine(Folder, $"profile-illisible-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        File.Move(ProfilePath, target);
        return target;
    }

    /// <summary>Copie une image dans le dossier du profil, réduite à la taille utile. Renvoie son chemin.</summary>
    public string ImportIcon(string sourcePath)
    {
        using var bitmap = IconRenderer.Render(sourcePath, 256);
        return SaveIcon(bitmap, Path.GetFileNameWithoutExtension(sourcePath));
    }

    /// <summary>Enregistre une icône dans le dossier du profil. Renvoie son chemin.</summary>
    public string SaveIcon(SKBitmap bitmap, string title)
    {
        title = string.Concat(title.Split(Path.GetInvalidFileNameChars()));
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var bytes = png.ToArray();
        var folder = Directory.CreateDirectory(Path.Combine(Folder, "icons")).FullName;
        var name = $"{title}-{DeckClient.Sha256Hex(bytes)[..8]}.png";
        var target = Path.Combine(folder, name);
        File.WriteAllBytes(target, bytes);
        return target;
    }

    public void Save(Profile profile)
    {
        var tmp = ProfilePath + ".tmp";
        File.WriteAllText(tmp, Serialize(profile));
        File.Move(tmp, ProfilePath, overwrite: true);
    }
}
