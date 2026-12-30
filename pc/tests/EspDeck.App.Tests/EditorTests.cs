using EspDeck.Core.Profiles;
using EspDeck.Core.Protocol;

namespace EspDeck.App.Tests;

public class EditorTests
{
    private static readonly LibraryItem Folder = Library.Groups.SelectMany(g => g.Items).Single(i => i.IsFolder);
    private static readonly LibraryItem Mute = Library.Groups.SelectMany(g => g.Items).Single(i => i.Label == "Muet");

    private static EditorViewModel NewEditor() => new(DefaultProfile.Create());

    [Fact]
    public void WebPage_AddressAndZoom()
    {
        var editor = NewEditor();
        editor.AddWebPageCommand.Execute(null);

        Assert.True(editor.IsWebPage);
        Assert.False(editor.IsButtonPage);
        Assert.Empty(editor.Tiles);
        Assert.True(editor.IsDirty);
        Assert.Equal("Indiquez l'adresse de la page.", editor.WebUrlError);
        Assert.False(editor.CanLoginWeb);

        editor.WebUrl = "javascript:alert(1)";
        Assert.Equal("Cette adresse n'est pas reconnue.", editor.WebUrlError);

        editor.WebUrl = " maxroll.gg/wow-forever ";
        Assert.False(editor.HasWebUrlError);
        Assert.True(editor.CanLoginWeb);
        Assert.Equal("https://maxroll.gg/wow-forever", editor.WebAddress);

        Assert.Equal(100, editor.WebZoom);
        editor.WebZoom = 125;
        editor.WebZoom = 400; // borné
        Assert.Equal(150, editor.WebZoom);
    }

    [Fact]
    public void ChildWebPage_IsOpenedByTheFolderButton()
    {
        var editor = NewEditor();
        editor.SelectedTile = editor.Tiles[0];
        editor.SelectedTile.SelectedKind = TileViewModel.Kinds.Single(k => k.Kind == ActionKind.Folder);
        editor.SelectedTile.Label = "Guide";
        var button = editor.SelectedTile.Def!;

        editor.AddChildWebPageCommand.Execute(null);

        var page = editor.Pages.Single(p => p.Page.Id == button.Nav).Page;
        Assert.True(page.IsWeb);
        Assert.Equal("Guide", page.Name);
        Assert.Equal("stream", page.Parent);
        Assert.False(editor.IsWebPage); // l'éditeur reste sur la page de la touche
    }

    [Fact]
    public void Edit_MarksDirty_AndUndoingByHandClearsIt()
    {
        var editor = NewEditor();
        editor.SelectedTile = editor.Tiles[0];
        Assert.False(editor.IsDirty);

        editor.SelectedTile.Label = "Autre";
        Assert.True(editor.IsDirty);

        editor.SelectedTile.Label = "Jeu";
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public void Revert_RestoresSavedProfile_AndBrightness()
    {
        var editor = NewEditor();
        var sent = new List<int>();
        editor.BrightnessChanged += sent.Add;
        editor.Tiles[0].Label = "Autre";
        editor.Brightness = 30;
        editor.Is3x3 = true;

        editor.Revert();

        Assert.False(editor.IsDirty);
        Assert.Equal("Jeu", editor.Tiles[0].Label);
        Assert.Equal(12, editor.Tiles.Count);
        Assert.Equal([30, 70], sent);
    }

    [Fact]
    public void DropPage_ReordersSiblings_AndKeepsSubPagesUnderTheirParent()
    {
        var profile = DefaultProfile.Create();
        profile.AddPage("Sous B", profile.AddPage("B").Id);
        profile.AddPage("C");
        var editor = new EditorViewModel(profile);
        PageItem Row(string name) => editor.Pages.Single(r => r.Page.Name == name);
        string Order() => string.Join(",", editor.Pages.Select(r => r.Page.Name));

        // C posée avant B : la sous-page reste sous B
        editor.DropPage(Row("C"), Row("B"), after: false);
        Assert.Equal("Stream,Apps,Bureau,C,B,Sous B", Order());
        Assert.True(editor.IsDirty);
        Assert.Equal("C", editor.SelectedPage!.Page.Name);

        // Une page principale lâchée sur une sous-page se rapporte à la page parente, et se pose après tout son groupe ;
        // ses propres sous-pages la suivent
        Assert.Same(Row("B"), editor.DropAnchor(Row("Stream"), Row("Sous B")));
        Assert.Same(Row("Sous B"), editor.LastRowOf(Row("B")));
        editor.DropPage(Row("Stream"), Row("B"), after: true);
        Assert.Equal("Bureau,C,B,Sous B,Stream,Apps", Order());

        // Une sous-page ne sort pas de son groupe, et une page ne se pose pas sur elle-même ou sous elle-même
        Assert.Null(editor.DropAnchor(Row("Sous B"), Row("C")));
        Assert.Null(editor.DropAnchor(Row("B"), Row("Sous B")));
        Assert.Null(editor.DropAnchor(Row("B"), Row("B")));
    }

    [Fact]
    public void MovePageArrows_FollowTheSelectedPage()
    {
        var profile = DefaultProfile.Create();
        var b = profile.AddPage("B");
        var editor = new EditorViewModel(profile);
        editor.ShowPage(b.Id);
        Assert.False(editor.MovePageDownCommand.CanExecute(null));

        editor.MovePageUpCommand.Execute(null);
        editor.MovePageUpCommand.Execute(null);

        Assert.Equal("B", editor.Pages[0].Page.Name);
        Assert.False(editor.MovePageUpCommand.CanExecute(null));
        Assert.True(editor.MovePageDownCommand.CanExecute(null));
    }

    [Fact]
    public void MultiAction_StepsCanBeAddedMovedAndRemoved()
    {
        var editor = NewEditor();
        var tile = editor.Tiles[0];
        var slot = tile.Action!;
        slot.SelectedKind = ActionSlot.MainKinds.Single(k => k.Kind == ActionKind.Multi);
        Assert.Equal("Ajoutez au moins une étape.", tile.ActionError);

        slot.AddStep();
        slot.AddStep(ActionKind.Delay);
        slot.AddStep();
        Assert.Equal(3, slot.Steps.Count);
        Assert.Equal("Étape 1 : capturez ou saisissez un raccourci.", tile.ActionError);

        slot.Steps[0].Keys = "Ctrl+F1";
        slot.Steps[2].SelectedKind = ActionSlot.StepKinds.Single(k => k.Kind == ActionKind.Media);
        slot.Steps[1].DelaySeconds = 1.5m;
        Assert.Null(tile.ActionError);
        Assert.True(tile.CanTest);

        slot.MoveStep(slot.Steps[2], -1);
        var steps = ((MultiAction)tile.Def!.Action!).Steps;
        Assert.Equal([new HotkeyAction("Ctrl+F1"), new MediaAction(MediaCommand.PlayPause), new DelayAction(1500)], steps);
        Assert.Equal("Étape 3", slot.Steps[2].StepTitle);

        slot.RemoveStep(slot.Steps[0]);
        Assert.Equal([new MediaAction(MediaCommand.PlayPause), new DelayAction(1500)], ((MultiAction)tile.Def.Action!).Steps);
        Assert.True(editor.IsDirty);
        Assert.DoesNotContain(ActionSlot.StepKinds, k => k.Kind is ActionKind.Multi or ActionKind.Folder);
    }

    [Fact]
    public void LongPress_IsOptional_AndChecked()
    {
        var editor = NewEditor();
        var tile = editor.Tiles[0];
        Assert.Equal(ActionKind.None, tile.LongPress!.Kind);
        Assert.False(tile.CanTestLong);

        tile.LongPress.SelectedKind = ActionSlot.LongKinds.Single(k => k.Kind == ActionKind.Url);
        Assert.Equal("Appui long : saisissez une adresse.", tile.ActionError);

        tile.LongPress.Url = "twitch.tv";
        Assert.Null(tile.ActionError);
        Assert.True(tile.CanTestLong);
        Assert.Equal(new OpenUrlAction("twitch.tv"), tile.Def!.LongAction);
        Assert.Equal(new OpenUrlAction("twitch.tv"), editor.Snapshot().Pages[0].Buttons.Single(b => b.Id == tile.Def.Id).LongAction);
    }

    [Fact]
    public void AppVolume_PicksARunningApp_AndNamesTheButton()
    {
        var editor = NewEditor();
        editor.ShowAudioApps([new("Discord", "Discord", 40, false), new("obs64", "OBS Studio", 100, false)]);
        editor.Place(Library.Groups.Single(g => g.Name == "Volume d'une application").Items[0], 11);
        var slot = editor.Tiles[11].Action!;
        Assert.True(slot.IsVolume);
        Assert.Equal("Choisissez l'application.", slot.ActionError);

        slot.AudioApp = slot.AudioApps.Single(a => a.Name == "obs64");
        Assert.Null(slot.ActionError);
        Assert.Equal("OBS Studio", editor.Tiles[11].Label);
        slot.AudioApp = slot.AudioApps.Single(a => a.Name == "Discord");
        Assert.Equal("Discord", editor.Tiles[11].Label);

        slot.VolumeStep = 5;
        slot.VolumeCommandChoice = ActionSlot.VolumeCommands.Single(o => o.Command == VolumeCommand.Down);
        Assert.Equal(new AppVolumeAction(VolumeCommand.Down, "Discord", 5), editor.Tiles[11].Def!.Action);

        // Application fermée : elle reste proposée, pour ne pas perdre le choix
        editor.ShowAudioApps([]);
        Assert.Equal("Discord", slot.AudioApp!.Name);
        Assert.True(slot.HasNoAudioApps);
    }

    [Fact]
    public void Twitch_ActionsAreEditedAndChecked()
    {
        var editor = NewEditor();
        var items = Library.Groups.Single(g => g.Name == "Twitch").Items;
        editor.Place(items.Single(i => i.Label == "Chat"), 11);
        var slot = editor.Tiles[11].Action!;
        Assert.True(slot.IsTwitch);
        Assert.True(slot.NeedsTwitchText);
        Assert.Equal("Saisissez le message.", slot.ActionError);
        Assert.Equal("Twitch n'est pas relié : « Régler… » de Twitch, à gauche.", slot.TwitchNotice);

        slot.TwitchText = "Bienvenue !";
        Assert.Null(slot.ActionError);

        // Le libellé suit la commande tant qu'il n'a pas été changé
        slot.TwitchCommandChoice = ActionSlot.TwitchCommands.Single(o => o.Command == TwitchCommand.Channel);
        Assert.Equal("Titre", editor.Tiles[11].Label);
        Assert.True(slot.IsTwitchChannel);
        Assert.Equal("Saisissez un titre, une catégorie, ou les deux.", slot.ActionError);
        slot.TwitchCategory = "Just Chatting";
        Assert.Null(slot.ActionError);
        Assert.Equal(new TwitchAction(TwitchCommand.Channel, Category: "Just Chatting"), editor.Tiles[11].Def!.Action);

        slot.TwitchCommandChoice = ActionSlot.TwitchCommands.Single(o => o.Command == TwitchCommand.Ad);
        Assert.Equal(60, slot.AdLength!.Seconds);
        slot.AdLength = ActionSlot.AdLengths.Single(o => o.Seconds == 180);
        Assert.Equal("3 min", slot.AdLength!.Text);

        editor.ShowTwitch(new EspDeck.Core.Twitch.TwitchState { Status = EspDeck.Core.Twitch.TwitchStatus.Linked, NeedsRelink = true });
        Assert.Contains("reliez de nouveau", slot.TwitchNotice);
        editor.ShowTwitch(new EspDeck.Core.Twitch.TwitchState { Status = EspDeck.Core.Twitch.TwitchStatus.Linked });
        Assert.False(slot.HasTwitchNotice);
    }

    [Fact]
    public void Timer_LibraryItemsAndLabels()
    {
        var editor = NewEditor();
        var items = Library.Groups.Single(g => g.Name == "Minuteur").Items;
        Assert.Contains(items, i => i.Action == new TimerAction(TimerCommand.Set, 5) && i.Label == "5 min");
        Assert.Equal([5, 10, 15, 30], items.Select(i => i.Action).OfType<TimerAction>()
                                           .Where(a => a.Command == TimerCommand.Add).Select(a => a.Minutes));

        editor.Place(items.Single(i => i.Label == "+5 min"), 11);
        var tile = editor.Tiles[11];
        Assert.True(tile.Action!.IsTimer);
        Assert.True(tile.Action.NeedsTimerMinutes);

        // Le libellé suit tant qu'il n'a pas été changé à la main
        tile.Action.TimerMinutes = 30;
        Assert.Equal("+30 min", tile.Label);
        tile.Action.TimerCommandChoice = ActionSlot.TimerCommands.Single(o => o.Command == TimerCommand.StartPause);
        Assert.Equal("Minuteur", tile.Label);
        Assert.False(tile.Action.NeedsTimerMinutes);
        Assert.Null(tile.ActionError);
    }

    [Fact]
    public void MoveTile_Swaps()
    {
        var editor = NewEditor();
        editor.MoveTile(0, 3);

        Assert.Equal("Micro", editor.Tiles[0].Label);
        Assert.Equal("Jeu", editor.Tiles[3].Label);
        Assert.Same(editor.Tiles[3], editor.SelectedTile);
    }

    [Fact]
    public void Grid3x3_HidesLastButtons_ButKeepsThem()
    {
        var editor = NewEditor();
        editor.Is3x3 = true;
        Assert.Equal(9, editor.Tiles.Count);
        Assert.Contains("3 masquées", editor.PageInfo);

        editor.Is4x3 = true;
        Assert.Equal("Apps", editor.Tiles[11].Label);
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public void Folder_CreatesLinkedChildPage_WithReservedBackTile()
    {
        var editor = NewEditor();
        editor.ShowPage("bureau");
        Assert.True(editor.AddToFreeSlot(Folder));
        var tile = editor.SelectedTile!;
        Assert.Equal(4, tile.Pos);
        Assert.Null(tile.ActionError);

        editor.ShowPage(tile.Def!.Nav);
        Assert.True(editor.IsChildPage);
        Assert.True(editor.Tiles[0].IsBack);

        editor.Place(Mute, 0);
        Assert.False(editor.Tiles[0].HasButton);
        editor.AddToFreeSlot(Mute);
        Assert.Equal("Muet", editor.Tiles[1].Label);
        editor.MoveTile(1, 0);
        Assert.Equal("Muet", editor.Tiles[1].Label);
    }

    [Fact]
    public void FolderPage_TakesButtonName_UnlessRenamed()
    {
        var editor = NewEditor();
        editor.ShowPage("bureau");
        editor.AddToFreeSlot(Folder);
        var tile = editor.SelectedTile!;

        tile.Label = "Son";
        Assert.Equal("Son", tile.NavTarget!.Name);

        editor.ShowPage(tile.Def!.Nav);
        editor.PageName = "Réglages du son"; // nom choisi : il reste
        editor.ShowParentPage();
        editor.Tiles[4].Label = "Audio";
        Assert.Equal("Réglages du son", editor.Tiles[4].NavTarget!.Name);

        // Une touche qui mène à une page principale ne la renomme pas
        editor.Tiles[4].NavTarget = editor.NavTargets.Single(p => p.Name == "Stream");
        editor.Tiles[4].Label = "Stream";
        editor.Tiles[4].Label = "Retour au stream";
        Assert.Contains(editor.Pages, p => p.Name == "Stream");
    }

    [Fact]
    public void UnnamedFolderPages_AreNamedOnLoad()
    {
        var editor = new EditorViewModel(ProfileStore.Deserialize("""
            {"pages":[{"id":"a","name":"A","buttons":[{"pos":0,"id":"x","label":"Son","nav":"b"}]},{"id":"b","name":"Dossier","parent":"a"}]}
            """));
        Assert.Equal("Son", editor.Pages[1].Name);
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public void FullPage_RefusesNewButton()
    {
        Assert.False(NewEditor().AddToFreeSlot(Mute));
    }

    [Fact]
    public void RemovePage_PromotesChildren_AndMovesStartPage()
    {
        var editor = NewEditor();
        editor.RemovePageCommand.Execute(null); // "stream", page de départ et parent de "apps"

        var profile = editor.Snapshot();
        Assert.Equal(["apps", "bureau"], profile.Pages.Select(p => p.Id));
        Assert.Null(profile.Pages[0].Parent);
        Assert.Equal("apps", profile.StartPage);

        editor.RemovePageCommand.Execute(null);
        Assert.False(editor.RemovePageCommand.CanExecute(null));
    }

    [Fact]
    public void RemovingFolderButton_FlagsPageAsUnreachable()
    {
        var editor = NewEditor();
        Assert.DoesNotContain(editor.Pages, p => p.IsUnreachable);

        editor.SelectedTile = editor.Tiles[11];
        editor.RemoveButtonCommand.Execute(null);

        Assert.Equal("Apps", Assert.Single(editor.Pages, p => p.IsUnreachable).Name);
    }

    [Fact]
    public void Kind_SwitchesActionAndReportsWhatIsMissing()
    {
        var editor = NewEditor();
        var tile = editor.Tiles[0];

        tile.SelectedKind = TileViewModel.Kinds.Single(k => k.Kind == ActionKind.Url);
        Assert.NotNull(tile.ActionError);
        Assert.False(tile.CanTest);
        tile.Url = "https://exemple.fr";
        Assert.True(tile.CanTest);

        tile.SelectedKind = TileViewModel.Kinds.Single(k => k.Kind == ActionKind.Hotkey);
        tile.Keys = "Ctrl+Blop";
        Assert.Contains("Blop", tile.ActionError);
        tile.Keys = "Ctrl+B";
        Assert.Null(tile.ActionError);
        Assert.Equal(new HotkeyAction("Ctrl+B"), editor.Snapshot().Pages[0].Buttons.First(b => b.Pos == 0).Action);
    }

    [Fact]
    public void Editor_DoesNotTouchOriginalProfile()
    {
        var profile = DefaultProfile.Create();
        var editor = new EditorViewModel(profile);
        editor.Tiles[0].Label = "Autre";
        Assert.Equal("Jeu", profile.Pages[0].Buttons[0].Label);
    }

    [Fact]
    public void AddStatsPage_ShowsSixCards_AndNoButtons()
    {
        var editor = NewEditor();
        editor.AddStatsPageCommand.Execute(null);

        Assert.True(editor.IsStatsPage);
        Assert.True(editor.IsDirty);
        Assert.Empty(editor.Tiles);
        Assert.Equal(6, editor.StatCards.Count);
        Assert.Equal("Statistiques", editor.PageName);
        Assert.False(editor.SelectedPage!.IsChild); // page principale : on y arrive en glissant le doigt
        Assert.False(editor.AddToFreeSlot(Mute));

        editor.ShowStats(new Dictionary<string, StatItem> { ["viewers"] = new("viewers", "42", "normal") });
        Assert.Equal("42", editor.StatCards.Single(c => c.Id == "viewers").Value);
        Assert.Equal("—", editor.StatCards.Single(c => c.Id == "sub").Value);

        Assert.True(editor.Snapshot().Pages.Single(p => p.IsStats).Stats!.Count == 6);
    }
}
