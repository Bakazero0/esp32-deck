using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using EspDeck.Core.Platform;

namespace EspDeck.App;

/// <summary>Réglages d'une action : appui normal, appui long ou étape d'une multi-action.</summary>
public partial class ActionEditor : UserControl
{
    private const string CapturePrompt = "Appuyez sur le raccourci…";

    private static readonly FilePickerFileType Programs = new("Programmes") { Patterns = ["*.exe", "*.bat", "*.cmd", "*.lnk"] };

    private ActionSlot? Slot => DataContext as ActionSlot;
    private MainViewModel? Main => TopLevel.GetTopLevel(this)?.DataContext as MainViewModel;

    public ActionEditor()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) => AppsButton.IsVisible = Main?.Apps is not null;
        // En descendant, pour que Tab, Espace ou Entrée soient capturés aussi
        CaptureButton.AddHandler(KeyDownEvent, OnCaptureKeyDown, RoutingStrategies.Tunnel);
        CaptureButton.LostFocus += (_, _) => CaptureButton.IsChecked = false;
        CaptureButton.IsCheckedChanged += (_, _) => CaptureHint.Text = CapturePrompt;
    }

    private void OnCaptureKeyDown(object? sender, KeyEventArgs e)
    {
        if (CaptureButton.IsChecked != true || Slot is not { } slot) return;
        e.Handled = true;
        if (HotkeyCapture.IsModifier(e.Key))
        {
            CaptureHint.Text = HotkeyCapture.Prefix(e.KeyModifiers) + "…";
            return;
        }
        if (HotkeyCapture.ToText(e.Key, e.KeyModifiers) is not { } keys)
        {
            CaptureHint.Text = "Cette touche n'est pas prise en charge, essayez-en une autre.";
            return;
        }
        slot.Keys = keys;
        CaptureButton.IsChecked = false;
    }

    private async void OnPickApp(object? sender, RoutedEventArgs e)
    {
        if (Slot is not { } slot || Main is not { Apps: { } catalog } vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        if (await new AppPicker(catalog).ShowDialog<InstalledApp?>(owner) is { } app) await vm.UseAppAsync(slot, app);
    }

    private async void OnBrowseProgram(object? sender, RoutedEventArgs e)
    {
        if (Slot is not { } slot || TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choisir un programme", FileTypeFilter = [Programs, FilePickerFileTypes.All],
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) slot.SetProgram(path);
    }

    private void OnOpenNavTarget(object? sender, RoutedEventArgs e)
    {
        if (Slot is { NavTarget: { } page } slot) slot.Editor.ShowPage(page.Page);
    }

    private void OnAddChildPage(object? sender, RoutedEventArgs e) => Slot?.Editor.AddChildPageCommand.Execute(null);

    private void OnAddChildWebPage(object? sender, RoutedEventArgs e) => Slot?.Editor.AddChildWebPageCommand.Execute(null);

    private void OnAddStep(object? sender, RoutedEventArgs e) => Slot?.AddStep();

    private void OnAddDelay(object? sender, RoutedEventArgs e) => Slot?.AddStep(ActionKind.Delay);

    private static ActionSlot? StepOf(object? sender) => (sender as Control)?.DataContext as ActionSlot;

    private void OnStepUp(object? sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is { Parent: { } multi } step) multi.MoveStep(step, -1);
    }

    private void OnStepDown(object? sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is { Parent: { } multi } step) multi.MoveStep(step, 1);
    }

    private void OnRemoveStep(object? sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is { Parent: { } multi } step) multi.RemoveStep(step);
    }
}
