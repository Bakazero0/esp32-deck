using Avalonia.Controls;
using Avalonia.Interactivity;

namespace EspDeck.App;

public partial class FeedbackWindow : Window
{
    private FeedbackViewModel? ViewModel => DataContext as FeedbackViewModel;

    public FeedbackWindow() => InitializeComponent();

    private async void OnSend(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.SendAsync();
    }

    private void OnMail(object? sender, RoutedEventArgs e) => ViewModel?.SendByMail();

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
