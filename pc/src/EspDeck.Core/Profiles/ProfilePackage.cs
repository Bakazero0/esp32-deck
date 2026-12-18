using System.IO.Compression;
using EspDeck.Core.Icons;

namespace EspDeck.Core.Profiles;

/// <summary>Résultat d'un import : ce qui risque de ne pas marcher sur cet ordinateur.</summary>
/// <param name="MissingPrograms">Libellés des touches dont le programme n'existe pas ici.</param>
public sealed record ImportReport(Profile Profile, IReadOnlyList<string> MissingPrograms);

/// <summary>
/// Fichier .espdeck : une archive zip avec le profil et ses images, pour le passer d'un ordinateur à un autre.
/// Ni le mot de passe OBS ni la liaison Twitch n'en font partie : ils sont dans les réglages, pas dans le profil.
/// </summary>
public static class ProfilePackage
{
    public const string Extension = ".espdeck";

    private const string ProfileEntry = "profile.json";
    private const string IconFolder = "icons/";
    private const long MaxEntrySize = 8 * 1024 * 1024;
    private const string NotAProfile = "ce fichier ne contient pas de profil ESP32 Deck";

    /// <summary>Écrit le profil et les images qu'il utilise. Renvoie le nombre d'images introuvables (touches laissées sans image).</summary>
    public static int Export(Profile profile, string path)
    {
        var copy = ProfileStore.Deserialize(ProfileStore.Serialize(profile));
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // chemin d'origine → nom dans l'archive
        int missing = 0;

        var tmp = path + ".tmp";
        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            foreach (var button in copy.Pages.SelectMany(p => p.Buttons))
            {
                if (button.Icon is not { } icon || icon.StartsWith(IconRenderer.BuiltinPrefix, StringComparison.Ordinal)) continue;
                if (!names.TryGetValue(icon, out var name))
                {
                    if (!File.Exists(icon))
                    {
                        button.Icon = null;
                        missing++;
                        continue;
                    }
                    name = UniqueName(Path.GetFileName(icon), names.Values);
                    zip.CreateEntryFromFile(icon, IconFolder + name, CompressionLevel.Optimal);
                    names[icon] = name;
                }
                button.Icon = IconFolder + name;
            }
            using var writer = new StreamWriter(zip.CreateEntry(ProfileEntry).Open());
            writer.Write(ProfileStore.Serialize(copy));
        }
        File.Move(tmp, path, overwrite: true);
        return missing;
    }

    /// <summary>Lit un fichier .espdeck ; ses images sont copiées dans le dossier d'icônes de <paramref name="store"/>.</summary>
    /// <exception cref="InvalidDataException">Ce n'est pas un profil ESP32 Deck.</exception>
    public static ImportReport Import(string path, ProfileStore store)
    {
        Profile profile;
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.GetEntry(ProfileEntry) ?? throw new InvalidDataException(NotAProfile);
            profile = ProfileStore.Deserialize(ReadText(entry));

            var icons = Directory.CreateDirectory(Path.Combine(store.Folder, "icons")).FullName;
            foreach (var button in profile.Pages.SelectMany(p => p.Buttons))
            {
                if (button.Icon is not { } icon || !icon.StartsWith(IconFolder, StringComparison.Ordinal)) continue;
                // Seul le nom compte : rien ne sort du dossier d'icônes
                var name = Path.GetFileName(icon[IconFolder.Length..]);
                if (name.Length == 0 || zip.GetEntry(IconFolder + name) is not { Length: <= MaxEntrySize } image)
                {
                    button.Icon = null;
                    continue;
                }
                button.Icon = Extract(image, icons, name);
            }
        }
        catch (Exception e) when (e is InvalidDataException or System.Text.Json.JsonException or NotSupportedException
                                       && e.Message != NotAProfile)
        {
            throw new InvalidDataException("ce fichier n'est pas un profil ESP32 Deck lisible", e);
        }

        var missing = profile.Pages.SelectMany(p => p.Buttons)
            .Where(b => b.AllActions().Any(a => a is LaunchAction { Path: var program } && Path.IsPathFullyQualified(program) && !File.Exists(program)))
            .Select(b => b.Label.Length > 0 ? b.Label : "(sans nom)")
            .ToList();
        return new ImportReport(profile, missing);
    }

    /// <summary>Copie une image ; si une autre image porte déjà ce nom, la nouvelle en prend un autre.</summary>
    private static string Extract(ZipArchiveEntry image, string folder, string name)
    {
        using var buffer = new MemoryStream();
        using (var source = image.Open()) source.CopyTo(buffer);
        var bytes = buffer.ToArray();
        var target = Path.Combine(folder, name);
        for (int i = 2; File.Exists(target) && !File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes); i++)
            target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)}-{i}{Path.GetExtension(name)}");
        File.WriteAllBytes(target, bytes);
        return target;
    }

    private static string ReadText(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxEntrySize) throw new InvalidDataException("profil trop gros");
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }

    private static string UniqueName(string name, IEnumerable<string> taken)
    {
        var used = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!used.Contains(name)) return name;
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        for (int i = 2; ; i++)
            if (!used.Contains($"{stem}-{i}{ext}")) return $"{stem}-{i}{ext}";
    }
}
