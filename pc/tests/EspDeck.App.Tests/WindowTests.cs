using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EspDeck.Core.Obs;
using EspDeck.Core.Platform;
using EspDeck.Core.Profiles;
using EspDeck.Core.Protocol;
using EspDeck.Core.Twitch;
using SkiaSharp;

namespace EspDeck.App.Tests;

/// <summary>Fenêtre complète, rendue hors écran et pilotée à la souris et au clavier.</summary>
public sealed class WindowTests : IDisposable
{
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(WindowTests));

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "espdeck-tests-" + Guid.NewGuid().ToString("N"));

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private Task Run(Action<MainWindow, MainViewModel> test) => Session.Dispatch(() =>
    {
        var viewModel = new MainViewModel(new ProfileStore(_folder));
        var window = new MainWindow { DataContext = viewModel };
        window.Show();
        Settle();
        test(window, viewModel);
    }, CancellationToken.None);

    private static void Settle()
    {
        for (int i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    /// <summary>Capture enregistrée seulement si ESPDECK_SHOTS désigne un dossier.</summary>
    private static void Shot(Window window, string name)
    {
        Settle();
        if (Environment.GetEnvironmentVariable("ESPDECK_SHOTS") is { Length: > 0 } folder)
            window.CaptureRenderedFrame()?.Save(Path.Combine(folder, name + ".png"), new PngBitmapEncoderOptions());
    }

    private static Point CenterOf(Visual control, Window window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    private static Border Tile(Window window, int pos) => window.GetVisualDescendants().OfType<Border>()
        .Single(b => b.Classes.Contains("tile") && b.DataContext is TileViewModel t && t.Pos == pos);

    private static T Named<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    /// <summary>Contrôle de l'éditeur de l'appui normal (celui de l'appui long porte les mêmes noms).</summary>
    private static T InMain<T>(Window window, string name) where T : Control =>
        Named<ActionEditor>(window, "MainAction").GetVisualDescendants().OfType<T>().First(c => c.Name == name);

    private static void Click(Window window, Visual target)
    {
        var point = CenterOf(target, window);
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Settle();
    }

    [Fact]
    public Task SelectingTiles_ShowsTheirSettings_WithoutChangingThem() => Run((window, vm) =>
    {
        Shot(window, "1-accueil");
        for (int pos = 0; pos < 12; pos++)
        {
            Click(window, Tile(window, pos));
            var tile = vm.Editor!.SelectedTile!;
            Assert.Equal(pos, tile.Pos);
            Assert.Equal(tile.Label, Named<TextBox>(window, "LabelBox").Text);
            Assert.Same(tile.SelectedKind, InMain<ComboBox>(window, "KindBox").SelectedItem);
            if (pos is 3 or 6 or 7 or 11) Shot(window, $"2-touche-{pos}");
        }
        foreach (var page in vm.Editor!.Pages.ToList())
        {
            vm.Editor.SelectedPage = page;
            Settle();
            Assert.Same(page.Page, vm.Editor.SelectedPage!.Page);
        }
        vm.Editor.Is3x3 = true;
        Shot(window, "3-grille-3x3");
        vm.Editor.Is4x3 = true;
        Settle();
        Assert.False(vm.Editor.IsDirty);
    });

    [Fact]
    public Task UpdateBanner_AppearsAndCloses() => Session.Dispatch(async () =>
    {
        var viewModel = new MainViewModel(new ProfileStore(_folder), new NewerApp());
        var window = new MainWindow { DataContext = viewModel };
        window.Show();
        Settle();
        Assert.False(Named<Border>(window, "UpdateBanner").IsVisible);
        viewModel.Updates.OfferApp("0.5.0");
        Shot(window, "9-mise-a-jour");
        Assert.True(Named<Border>(window, "UpdateBanner").IsVisible);
        await viewModel.Updates.ActCommand.ExecuteAsync(null);
        viewModel.Updates.DismissCommand.Execute(null);
        Settle();
        Assert.False(Named<Border>(window, "UpdateBanner").IsVisible);
    }, CancellationToken.None);

    [Fact]
    public Task MultiAction_ShowsItsSteps() => Run((window, vm) =>
    {
        Click(window, Tile(window, 0));
        var slot = vm.Editor!.SelectedTile!.Action!;
        slot.SelectedKind = ActionSlot.MainKinds.Single(k => k.Kind == ActionKind.Multi);
        slot.AddStep();
        slot.Steps[0].Keys = "Ctrl+F1";
        slot.AddStep(ActionKind.Delay);
        slot.AddStep();
        slot.Steps[2].SelectedKind = ActionSlot.StepKinds.Single(k => k.Kind == ActionKind.Obs);
        vm.Editor.SelectedTile.LongPress!.SelectedKind = ActionSlot.LongKinds.Single(k => k.Kind == ActionKind.Media);
        Settle();
        Shot(window, "18-multi-action");

        var editors = Named<ActionEditor>(window, "MainAction").GetVisualDescendants().OfType<ActionEditor>().ToList();
        Assert.Equal(3, editors.Count);
        Assert.True(Named<Button>(window, "TestLongButton").IsVisible);
    });

    [Fact]
    public Task UsbProblems_ShowAdvice() => Run((window, vm) =>
    {
        Assert.False(Named<StackPanel>(window, "MissingDriver").IsVisible);
        Assert.False(Named<TextBlock>(window, "BadConnection").IsVisible);

        vm.IsMissingDriver = true;
        Shot(window, "16-pilote-manquant");
        Assert.True(Named<StackPanel>(window, "MissingDriver").IsVisible);

        vm.IsMissingDriver = false;
        vm.IsBadConnection = true;
        Shot(window, "17-cable");
        Assert.True(Named<TextBlock>(window, "BadConnection").IsVisible);
    });

    [Fact]
    public Task AppVolume_ShowsTheRunningApps() => Run((window, vm) =>
    {
        vm.Editor!.ShowAudioApps([new("Discord", "Discord", 40, false), new("Spotify", "Spotify", 70, false)]);
        vm.Editor.Place(Library.Groups.Single(g => g.Name == "Volume d'une application").Items[0], 11);
        vm.Editor.Tiles[11].Action!.AudioApp = vm.Editor.AudioApps[1];
        Settle();
        Assert.True(InMain<ComboBox>(window, "AudioAppBox").IsEffectivelyVisible);
        Assert.True(InMain<NumericUpDown>(window, "VolumeStepBox").IsEffectivelyVisible);
        Shot(window, "22-volume-appli");
    });

    [Fact]
    public Task TwitchAction_ShowsItsFields() => Run((window, vm) =>
    {
        vm.Editor!.Place(Library.Groups.Single(g => g.Name == "Twitch").Items.Single(i => i.Label == "Titre"), 11);
        Settle();
        Assert.True(InMain<AutoCompleteBox>(window, "CategoryBox").IsEffectivelyVisible);
        Assert.True(InMain<TextBox>(window, "TwitchTextBox").IsEffectivelyVisible);
        Assert.False(InMain<ComboBox>(window, "AdLengthBox").IsEffectivelyVisible);
        Shot(window, "20-action-twitch");

        var dialog = new TwitchWindow { DataContext = vm };
        dialog.Show();
        vm.TwitchState = new TwitchState { Status = TwitchStatus.Linked, Login = "sosmika", NeedsRelink = true };
        Settle();
        Assert.True(Named<StackPanel>(dialog, "Relink").IsVisible);
        Shot(dialog, "21-twitch-a-relier");
        dialog.Close();
    });

    [Fact]
    public Task TimerWindow_ShowsTheFileAndAppliesTheFormat() => Run((window, vm) =>
    {
        var dialog = new TimerWindow { DataContext = vm };
        dialog.Show();
        vm.RunTimer(EspDeck.Core.Profiles.TimerCommand.Add, 15);
        Settle();
        Assert.Equal(vm.TimerFilePath, Named<TextBox>(dialog, "FilePath").Text);
        Assert.StartsWith("00:1", Named<TextBlock>(dialog, "Current").Text);

        Named<TextBox>(dialog, "FormatBox").Text = "mm:ss";
        Settle();
        Assert.Equal("mm:ss", vm.Timer.Settings.Format);
        Assert.EndsWith("65:30", Named<TextBlock>(dialog, "Preview").Text);
        Assert.StartsWith("1", File.ReadAllText(vm.TimerFilePath)); // 15:00 ou 14:59
        Shot(dialog, "19-minuteur");
        Assert.StartsWith("En cours", vm.TimerStatus);
        dialog.Close();
    });

    [Fact]
    public Task AutoPage_LinksAProgramToThePage() => Run((window, vm) =>
    {
        var editor = vm.Editor!;
        editor.ListRunningApps = () => [new("obs64", "OBS Studio"), new("Spotify", "Spotify")];
        var dialog = new AutoPageWindow { DataContext = editor };
        dialog.Show();
        Settle();
        Assert.Equal(2, editor.RunningApps.Count);

        Named<ComboBox>(dialog, "AppBox").SelectedIndex = 0;
        Settle();
        Assert.Equal(["obs64"], editor.Snapshot().FindPage(editor.SelectedPage!.Page.Id)!.Apps);
        Assert.True(editor.IsDirty);
        Shot(dialog, "25-page-auto");
        dialog.Close();
        Settle();
        Assert.True(Named<TextBlock>(window, "PageAppsText").IsVisible);
        Assert.Equal("S'ouvre avec OBS Studio", editor.PageAppsText);
        Shot(window, "26-page-auto-editeur");

        // Un programme ne mène qu'à une page
        editor.ShowPage(editor.Pages[^1].Page);
        editor.AddPageApp(new("obs64", "OBS Studio"));
        Assert.Single(editor.Snapshot().Pages, p => p.Apps is not null);
        editor.RemovePageApp("obs64");
        Assert.False(editor.HasPageApps);
    });

    [Fact]
    public Task Diagnostic_WithoutBoard_WritesAReport() => Run((window, vm) =>
    {
        // Aucune carte : le test ne touche pas au matériel branché
        var diag = new DiagnosticViewModel(new EspDeck.Core.DeckService(() => new(), null!), _ => throw new IOException("pas de port"),
                                           () => ["12:00:00  Appareil trouvé"], "0.9.0", () => []);
        var dialog = new DiagnosticWindow { DataContext = diag };
        dialog.Show();
        Named<TextBox>(dialog, "DescriptionBox").Text = "L'écran reste noir";
        Shot(dialog, "27-diagnostic");
        diag.RunAsync().GetAwaiter().GetResult();
        Settle();
        Assert.True(diag.IsReport);
        Assert.Contains("== Problème décrit ==", diag.ReportText);
        Assert.Contains("L'écran reste noir", diag.ReportText);
        Assert.Contains("Aucune carte à puce CH340 branchée", diag.ReportText);
        Assert.Contains("Appareil trouvé", diag.ReportText);
        Assert.True(Named<Button>(dialog, "MailButton").IsVisible);
        Shot(dialog, "28-diagnostic-rapport");
        dialog.Close();
    });

    [Fact]
    public Task Diagnostic_SendsTheReportDirectly() => Run((window, vm) =>
    {
        EspDeck.Core.Diagnostics.Feedback? sent = null;
        var diag = new DiagnosticViewModel(new EspDeck.Core.DeckService(() => new(), null!), _ => throw new IOException("pas de port"),
                                           () => [], "0.9.2", () => [],
                                           sendFeedback: (f, _) => { sent = f; return Task.FromResult(new EspDeck.Core.Diagnostics.FeedbackResult(true, "ok")); });
        var dialog = new DiagnosticWindow { DataContext = diag };
        dialog.Show();
        Named<TextBox>(dialog, "DescriptionBox").Text = "nouvelle carte";
        diag.RunAsync().GetAwaiter().GetResult();
        Named<TextBox>(dialog, "ContactBox").Text = "ami#1234";
        Settle();
        Assert.True(Named<Button>(dialog, "SendButton").IsEffectivelyEnabled);
        Shot(dialog, "36-diagnostic-envoi");

        diag.SendAsync().GetAwaiter().GetResult();
        Settle();
        Assert.Equal(EspDeck.Core.Diagnostics.FeedbackKind.Diagnostic, sent!.Kind);
        Assert.Equal("ami#1234", sent.Contact);
        Assert.Equal(diag.ReportText, sent.Report);
        Assert.Equal("Aucun problème repéré automatiquement", sent.Title);
        Assert.Contains("envoyé", diag.SavedText);
        Assert.False(Named<Button>(dialog, "SendButton").IsEffectivelyEnabled); // pas deux fois
        dialog.Close();
    });

    [Fact]
    public Task Usage_AskedOnce_ThenInTheMenu() => Run((window, vm) =>
    {
        Assert.True(vm.NeedsUsageQuestion);
        Assert.False(vm.ShareUsage);

        var asking = UsageQuestion.AskAsync(window, vm);
        Settle();
        var dialog = Assert.Single(window.OwnedWindows);
        Assert.Equal(UsageQuestion.Title, dialog.Title);
        Shot(dialog, "40-signal-question");
        dialog.GetVisualDescendants().OfType<Button>().Single(b => (string?)b.Content == UsageQuestion.Yes)
              .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle();
        Assert.True(asking.IsCompleted);
        Assert.True(vm.ShareUsage);
        Assert.False(vm.NeedsUsageQuestion);

        // Le choix est gardé, et le menu permet de changer d'avis
        Assert.True(new MainViewModel(new ProfileStore(_folder)).ShareUsage);
        var menu = window.GetVisualDescendants().OfType<Button>().First(b => b.Flyout is MenuFlyout && (string?)b.Content == "•••");
        menu.Flyout!.ShowAt(menu);
        Settle();
        Assert.True(window.FindControl<MenuItem>("UsageItem")!.IsChecked);
        vm.ShareUsage = false;
        Settle();
        Assert.False(window.FindControl<MenuItem>("UsageItem")!.IsChecked);
        menu.Flyout.Hide();
        Assert.False(vm.NeedsUsageQuestion); // on ne repose pas la question
    });

    [Fact]
    public Task Usage_ClosingTheQuestionSendsNothing() => Run((window, vm) =>
    {
        var asking = UsageQuestion.AskAsync(window, vm);
        Settle();
        Assert.Single(window.OwnedWindows).Close();
        Settle();
        Assert.True(asking.IsCompleted);
        Assert.False(vm.ShareUsage);
        Assert.True(vm.NeedsUsageQuestion); // elle reviendra au prochain lancement
        Assert.False(vm.SendUsageAsync().GetAwaiter().GetResult());
    });

    [Fact]
    public Task Feedback_BugThenIdea() => Run((window, vm) =>
    {
        var results = new Queue<EspDeck.Core.Diagnostics.FeedbackResult>([new(false, "Serveur injoignable : vérifiez la connexion à Internet."), new(true, "Envoyé à SOSMika. Merci !")]);
        var sent = new List<EspDeck.Core.Diagnostics.Feedback>();
        var feedback = new FeedbackViewModel((f, _) => { sent.Add(f); return Task.FromResult(results.Dequeue()); },
                                             () => ["12:00:00  Appareil trouvé sur COM6"], "0.9.2");
        var dialog = new FeedbackWindow { DataContext = feedback };
        dialog.Show();
        Settle();
        Assert.True(Named<RadioButton>(dialog, "BugBox").IsChecked);
        Assert.False(Named<Button>(dialog, "SendButton").IsEffectivelyEnabled); // message vide

        Named<TextBox>(dialog, "MessageBox").Text = "La touche OBS ne répond plus";
        Named<TextBox>(dialog, "ContactBox").Text = "ami#1234";
        Named<Expander>(dialog, "PreviewExpander").IsExpanded = true;
        Settle();
        Assert.Contains("Appareil trouvé sur COM6", Named<TextBox>(dialog, "PreviewBox").Text);
        Shot(dialog, "37-signaler-bug");

        // Premier essai sans réseau : le mail est proposé
        feedback.SendAsync().GetAwaiter().GetResult();
        Settle();
        Assert.True(Named<Button>(dialog, "MailButton").IsVisible);
        Assert.True(Named<Button>(dialog, "SendButton").IsEffectivelyEnabled);
        Shot(dialog, "38-signaler-echec");

        // L'idée n'emporte pas le journal
        Named<RadioButton>(dialog, "IdeaBox").IsChecked = true;
        Settle();
        Assert.False(Named<CheckBox>(dialog, "LogBox").IsVisible);
        feedback.SendAsync().GetAwaiter().GetResult();
        Settle();
        Assert.Equal(EspDeck.Core.Diagnostics.FeedbackKind.Idea, sent[^1].Kind);
        Assert.Null(sent[^1].Report);
        Assert.NotNull(sent[0].Report);
        Assert.False(Named<Button>(dialog, "MailButton").IsVisible);
        Assert.False(Named<Button>(dialog, "SendButton").IsEffectivelyEnabled);
        Shot(dialog, "39-idee-envoyee");
        dialog.Close();
    });

    [Fact]
    public Task SleepWindow_AppliesTheSettings() => Run((window, vm) =>
    {
        Assert.Equal("PC verrouillé", Named<Button>(window, "SleepButton").IsVisible ? vm.SleepSummary : "");
        var dialog = new SleepWindow { DataContext = vm };
        dialog.Show();
        Settle();
        Assert.True(Named<CheckBox>(dialog, "OnLockBox").IsChecked);
        Assert.True(Named<RadioButton>(dialog, "OffBox").IsChecked);

        Named<ComboBox>(dialog, "IdleBox").SelectedIndex = 2; // 10 min
        Named<RadioButton>(dialog, "ClockBox").IsChecked = true;
        Settle();
        Assert.Equal(new EspDeck.Core.Platform.SleepSettings(true, 10, EspDeck.Core.Platform.SleepMode.Clock), vm.SleepSettings);
        Assert.Equal("Verrouillé ou 10 min", vm.SleepSummary);
        Shot(dialog, "23-veille");
        dialog.Close();
        Shot(window, "24-veille-barre");
    });

    [Fact]
    public Task InstallWindow_ProposedForUnknownBoard() => Run((window, vm) =>
    {
        Assert.False(Named<StackPanel>(window, "UnknownBoard").IsVisible);
        vm.IsUnknownBoard = true;
        Shot(window, "10-carte-inconnue");
        Assert.True(Named<StackPanel>(window, "UnknownBoard").IsVisible);

        var install = new InstallWindow { DataContext = vm.Installer };
        install.Show();
        vm.Installer.Ports = ["COM5"];
        vm.Installer.Port = "COM5";
        Shot(install, "11-installer");
        Assert.True(Named<Button>(install, "StartButton").IsEffectivelyEnabled);

        Click(install, Named<RadioButton>(install, "Restore"));
        Assert.False(vm.Installer.InstallDeck);
        Assert.False(Named<Button>(install, "StartButton").IsEffectivelyEnabled); // pas encore de fichier
        vm.Installer.RestoreFile = @"C:\dossier\carte.bin";
        Shot(install, "12-restaurer");
        Assert.True(Named<Button>(install, "StartButton").IsEffectivelyEnabled);

        vm.Installer.IsRunning = true;
        install.Close();
        Assert.True(install.IsVisible); // pas de fermeture pendant l'écriture
        vm.Installer.IsRunning = false;
        install.Close();
        Assert.False(install.IsVisible);
    });

    [Fact]
    public Task Install_RefusesBadFile_WithoutOpeningThePort() => Session.Dispatch(async () =>
    {
        Directory.CreateDirectory(_folder);
        var bad = Path.Combine(_folder, "photo.bin");
        await File.WriteAllBytesAsync(bad, new byte[100_000]);
        bool opened = false;
        var vm = new InstallViewModel(new EspDeck.Core.DeckService(() => new Profile(), null!), null!,
            _ => { opened = true; throw new InvalidOperationException(); }, _ => { })
        { Port = "COM5", InstallDeck = false, RestoreFile = bad };
        await vm.RunAsync(null);
        Assert.False(opened);
        Assert.True(vm.IsError);
        Assert.Contains("n'a pas été modifiée", vm.Message);
        Assert.True(vm.CanStart);
    }, CancellationToken.None);

    private sealed class NewerApp : IAppUpdater
    {
        public Task<string?> CheckAsync() => Task.FromResult<string?>("0.5.0");
        public Task DownloadAsync(Action<int> progress) => Task.CompletedTask;
        public void ApplyAfterExit() { }
    }

    [Fact]
    public Task WebPage_ShowsAddressAndZoom_InsteadOfTiles() => Run((window, vm) =>
    {
        vm.Editor!.AddWebPageCommand.Execute(null);
        Settle();
        Assert.True(Named<Border>(window, "WebPreview").IsVisible);
        Assert.True(Named<StackPanel>(window, "WebSettings").IsVisible);
        Assert.False(Named<ItemsControl>(window, "TileGrid").IsVisible);
        Assert.False(Named<Button>(window, "WebLoginButton").IsEffectivelyEnabled);

        var box = Named<TextBox>(window, "WebUrlBox");
        box.Focus();
        window.KeyTextInput("maxroll.gg/wow-forever/class-guides/warrior-leveling-guide");
        Named<ComboBox>(window, "WebZoomBox").SelectedItem = 125;
        Settle();
        Assert.Equal(125, vm.Editor.WebZoom);
        Assert.True(Named<Button>(window, "WebLoginButton").IsEffectivelyEnabled);
        Shot(window, "41-page-web");

        vm.CommitCommand.Execute(null);
        var saved = new ProfileStore(_folder).Load().Pages.Single(p => p.IsWeb).Web!;
        Assert.Equal("maxroll.gg/wow-forever/class-guides/warrior-leveling-guide", saved.Url);
        Assert.Equal(1.25, saved.Zoom);

        vm.Editor.ShowPage("stream"); // retour à une page de touches
        Settle();
        Assert.False(Named<Border>(window, "WebPreview").IsVisible);
        Assert.True(Named<ItemsControl>(window, "TileGrid").IsVisible);
    });

    [Fact]
    public Task TypingLabel_UpdatesTile_AndCommitSaves() => Run((window, vm) =>
    {
        Click(window, Tile(window, 0));
        var box = Named<TextBox>(window, "LabelBox");
        box.Focus();
        box.SelectAll();
        window.KeyTextInput("Partie");
        Settle();
        Assert.Equal("Partie", vm.Editor!.Tiles[0].Label);
        Assert.True(vm.Editor.IsDirty);
        Shot(window, "4-modifie");

        vm.CommitCommand.Execute(null);
        Assert.False(vm.Editor.IsDirty);
        Assert.Equal("Partie", new ProfileStore(_folder).Load().Pages[0].Buttons[0].Label);
    });

    [Fact]
    public Task CapturingHotkey_FillsKeys() => Run((window, vm) =>
    {
        Click(window, Tile(window, 0));
        Click(window, InMain<Avalonia.Controls.Primitives.ToggleButton>(window, "CaptureButton"));
        window.KeyPress(Key.LeftCtrl, RawInputModifiers.Control, PhysicalKey.ControlLeft, null);
        window.KeyPress(Key.Space, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.Space, " ");
        Settle();
        Assert.Equal("Ctrl+Alt+Space", vm.Editor!.Tiles[0].Keys);
        Assert.False(InMain<Avalonia.Controls.Primitives.ToggleButton>(window, "CaptureButton").IsChecked);
    });

    [Fact]
    public Task Library_ClickAddsFolder_AndNavListFollows() => Run((window, vm) =>
    {
        vm.Editor!.ShowPage("bureau");
        Settle();
        var item = window.GetVisualDescendants().OfType<Border>()
            .Single(b => b.Classes.Contains("libraryItem") && b.DataContext is LibraryItem { IsFolder: true });
        item.BringIntoView();
        Settle();
        Click(window, item);

        var tile = vm.Editor.SelectedTile!;
        Assert.True(tile.IsFolder);
        Assert.Same(tile.NavTarget, InMain<ComboBox>(window, "NavBox").SelectedItem);
        tile.Label = "Son";
        Settle();
        Assert.Contains(InMain<ComboBox>(window, "NavBox").GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Son");
        Shot(window, "5-dossier");

        // Choix d'un autre type puis retour : la liste des pages ne doit pas imposer de valeur
        tile.SelectedKind = TileViewModel.Kinds[0];
        Settle();
        tile.SelectedKind = TileViewModel.Kinds.Single(k => k.Kind == ActionKind.Folder);
        Settle();
        Assert.Equal("", tile.Def!.Nav);
        vm.Editor.AddChildPageCommand.Execute(null);
        Settle();
        Assert.NotNull(vm.Editor.SelectedTile!.NavTarget);
        Assert.Same(vm.Editor.SelectedTile!.NavTarget, InMain<ComboBox>(window, "NavBox").SelectedItem);

        vm.Editor.ShowPage(vm.Editor.SelectedTile!.Def!.Nav);
        Shot(window, "6-sous-page");
        Click(window, Tile(window, 0)); // retour
        Assert.Equal("Bureau", vm.Editor.PageName);
    });

    [Fact]
    public Task Dropping_PlacesActionOrSwapsTiles() => Run((window, vm) =>
    {
        void Drop(object item, int pos)
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(MainWindow.DragFormat, item));
            var point = CenterOf(Tile(window, pos), window);
            foreach (var step in new[] { RawDragEventType.DragEnter, RawDragEventType.DragOver, RawDragEventType.Drop })
                window.DragDrop(point, step, data, DragDropEffects.Copy | DragDropEffects.Move);
            Settle();
        }

        vm.Editor!.ShowPage("bureau");
        Settle();
        Drop(Library.Groups[1].Items[0], 9);
        Assert.Equal("Lecture", vm.Editor.Tiles[9].Label);

        Drop(vm.Editor.Tiles[9], 0);
        Assert.Equal("Lecture", vm.Editor.Tiles[0].Label);
        Assert.Equal("Verrouiller", vm.Editor.Tiles[9].Label);
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("drop"));
    });

    [Fact]
    public Task ClosingWindow_OnlyHidesIt() => Run((window, _) =>
    {
        window.Close();
        Assert.False(window.IsVisible);
        window.Show(); // une fenêtre réellement fermée lèverait une exception
        Assert.True(window.IsVisible);
    });

    private sealed class FakeCatalog : IAppCatalog
    {
        public Task<IReadOnlyList<InstalledApp>> ListAsync() => Task.FromResult<IReadOnlyList<InstalledApp>>(
            [new("Éditeur", "e.exe", null, "e"), new("Musique", "m.exe", null, "m"), new("Spotify", "s.exe", null, "s")]);

        public Task LoadIconsAsync(IEnumerable<InstalledApp> apps, int size, Action<InstalledApp, SKBitmap?> onIcon, CancellationToken ct)
        {
            foreach (var app in apps) onIcon(app, new SKBitmap(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public Task AppPicker_FiltersAndReturnsChoice() => Run((window, _) =>
    {
        var picker = new AppPicker(new FakeCatalog());
        var result = picker.ShowDialog<InstalledApp?>(window);
        Settle();
        Assert.Equal(3, Named<ListBox>(picker, "List").ItemCount);

        picker.KeyTextInput("edit"); // sans accent ni majuscule
        Settle();
        Assert.Equal(1, Named<ListBox>(picker, "List").ItemCount);

        picker.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Settle();
        Assert.True(result.IsCompleted);
        Assert.Equal("Éditeur", result.Result?.Name);
    });

    [Fact]
    public Task SetApp_NamesFreshButton_ButKeepsCustomLook() => Run((_, vm) =>
    {
        var app = new InstalledApp("Spotify", @"shell:AppsFolder\S!App", null, "s");
        vm.Editor!.ShowPage("bureau");
        vm.Editor.AddToFreeSlot(Library.Groups[0].Items[1]);
        var tile = vm.Editor.SelectedTile!;
        tile.SetApp(app, "icone.png");
        Assert.Equal(("Spotify", "icone.png", app.Path), (tile.Label, tile.Def!.Icon, tile.ProgramPath));

        tile.Label = "Ma musique";
        tile.SetIcon("builtin:music");
        tile.SetApp(app, "autre.png");
        Assert.Equal(("Ma musique", "builtin:music"), (tile.Label, tile.Def.Icon));
    });

    [Fact]
    public Task ObsButton_OffersScenes_AndKeepsChoiceWhenObsLeaves() => Run((window, vm) =>
    {
        var online = new ObsState
        {
            Status = ObsStatus.Connected, CurrentScene = "Jeu", Scenes = ["Jeu", "Discussion"], AudioInputs = ["Micro", "Bureau"],
        };
        vm.Editor!.ShowPage("bureau");
        vm.Editor.ShowObs(online);
        vm.Editor.AddToFreeSlot(Library.Groups.Single(g => g.Name == "OBS").Items[0]);
        Settle();
        var tile = vm.Editor.SelectedTile!;
        var box = InMain<ComboBox>(window, "ObsTargetBox");
        Assert.Equal(2, box.ItemCount);
        Assert.NotNull(tile.ActionError);

        box.SelectedItem = "Discussion";
        Settle();
        Assert.Equal(("Discussion", "Discussion"), (tile.ObsTarget, tile.Label));
        Assert.Null(tile.ActionError);
        Shot(window, "10-obs");

        // OBS fermé, puis rouvert sur une autre collection de scènes
        vm.Editor.ShowObs(new ObsState { Status = ObsStatus.Searching });
        Settle();
        Assert.Equal("Discussion", box.SelectedItem);
        vm.Editor.ShowObs(online with { Scenes = ["Autre"] });
        Settle();
        Assert.Equal("Discussion", tile.ObsTarget);
        Assert.Contains("n'existe pas", tile.ActionError);

        InMain<ComboBox>(window, "ObsCommandBox").SelectedItem = ActionSlot.ObsCommands.Single(o => o.Command == ObsCommand.Mute);
        Settle();
        Assert.Null(tile.ObsTarget);
        Assert.Equal(["Micro", "Bureau"], tile.ObsTargets);
    });

    [Fact]
    public Task ObsWindow_SavesSettings() => Run((window, vm) =>
    {
        var dialog = new ObsWindow { DataContext = vm };
        dialog.ShowDialog(window);
        Shot(dialog, "11-obs-reglages");
        Assert.False(vm.ObsSettings.Enabled);
        vm.ApplyObsSettings(new ObsSettings { Port = 4460, Password = "x" });
        Assert.Equal(4460, new SettingsStore(_folder).LoadObs().Port);
        dialog.Close();
    });

    [Fact]
    public Task DeleteKey_RemovesButton() => Run((window, vm) =>
    {
        Click(window, Tile(window, 2));
        window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
        Settle();
        Assert.True(vm.Editor!.Tiles[2].IsEmpty);
    });

    [Fact]
    public Task MinimumSize_StillUsable() => Run((window, vm) =>
    {
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        vm.IsLogOpen = true;
        vm.AddLog("Ligne de journal");
        Settle();
        Click(window, Tile(window, 6));
        Shot(window, "7-taille-mini");
        Assert.NotNull(vm.Editor!.SelectedTile);
    });

    [Fact]
    public async Task BrokenProfile_IsKeptAside_OnFreshStart()
    {
        Directory.CreateDirectory(_folder);
        await File.WriteAllTextAsync(Path.Combine(_folder, "profile.json"), "{ pas du json");
        await Run((window, vm) =>
        {
            Assert.True(vm.IsProfileBroken);
            Shot(window, "8-illisible");
            Assert.Equal("{ pas du json", File.ReadAllText(Path.Combine(_folder, "profile.json")));
        });
        var store = new ProfileStore(_folder);
        store.SetAside();
        Assert.Equal("Stream", store.Load().Name);
        Assert.Single(Directory.GetFiles(_folder, "profile-illisible-*.json"));
    }

    [Fact]
    public Task StatsPage_ReplacesTheGrid_AndTwitchWindowFollowsTheState() => Run((window, vm) =>
    {
        vm.Editor!.AddStatsPageCommand.Execute(null);
        vm.Editor.ShowStats(new Dictionary<string, StatItem>
        {
            ["time"] = new("time", "1:23:05", "alert"),
            ["bitrate"] = new("bitrate", "6\u00a0012\u00a0kb/s", "normal"),
            ["cpu"] = new("cpu", "12,3\u00a0%", "normal"),
            ["viewers"] = new("viewers", "1\u00a0234", "normal"),
            ["follower"] = new("follower", "Lucas_Gamer42", "normal"),
            ["sub"] = new("sub", "—", "muted"),
        });
        Shot(window, "13-statistiques");
        Assert.True(Named<ItemsControl>(window, "StatGrid").IsVisible);
        Assert.False(Named<ItemsControl>(window, "TileGrid").IsVisible);

        var twitch = new TwitchWindow { DataContext = vm };
        vm.TwitchState = new TwitchState { Status = TwitchStatus.NotLinked };
        twitch.Show();
        Shot(twitch, "14-twitch");
        Assert.True(Named<StackPanel>(twitch, "NotLinked").IsVisible);
        Assert.False(Named<StackPanel>(twitch, "Linked").IsVisible);

        vm.TwitchState = new TwitchState { Status = TwitchStatus.Linked, Login = "sosmika" };
        Shot(twitch, "15-twitch-relie");
        Assert.True(Named<StackPanel>(twitch, "Linked").IsVisible);
        twitch.Close();
    });
}
