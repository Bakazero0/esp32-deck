using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace EspDeck.App;

public partial class DiagnosticWindow : Window
{
    private DiagnosticViewModel? ViewModel => DataContext as DiagnosticViewModel;

    public DiagnosticWindow()
    {
        InitializeComponent();
        Closing += (_, _) => ViewModel?.Abort();
    }

    private async void OnStart(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.RunAsync();
    }

    private void OnColors(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string answer }) ViewModel?.AnswerColors(answer);
    }

    private void OnSkipTouch(object? sender, RoutedEventArgs e) => ViewModel?.SkipTouch();

    private void OnSave(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        try
        {
            vm.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            vm.SavedText = $"Enregistrement impossible : {ex.Message}. Utilisez « Copier ».";
        }
    }

    private void OnMail(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        try
        {
            vm.SendByMail();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            vm.SavedText = $"Enregistrement impossible : {ex.Message}. Utilisez « Copier ».";
        }
    }

    private async void OnSend(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) await vm.SendAsync();
    }

    private async void OnCopy(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm && Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(vm.ReportText);
            vm.SavedText = "Rapport copié : collez-le dans un message.";
        }
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();
}
