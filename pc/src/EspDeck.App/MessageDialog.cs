using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace EspDeck.App;

/// <summary>Question simple avec quelques boutons ; le premier est l'action principale, le dernier annule.</summary>
public static class MessageDialog
{
    /// <returns>Index du bouton choisi, ou -1 si la fenêtre est fermée.</returns>
    public static async Task<int> ShowAsync(Window owner, string title, string message, params string[] buttons)
    {
        int result = -1;
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right,
        };
        var dialog = new Window
        {
            Title = title,
            Icon = owner.Icon,
            SizeToContent = SizeToContent.WidthAndHeight,
            MinWidth = 380, MaxWidth = 620,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(24), Spacing = 22,
                Children = { new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, row },
            },
        };
        for (int i = 0; i < buttons.Length; i++)
        {
            int index = i;
            var button = new Button { Content = buttons[i], IsDefault = i == 0, IsCancel = i == buttons.Length - 1 };
            if (i == 0) button.Classes.Add("primary");
            button.Click += (_, _) =>
            {
                result = index;
                dialog.Close();
            };
            row.Children.Add(button);
        }
        await dialog.ShowDialog(owner);
        return result;
    }
}
