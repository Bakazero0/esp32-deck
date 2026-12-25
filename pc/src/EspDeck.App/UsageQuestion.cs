using Avalonia.Controls;

namespace EspDeck.App;

/// <summary>La question posée une fois, au premier lancement, avant tout envoi.</summary>
public static class UsageQuestion
{
    public const string Title = "Aider SOSMika";

    public const string Text =
        "Pour savoir combien de personnes utilisent ESP32 Deck, le logiciel peut envoyer une fois par jour un signal anonyme à SOSMika :\n\n" +
        "•  un numéro tiré au hasard, qui ne dit pas qui vous êtes ;\n" +
        "•  la version du logiciel, de Windows et du firmware de la carte.\n\n" +
        "Rien d'autre : ni nom, ni profil, ni touches. Vous pourrez changer d'avis à tout moment dans le menu « ••• ».";

    public const string Yes = "Oui, avec plaisir";
    public const string No = "Non merci";

    /// <summary>Fenêtre fermée sans répondre : rien n'est envoyé, la question reviendra au prochain lancement.</summary>
    public static async Task AskAsync(Window owner, MainViewModel viewModel)
    {
        var choice = await MessageDialog.ShowAsync(owner, Title, Text, Yes, No);
        if (choice >= 0) viewModel.ShareUsage = choice == 0;
    }
}
