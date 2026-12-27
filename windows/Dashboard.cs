using System.IO;
using System.Windows.Automation;
using System.Windows.Threading;
using W = System.Windows;
using C = System.Windows.Controls;
using I = System.Windows.Input;
using M = System.Windows.Media;
using B = System.Windows.Media.Imaging;

namespace PocketPlayer;

internal sealed partial class Dashboard : W.Window
{
    private const string Play = "ic_play";
    private const string Pause = "ic_pause";
    private const string Previous = "ic_previous";
    private const string Next = "ic_next";
    private const string Logo = "ic_logo";
    private const string Gear = "ic_settings";
    private const string CloseGlyph = "ic_close";
    private const string Phone = "ic_phone";
    private const string Computer = "ic_monitor";
    private const string SourcesGlyph = "ic_source";

    private readonly Identity identity;
    private readonly Media media;
    private readonly PcMediaTarget pcTarget;
    private readonly PhoneMediaTarget phoneTarget;
    private readonly SecureClipboard secureClipboard = new();
    private readonly DispatcherTimer timer;
    private readonly W.Style buttonStyle;
    private readonly C.ControlTemplate seekTemplate;
    private readonly C.ControlTemplate volumeTemplate;
    private readonly C.ControlTemplate drawerScrollTemplate;
    private readonly C.ControlTemplate settingSwitchTemplate;
    private readonly Dictionary<string, B.BitmapImage> artCache = new();
    private readonly Queue<string> artCacheOrder = new();

    private IMediaTarget activeTarget;
    private ThemePalette palette;
    private string? dynamicCoverAccent;
    private Page currentPage = Page.Player;
    private SettingsSubPage settingsSub = SettingsSubPage.Root;
    private bool miniMode;
    private double savedWidth = 765, savedHeight = 582;

    // Sleep timer: either timed (sleepUntilMs > 0) or end-of-track (sleepAtTrackEnd)
    private long sleepUntilMs;
    private bool sleepAtTrackEnd;
    private string? sleepTrackSignature;

    private C.Grid root = null!;
    private C.Grid? overlay;
    private C.Border? modalCard;
    private C.ScrollViewer? pageScroll;
    private C.StackPanel pageHost = null!;
    private C.StackPanel? sourcesHost;
    private string? sourcesSignature;

    private C.Button? updateNotice;
    private C.Button? checkUpdateButton, installUpdateButton;
    private C.TextBlock? updateDetails;
    private ReleaseUpdates.Release? availableUpdate;
    private string updateStatus = "";
    private bool checkingUpdates, installingUpdate;
    private long nextUpdateCheck;

    private C.Button headerBack = null!;
    private C.Border brandBadge = null!;
    private C.TextBlock headerTitle = null!, headerSubtitle = null!;
    private C.Button pcSwitch = null!, phoneSwitch = null!, connectQuickButton = null!;
    private System.Windows.Shapes.Ellipse phoneDot = null!;
    private C.Button? sleepChip, audioChip;

    private C.TextBlock? song, details;
    private C.Button? detailsButton;
    private C.Image? artwork;
    private W.FrameworkElement? artworkPlaceholder;
    private C.Button? previous, toggle, next;
    private C.Slider? seek, volumeSlider;
    private C.TextBlock? volumeValue;
    private C.Button? volumeButton;
    private C.Primitives.Popup? volumePopup;
    private C.Button? dislike, like;
    private readonly DispatcherTimer volumeCommit = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer volumeDismiss = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private bool syncingVolume, keyboardVolume;
    private long volumeQuietUntil;
    private C.StackPanel? timelinePanel;
    private C.TextBlock? elapsed, duration;
    private W.FrameworkElement? playGlyph;
    private readonly Dictionary<Page, C.Button> dockButtons = new();

    private Source? current, seeking;
    private Modal modal;
    private string? payload, artKey;
    private Identity.PairAttempt? displayedAttempt;
    private (string PairKey, string DeviceName)? unpairTarget;
    private W.Point? appearanceOrigin;
    private long revision = -1;
    private bool paired, playing, firstShow = true, exiting;
    private string lastPhoneStatus = "";
    private volatile string? activeAudioName;
    private long nextAudioPoll;
    private int pollingAudio;

    public Dashboard(Identity identity, Media media, PhoneRemote phone)
    {
        this.identity = identity;
        this.media = media;
        pcTarget = new PcMediaTarget(media);
        phoneTarget = new PhoneMediaTarget(phone);
        activeTarget = identity.StartWithPhone ? phoneTarget : pcTarget;

        volumeDismiss.Tick += (_, _) =>
        {
            volumeDismiss.Stop();
            if (volumeButton is not null && !volumeButton.IsMouseOver &&
                volumePopup?.Child is { IsMouseOver: false, IsMouseCaptureWithin: false } child &&
                (!keyboardVolume || !child.IsKeyboardFocusWithin))
                CloseVolume();
        };
        volumeCommit.Tick += async (_, _) =>
        {
            volumeCommit.Stop();
            if (volumeSlider is null) return;
            int level = (int)Math.Round(volumeSlider.Value * 100);
            try { await activeTarget.SetVolumeAsync(level); }
            catch (Exception error) { Diagnostics.Record("volume", "set_failed", error); }
        };

        Title = Program.Title;
        Width = savedWidth;
        Height = savedHeight;
        WindowStartupLocation = W.WindowStartupLocation.CenterScreen;
        ResizeMode = W.ResizeMode.CanResize;
        MinWidth = 580;
        MinHeight = 540;
        FontFamily = new M.FontFamily(new Uri("pack://application:,,,/"), "./Fonts/#Google Sans");
        UseLayoutRounding = true;

        buttonStyle = UiTemplates.CreateButtonStyle();
        settingSwitchTemplate = UiTemplates.CreateSwitchTemplate();
        seekTemplate = UiTemplates.CreateTrackTemplate(wavy: true);
        volumeTemplate = UiTemplates.CreateTrackTemplate(wavy: false);
        drawerScrollTemplate = UiTemplates.CreateDrawerScrollTemplate();

        palette = ResolvePalette();
        Build();
        timer = new() { Interval = TimeSpan.FromMilliseconds(160) };
        timer.Tick += (_, _) => Refresh();

        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                Refresh();
                timer.Start();
                if (firstShow && !identity.Paired) StartPairing();
                firstShow = false;
            }
            else
            {
                timer.Stop();
                CloseVolume();
                CloseModal(animate: false);
            }
        };
        Closing += (_, args) =>
        {
            if (exiting) return;
            args.Cancel = true;
            Hide();
        };
        Closed += (_, _) =>
        {
            timer.Stop();
            volumeCommit.Stop();
            volumeDismiss.Stop();
            secureClipboard.ClearIfUnchanged();
        };
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == I.Key.Escape && volumePopup is { IsOpen: true })
            {
                bool restoreFocus = volumePopup.Child.IsKeyboardFocusWithin;
                CloseVolume();
                if (restoreFocus) volumeButton?.Focus();
                args.Handled = true;
                return;
            }
            if (args.Key == I.Key.Escape && modal != Modal.None)
            {
                DismissModal();
                args.Handled = true;
                return;
            }
            if (args.Key == I.Key.Escape && currentPage == Page.Settings && settingsSub != SettingsSubPage.Root)
            {
                NavigateSettingsBack();
                args.Handled = true;
                return;
            }
            if (modal == Modal.None && (volumePopup is null || !volumePopup.IsOpen) &&
                (currentPage == Page.Player || miniMode) && HandlePlaybackShortcut(args))
                args.Handled = true;
        };
        Deactivated += (_, _) => CloseVolume();
        SourceInitialized += (_, _) => palette.ApplyTitleBar(this);
    }

    public void CloseProgram() { exiting = true; Close(); }

    public void ToggleMiniMode() => SetMiniMode(!miniMode);

    private ThemePalette ResolvePalette() =>
        ThemePalette.Resolve(identity, identity.DynamicAccent ? dynamicCoverAccent : null);

    private void ClearPlayerRefs()
    {
        song = details = elapsed = duration = volumeValue = null;
        detailsButton = previous = toggle = next = volumeButton = dislike = like = updateNotice = sleepChip = audioChip = null;
        artwork = null;
        artworkPlaceholder = playGlyph = null;
        seek = volumeSlider = null;
        timelinePanel = null;
        volumePopup = null;
        checkUpdateButton = installUpdateButton = null;
        updateDetails = null;
    }

    private void Build()
    {
        CloseVolume();
        volumeCommit.Stop();
        volumeQuietUntil = 0;
        ClearPlayerRefs();
        sourcesHost = null;
        sourcesSignature = null;

        root = new C.Grid { Background = palette.Background };
        Content = root;

        if (miniMode)
        {
            BuildMiniPlayer();
            revision = -1;
            artKey = null;
            ReadMedia(animate: false);
            palette.ApplyTitleBar(this);
            return;
        }

        // Fixed 3-row shell matching Android design code: Header | Scrollable Page | Pinned Bottom Dock
        var shell = new C.Grid { Margin = new W.Thickness(26, 18, 26, 16) };
        shell.RowDefinitions.Add(new C.RowDefinition { Height = W.GridLength.Auto });
        shell.RowDefinitions.Add(new C.RowDefinition { Height = new W.GridLength(1, W.GridUnitType.Star) });
        shell.RowDefinitions.Add(new C.RowDefinition { Height = W.GridLength.Auto });
        root.Children.Add(shell);

        var header = BuildHeader();
        C.Grid.SetRow(header, 0);
        shell.Children.Add(header);

        pageScroll = new C.ScrollViewer
        {
            VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto,
            Template = drawerScrollTemplate,
            Foreground = palette.Accent,
            Background = palette.Raised,
            Margin = new W.Thickness(0, 14, 0, 12)
        };
        pageHost = new C.StackPanel { Margin = new W.Thickness(0, 0, 4, 4) };
        pageScroll.Content = pageHost;
        C.Grid.SetRow(pageScroll, 1);
        shell.Children.Add(pageScroll);

        var dock = BuildDock();
        C.Grid.SetRow(dock, 2);
        shell.Children.Add(dock);

        RenderCurrentPage(animate: false);

        revision = -1;
        artKey = null;
        ReadMedia(animate: false);
        RefreshVolume();
        ReadDevice();
        palette.ApplyTitleBar(this);
    }

    private C.DockPanel BuildHeader()
    {
        var header = new C.DockPanel { LastChildFill = true, MinHeight = 50 };

        var rightControls = new C.StackPanel
        {
            Orientation = C.Orientation.Horizontal,
            VerticalAlignment = W.VerticalAlignment.Center
        };

        var switcher = new C.Border
        {
            Background = palette.Raised,
            CornerRadius = new W.CornerRadius(18),
            Padding = new W.Thickness(3),
            VerticalAlignment = W.VerticalAlignment.Center
        };
        var seg = new C.StackPanel { Orientation = C.Orientation.Horizontal };
        pcSwitch = CreateSegmentButton(UiText.Text("ПК"), Computer, () => SelectTarget(false));
        phoneSwitch = CreateSegmentButton(UiText.Text("Телефон"), Phone, () => SelectTarget(true), withDot: true);
        seg.Children.Add(pcSwitch);
        seg.Children.Add(phoneSwitch);
        switcher.Child = seg;
        rightControls.Children.Add(switcher);

        connectQuickButton = Button(UiText.Text("Подключить"), StartPairing, primary: true);
        connectQuickButton.MinHeight = 36;
        connectQuickButton.Tag = new W.CornerRadius(16);
        connectQuickButton.Margin = new W.Thickness(8, 0, 0, 0);
        connectQuickButton.Padding = new W.Thickness(12, 4, 12, 4);
        SpringPress(connectQuickButton);
        rightControls.Children.Add(connectQuickButton);

        C.DockPanel.SetDock(rightControls, C.Dock.Right);
        header.Children.Add(rightControls);

        var brand = new C.StackPanel { Orientation = C.Orientation.Horizontal, VerticalAlignment = W.VerticalAlignment.Center };
        headerBack = IconButton(UiText.Text("Назад"), "ic_left", 40, 40, false, NavigateSettingsBack);
        headerBack.Tag = new W.CornerRadius(14);
        headerBack.Visibility = W.Visibility.Collapsed;
        brand.Children.Add(headerBack);

        brandBadge = new C.Border
        {
            Width = 44, Height = 44, CornerRadius = new W.CornerRadius(14), Background = palette.Accent,
            Child = Glyph(Logo, palette.OnAccent, 24),
        };
        brand.Children.Add(brandBadge);

        var brandText = new C.StackPanel { Margin = new W.Thickness(12, 0, 12, 0), VerticalAlignment = W.VerticalAlignment.Center };
        headerTitle = Text(Program.Title, 25, palette.Text, true);
        headerTitle.TextTrimming = W.TextTrimming.CharacterEllipsis;
        brandText.Children.Add(headerTitle);
        headerSubtitle = Text(Environment.MachineName, 12, palette.Muted);
        headerSubtitle.TextTrimming = W.TextTrimming.CharacterEllipsis;
        brandText.Children.Add(headerSubtitle);
        brand.Children.Add(brandText);
        header.Children.Add(brand);

        PaintTarget();
        return header;
    }

    private C.Button CreateSegmentButton(string label, string icon, Action click, bool withDot = false)
    {
        var btn = Button(label, click);
        btn.MinHeight = 32;
        btn.Padding = new W.Thickness(10, 4, 11, 4);
        btn.Tag = new W.CornerRadius(15);
        var row = new C.StackPanel { Orientation = C.Orientation.Horizontal, VerticalAlignment = W.VerticalAlignment.Center };
        row.Children.Add(Glyph(icon, palette.Text, 15));
        var txt = Text(label, 13, palette.Text, true);
        txt.Margin = new W.Thickness(6, 0, 0, 0);
        row.Children.Add(txt);
        if (withDot)
        {
            phoneDot = new System.Windows.Shapes.Ellipse
            {
                Width = 7, Height = 7, Margin = new W.Thickness(6, 0, 0, 0),
                VerticalAlignment = W.VerticalAlignment.Center, Fill = palette.Muted
            };
            row.Children.Add(phoneDot);
        }
        btn.Content = row;
        SpringPress(btn);
        return btn;
    }

    private void NavigatePage(Page destination)
    {
        if (currentPage == destination)
        {
            if (destination == Page.Settings && settingsSub != SettingsSubPage.Root)
            {
                OpenSettingsSub(SettingsSubPage.Root);
                return;
            }
            if (destination == Page.Player) toggle?.Focus();
            return;
        }
        CloseVolume();
        currentPage = destination;
        if (destination != Page.Settings) settingsSub = SettingsSubPage.Root;
        PaintDock();
        RenderCurrentPage(animate: true);
        if (currentPage == Page.Player)
        {
            revision = -1;
            artKey = "\0";
            ReadMedia(animate: false);
            RefreshVolume();
        }
    }

    private void OpenSettingsSub(SettingsSubPage sub, bool animate = true)
    {
        currentPage = Page.Settings;
        settingsSub = sub;
        PaintDock();
        RenderCurrentPage(animate);
    }

    private void NavigateSettingsBack()
    {
        if (settingsSub == SettingsSubPage.Color) OpenSettingsSub(SettingsSubPage.Appearance);
        else if (settingsSub != SettingsSubPage.Root) OpenSettingsSub(SettingsSubPage.Root);
    }

    private void RenderCurrentPage(bool animate)
    {
        CloseVolume();
        ClearPlayerRefs();
        pageHost.Children.Clear();
        sourcesHost = null;
        sourcesSignature = null;

        bool inSettingsSub = currentPage == Page.Settings && settingsSub != SettingsSubPage.Root;
        headerBack.Visibility = inSettingsSub ? W.Visibility.Visible : W.Visibility.Collapsed;
        brandBadge.Visibility = inSettingsSub ? W.Visibility.Collapsed : W.Visibility.Visible;

        headerTitle.Text = currentPage switch
        {
            Page.Sources => UiText.Text("Источники"),
            Page.Settings => settingsSub switch
            {
                SettingsSubPage.Appearance => UiText.Text("Оформление"),
                SettingsSubPage.Color => UiText.Text("Свой цвет"),
                SettingsSubPage.Language => UiText.Text("Язык"),
                SettingsSubPage.Update => UiText.Text("Обновления"),
                SettingsSubPage.Diagnostics => UiText.Text("Диагностика"),
                SettingsSubPage.AudioOutputs => UiText.Text("Аудиовыход"),
                SettingsSubPage.Device => UiText.Text("Телефон"),
                _ => UiText.Text("Настройки")
            },
            _ => Program.Title
        };

        switch (currentPage)
        {
            case Page.Player:
                pageHost.Children.Add(BuildPlayerCard());
                pageHost.Children.Add(BuildQuickBar());
                updateNotice = Button("", () => OpenSettingsSub(SettingsSubPage.Update), primary: true);
                updateNotice.Margin = new W.Thickness(0, 12, 0, 0);
                updateNotice.HorizontalAlignment = W.HorizontalAlignment.Center;
                pageHost.Children.Add(updateNotice);
                PaintUpdateNotice();
                break;
            case Page.Sources:
                sourcesHost = new C.StackPanel();
                pageHost.Children.Add(sourcesHost);
                RenderSourcesPage();
                break;
            case Page.Settings:
                switch (settingsSub)
                {
                    case SettingsSubPage.Root: RenderSettingsPage(pageHost); break;
                    case SettingsSubPage.Appearance: AppearanceSettings(pageHost); break;
                    case SettingsSubPage.Color: CustomColor(pageHost); break;
                    case SettingsSubPage.Language: LanguageSettings(pageHost); break;
                    case SettingsSubPage.Update: ShowUpdates(pageHost); break;
                    case SettingsSubPage.Diagnostics: ShowDiagnostics(pageHost); break;
                    case SettingsSubPage.AudioOutputs: ShowAudioOutputs(pageHost); break;
                    case SettingsSubPage.Device: ManageDevice(pageHost); break;
                }
                break;
        }

        pageScroll?.ScrollToTop();
        if (animate && Motion)
        {
            var slide = new M.TranslateTransform();
            pageHost.RenderTransform = slide;
            slide.BeginAnimation(M.TranslateTransform.YProperty, UiTemplates.Ease(10, 0, 180));
            pageHost.BeginAnimation(OpacityProperty, UiTemplates.Ease(.65, 1, 160));
        }
    }

    private C.Border BuildPlayerCard()
    {
        var playerCard = Card(20);
        playerCard.CornerRadius = new W.CornerRadius(28);
        var playerRow = new C.DockPanel { LastChildFill = true };

        var artFrame = new C.Border
        {
            Width = 152, Height = 152, CornerRadius = new W.CornerRadius(26),
            Margin = new W.Thickness(0, 0, 22, 0), Background = palette.Raised
        };
        var artGrid = new C.Grid();
        artGrid.SizeChanged += (_, _) => artGrid.Clip = new M.RectangleGeometry(
            new W.Rect(0, 0, artGrid.ActualWidth, artGrid.ActualHeight), 26, 26);
        artworkPlaceholder = Glyph("ic_note", palette.Accent, 64);
        artwork = new C.Image { Stretch = M.Stretch.UniformToFill };
        AutomationProperties.SetName(artwork, UiText.Text("Обложка"));
        artGrid.Children.Add(artworkPlaceholder);
        artGrid.Children.Add(artwork);
        artFrame.Child = artGrid;
        C.DockPanel.SetDock(artFrame, C.Dock.Left);
        playerRow.Children.Add(artFrame);

        var playerDetails = new C.StackPanel { VerticalAlignment = W.VerticalAlignment.Center };
        song = Text("", 23, palette.Text, true);
        song.TextTrimming = W.TextTrimming.CharacterEllipsis;
        song.Margin = new W.Thickness(0, 4, 0, 0);
        playerDetails.Children.Add(song);

        details = Text("", 13, palette.Muted);
        details.TextTrimming = W.TextTrimming.CharacterEllipsis;
        detailsButton = Button("", () => NavigatePage(Page.Sources));
        detailsButton.Content = details;
        detailsButton.Background = M.Brushes.Transparent;
        detailsButton.Padding = new W.Thickness(0, 2, 4, 2);
        detailsButton.MinHeight = 0;
        detailsButton.HorizontalAlignment = W.HorizontalAlignment.Left;
        detailsButton.HorizontalContentAlignment = W.HorizontalAlignment.Left;
        detailsButton.Margin = new W.Thickness(0, 3, 0, 0);
        playerDetails.Children.Add(detailsButton);

        playerDetails.Children.Add(BuildTimeline());

        var playbackRow = new C.Grid { Margin = new W.Thickness(0, 10, 0, 0) };
        playbackRow.ColumnDefinitions.Add(new C.ColumnDefinition());
        playbackRow.ColumnDefinitions.Add(new C.ColumnDefinition { Width = W.GridLength.Auto });
        playbackRow.ColumnDefinitions.Add(new C.ColumnDefinition { MinWidth = 52 });
        var controls = new C.StackPanel { Orientation = C.Orientation.Horizontal };
        const int trackSize = 44, ratingSize = 40;
        previous = IconButton(UiText.Text("Предыдущий трек"), Previous, trackSize, trackSize, false, () => Command("previous"));
        toggle = IconButton(UiText.Text("Воспроизвести"), Play, 68, 58, true, () => Command("toggle"));
        toggle.Tag = new W.CornerRadius(26, 20, 25, 20);
        SpringPress(toggle);
        playGlyph = (W.FrameworkElement)toggle.Content;
        playGlyph.RenderTransformOrigin = new W.Point(.5, .5);
        toggle.Margin = new W.Thickness(6, 0, 6, 0);
        next = IconButton(UiText.Text("Следующий трек"), Next, trackSize, trackSize, false, () => Command("next"));
        dislike = IconButton(UiText.Text("Дизлайк"), "ic_dislike", ratingSize, ratingSize, false, () => Command("dislike"));
        like = IconButton(UiText.Text("Лайк"), "ic_like", ratingSize, ratingSize, false, () => Command("like"));
        dislike.Margin = new W.Thickness(0, 0, 5, 0);
        like.Margin = new W.Thickness(5, 0, 0, 0);
        var squareButtons = new[] { (previous, trackSize), (next, trackSize), (dislike, ratingSize), (like, ratingSize) };
        foreach (var (button, _) in squareButtons)
        {
            button.Tag = new W.CornerRadius(16);
            button.Padding = new W.Thickness(0);
        }
        controls.Children.Add(dislike);
        controls.Children.Add(previous);
        controls.Children.Add(toggle);
        controls.Children.Add(next);
        controls.Children.Add(like);
        playbackRow.SizeChanged += (_, args) =>
        {
            int reduction = args.NewSize.Width < 340 ? 6 : 0;
            foreach (var (button, size) in squareButtons) button.Width = button.Height = size - reduction;
        };
        C.Grid.SetColumn(controls, 1);
        playbackRow.Children.Add(controls);
        BuildVolume(playbackRow);
        playerDetails.Children.Add(playbackRow);
        playerRow.Children.Add(playerDetails);
        playerCard.Child = playerRow;
        return playerCard;
    }

    private C.WrapPanel BuildQuickBar()
    {
        var bar = new C.WrapPanel
        {
            HorizontalAlignment = W.HorizontalAlignment.Center,
            Margin = new W.Thickness(0, 14, 0, 0)
        };

        sleepChip = Button(SleepTimerLabel(), () => OpenModal(Modal.SleepTimer));
        sleepChip.Tag = new W.CornerRadius(16);
        sleepChip.MinHeight = 36;
        sleepChip.Padding = new W.Thickness(13, 5, 13, 5);
        sleepChip.Margin = new W.Thickness(4);
        sleepChip.FontSize = 13;
        SpringPress(sleepChip);
        bar.Children.Add(sleepChip);

        audioChip = Button(AudioChipLabel(), () => OpenSettingsSub(SettingsSubPage.AudioOutputs));
        audioChip.Tag = new W.CornerRadius(16);
        audioChip.MinHeight = 36;
        audioChip.Padding = new W.Thickness(13, 5, 13, 5);
        audioChip.Margin = new W.Thickness(4);
        audioChip.FontSize = 13;
        SpringPress(audioChip);
        bar.Children.Add(audioChip);

        UpdateQuickChips();
        return bar;
    }

    private void BuildMiniPlayer()
    {
        var card = Card(12);
        card.CornerRadius = new W.CornerRadius(20);
        card.Margin = new W.Thickness(10);
        var row = new C.DockPanel { LastChildFill = true };

        var artFrame = new C.Border
        {
            Width = 64, Height = 64, CornerRadius = new W.CornerRadius(15),
            Margin = new W.Thickness(0, 0, 12, 0), Background = palette.Raised
        };
        var artGrid = new C.Grid();
        artGrid.SizeChanged += (_, _) => artGrid.Clip = new M.RectangleGeometry(
            new W.Rect(0, 0, artGrid.ActualWidth, artGrid.ActualHeight), 15, 15);
        artworkPlaceholder = Glyph("ic_note", palette.Accent, 28);
        artwork = new C.Image { Stretch = M.Stretch.UniformToFill };
        artGrid.Children.Add(artworkPlaceholder);
        artGrid.Children.Add(artwork);
        artFrame.Child = artGrid;
        C.DockPanel.SetDock(artFrame, C.Dock.Left);
        row.Children.Add(artFrame);

        var right = new C.StackPanel { Orientation = C.Orientation.Horizontal, VerticalAlignment = W.VerticalAlignment.Center };
        previous = IconButton(UiText.Text("Предыдущий трек"), Previous, 34, 34, false, () => Command("previous"));
        toggle = IconButton(UiText.Text("Воспроизвести"), Play, 42, 42, true, () => Command("toggle"));
        toggle.Margin = new W.Thickness(4, 0, 4, 0);
        playGlyph = (W.FrameworkElement)toggle.Content;
        playGlyph.RenderTransformOrigin = new W.Point(.5, .5);
        next = IconButton(UiText.Text("Следующий трек"), Next, 34, 34, false, () => Command("next"));
        var expand = IconButton(UiText.Text("Развернуть окно"), "ic_right", 32, 32, false, () => SetMiniMode(false));
        expand.Margin = new W.Thickness(6, 0, 0, 0);
        right.Children.Add(previous);
        right.Children.Add(toggle);
        right.Children.Add(next);
        right.Children.Add(expand);
        C.DockPanel.SetDock(right, C.Dock.Right);
        row.Children.Add(right);

        var info = new C.StackPanel { VerticalAlignment = W.VerticalAlignment.Center, Margin = new W.Thickness(0, 0, 8, 0) };
        song = Text("", 15, palette.Text, true);
        song.TextTrimming = W.TextTrimming.CharacterEllipsis;
        info.Children.Add(song);
        details = Text("", 12, palette.Muted);
        details.TextTrimming = W.TextTrimming.CharacterEllipsis;
        // NOTE: Do NOT attach details to detailsButton here; details belongs solely to info.Children!
        info.Children.Add(details);
        row.Children.Add(info);

        card.Child = row;
        root.Children.Add(card);
    }

    private void SetMiniMode(bool enable)
    {
        if (miniMode == enable) return;
        CloseModal(animate: false);
        CloseVolume();
        if (enable)
        {
            savedWidth = Width;
            savedHeight = Height;
            miniMode = true;
            Topmost = true;
            MinWidth = 390;
            MinHeight = 128;
            Width = 440;
            Height = 132;
        }
        else
        {
            miniMode = false;
            Topmost = false;
            MinWidth = 580;
            MinHeight = 540;
            Width = Math.Max(580, savedWidth);
            Height = Math.Max(540, savedHeight);
        }
        Build();
    }

    private C.Border BuildDock()
    {
        dockButtons.Clear();
        var tabs = new C.Primitives.UniformGrid { Rows = 1 };
        var actions = new W.Style(typeof(C.Button), buttonStyle);
        actions.Setters.Add(new W.Setter(C.Control.BackgroundProperty, M.Brushes.Transparent));
        var hover = new W.Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new W.Setter(C.Control.BackgroundProperty, palette.Card));
        actions.Triggers.Add(hover);
        var items = new (string Label, string Icon, Page Destination)[]
        {
            (UiText.Text("Плеер"), "ic_note", Page.Player),
            (UiText.Text("Источники"), SourcesGlyph, Page.Sources),
            (UiText.Text("Настройки"), Gear, Page.Settings)
        };
        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i];
            var tab = Button(item.Label, () => NavigatePage(item.Destination));
            tab.ClearValue(C.Control.BackgroundProperty);
            tab.Style = actions;
            tab.Margin = new W.Thickness(i == 0 ? 0 : 1, 0, i == items.Length - 1 ? 0 : 1, 0);
            var left = i == 0 ? 24 : 13;
            var right = i == items.Length - 1 ? 24 : 13;
            tab.Tag = new W.CornerRadius(left, right, right, left);
            var caption = new C.StackPanel { Tag = item.Icon };
            caption.Children.Add(Glyph(item.Icon, palette.Muted, 21));
            var label = Text(item.Label, 12, palette.Muted, false);
            label.HorizontalAlignment = W.HorizontalAlignment.Center;
            label.Margin = new W.Thickness(0, 3, 0, 0);
            caption.Children.Add(label);
            tab.Content = caption;
            SpringPress(tab);
            tabs.Children.Add(tab);
            dockButtons[item.Destination] = tab;
        }
        PaintDock();
        return new C.Border
        {
            Background = palette.Raised, CornerRadius = new W.CornerRadius(30), Padding = new W.Thickness(5),
            Height = 64, Width = 369, HorizontalAlignment = W.HorizontalAlignment.Center, Child = tabs
        };
    }

    private void PaintDock()
    {
        foreach (var (destination, tab) in dockButtons)
        {
            bool selected = destination == currentPage;
            if (selected) tab.Background = palette.DockSelection;
            else tab.ClearValue(C.Control.BackgroundProperty);
            var caption = (C.StackPanel)tab.Content;
            var ink = selected ? (palette.IsDark ? palette.Accent : palette.Text) : palette.Muted;
            caption.Children.RemoveAt(0);
            caption.Children.Insert(0, Glyph((string)caption.Tag, ink, 21));
            ((C.TextBlock)caption.Children[1]).Foreground = ink;
            ((C.TextBlock)caption.Children[1]).FontWeight = selected ? W.FontWeights.SemiBold : W.FontWeights.Normal;
            AutomationProperties.SetItemStatus(tab, selected ? UiText.Text("Выбрано") : "");
        }
    }

    private void SpringPress(C.Button button)
    {
        if (!Motion) return;
        var scale = new M.ScaleTransform(1, 1);
        button.RenderTransform = scale;
        button.RenderTransformOrigin = new W.Point(.5, .5);
        button.PreviewMouseLeftButtonDown += (_, _) => Resize(false);
        button.PreviewMouseLeftButtonUp += (_, _) => Resize(true);
        button.LostMouseCapture += (_, _) => Resize(true);
        void Resize(bool release)
        {
            scale.BeginAnimation(M.ScaleTransform.ScaleXProperty,
                release ? UiTemplates.Bounce(scale.ScaleX, 1, 265) : UiTemplates.Ease(scale.ScaleX, .94, 85));
            scale.BeginAnimation(M.ScaleTransform.ScaleYProperty,
                release ? UiTemplates.Bounce(scale.ScaleY, 1, 265) : UiTemplates.Ease(scale.ScaleY, .94, 85));
        }
    }

    private void Refresh()
    {
        if (!Program.IsDevelopment && Environment.TickCount64 >= nextUpdateCheck) _ = CheckUpdates();
        CheckSleepTimer();
        var colors = ResolvePalette();
        if (colors != palette)
        {
            var openModal = modal;
            var origin = appearanceOrigin;
            appearanceOrigin = null;
            var old = origin is not null && Motion ? Capture() : null;
            palette = colors;
            overlay = null;
            modalCard = null;
            Build();
            if (openModal != Modal.None) OpenModal(openModal, animate: false);
            if (old is not null && origin is W.Point hit) Reveal(old, hit);
        }
        var phoneStatus = phoneTarget.ReadState().Status;
        if (!miniMode && (paired != identity.Paired || (paired && phoneStatus != lastPhoneStatus)))
            ReadDevice();
        if (modal == Modal.Pairing && payload is not null && !identity.Pairing)
        {
            payload = null;
            if (identity.Paired) CloseModal();
            else OpenModal(Modal.Pairing, animate: false);
        }
        else if (modal == Modal.Pairing && displayedAttempt != identity.PendingPair)
        {
            OpenModal(Modal.Pairing, animate: false);
        }
        if (activeTarget.ExpirePendingState()) revision = -1;
        ReadMedia(animate: true);
        if (!miniMode && currentPage == Page.Sources) RenderSourcesPage();
        RefreshTimeline();
        if (!miniMode)
        {
            RefreshVolume();
            if (currentPage == Page.Player && !activeTarget.IsRemote && Environment.TickCount64 >= nextAudioPoll &&
                Interlocked.CompareExchange(ref pollingAudio, 1, 0) == 0)
            {
                nextAudioPoll = Environment.TickCount64 + 4000;
                _ = Task.Run(() =>
                {
                    try { activeAudioName = AudioOutputs.List().FirstOrDefault(d => d.IsDefault)?.Name; }
                    finally { Interlocked.Exchange(ref pollingAudio, 0); }
                });
            }
            UpdateQuickChips();
        }
    }

    private void ReadDevice()
    {
        paired = identity.Paired;
        lastPhoneStatus = paired ? phoneTarget.ReadState().Status : "";
        if (miniMode) return;
        connectQuickButton.Visibility = paired ? W.Visibility.Collapsed : W.Visibility.Visible;
        phoneSwitch.IsEnabled = paired;
        phoneDot.Fill = !paired ? palette.Muted : lastPhoneStatus switch
        {
            "ready" => ThemePalette.Brush(0x4CAF50),
            "permission" or "off" => ThemePalette.Brush(0xFFB300),
            _ => palette.Muted
        };
        headerSubtitle.Text = activeTarget.IsRemote
            ? $"{DeviceTitle()} · {PhoneStatusLabel(lastPhoneStatus)}"
            : Environment.MachineName;
    }

    private string PhoneStatusLabel(string status) => status switch
    {
        "ready" => UiText.Text("В сети"),
        "permission" => UiText.Text("Нет доступа к плеерам"),
        "off" => UiText.Text("В сети · управление выкл."),
        _ => UiText.Text("Не в сети")
    };

    private string DeviceTitle() => identity.PhoneName is { Length: > 0 } name ? name : UiText.Text("Телефон");

    private void PaintTarget()
    {
        if (miniMode || pcSwitch is null || phoneSwitch is null) return;
        bool remote = activeTarget.IsRemote;
        StyleSegment(pcSwitch, !remote, Computer);
        StyleSegment(phoneSwitch, remote, Phone);
        headerSubtitle.Text = remote
            ? $"{DeviceTitle()} · {PhoneStatusLabel(lastPhoneStatus)}"
            : Environment.MachineName;
    }

    private void StyleSegment(C.Button btn, bool active, string icon)
    {
        btn.Background = active ? palette.Accent : M.Brushes.Transparent;
        var ink = active ? palette.OnAccent : palette.Muted;
        var row = (C.StackPanel)btn.Content;
        row.Children.RemoveAt(0);
        row.Children.Insert(0, Glyph(icon, ink, 15));
        ((C.TextBlock)row.Children[1]).Foreground = ink;
        AutomationProperties.SetItemStatus(btn, active ? UiText.Text("Выбрано") : "");
    }

    private void SelectTarget(bool remote)
    {
        if (activeTarget.IsRemote == remote) return;
        if (remote && !identity.Paired) { StartPairing(); return; }
        CloseVolume();
        volumeCommit.Stop();
        volumeQuietUntil = 0;
        activeTarget.ClearPendingState();
        activeTarget = remote ? phoneTarget : pcTarget;
        seeking = null;
        revision = -1;
        artKey = "\0";
        sourcesSignature = null;
        PaintTarget();
        ReadMedia(animate: false);
        if (currentPage == Page.Sources) RenderSourcesPage();
        RefreshVolume();
        UpdateQuickChips();
    }

    private void ReadMedia(bool animate)
    {
        var state = activeTarget.ReadState();
        if (revision == state.Revision) return;
        revision = state.Revision;
        current = state.Selected;
        bool nextPlaying = activeTarget.ResolvePlayingState(current);

        // Update dynamic accent even when viewing Settings/Sources
        if (current?.Art != artKey)
        {
            artKey = current?.Art;
            byte[]? data = !identity.ShowArtwork || string.IsNullOrEmpty(artKey) ? null : activeTarget.ReadArtwork(artKey);
            if (identity.DynamicAccent)
                dynamicCoverAccent = ThemePalette.ExtractDominantHex(data);
            if (artwork is not null && artworkPlaceholder is not null)
            {
                artwork.Source = data is null || artKey is null ? null : CachedBitmap(artKey, data);
                artworkPlaceholder.Visibility = artwork.Source is null ? W.Visibility.Visible : W.Visibility.Collapsed;
            }
        }

        if (song is null || details is null) return;
        song.Text = current is null ? UiText.Text("Сейчас ничего не играет")
            : string.IsNullOrWhiteSpace(current.Title) ? current.App : current.Title;
        details.Text = current is null ? "" :
            (string.IsNullOrWhiteSpace(current.Artist) ? current.App : $"{current.Artist}  ·  {current.App}") + (miniMode ? "" : "  ›");
        if (detailsButton is not null)
            detailsButton.Visibility = details.Text.Length == 0 ? W.Visibility.Collapsed : W.Visibility.Visible;
        if (!miniMode && like is not null && dislike is not null)
        {
            bool canLike = ((current?.Rating ?? 0) & 1) != 0;
            bool canDislike = ((current?.Rating ?? 0) & 2) != 0;
            like.Visibility = canLike ? W.Visibility.Visible : canDislike ? W.Visibility.Hidden : W.Visibility.Collapsed;
            dislike.Visibility = canDislike ? W.Visibility.Visible : canLike ? W.Visibility.Hidden : W.Visibility.Collapsed;
            int selectedRating = current?.RatingSelected ?? 0;
            PaintRating(like, "ic_like", (selectedRating & 1) != 0);
            PaintRating(dislike, "ic_dislike", (selectedRating & 2) != 0);
        }
        if (previous is not null) previous.IsEnabled = current?.Previous == true;
        if (next is not null) next.IsEnabled = current?.Next == true;
        if (toggle is not null) toggle.IsEnabled = current?.Toggle == true;
        SetPlayIcon(nextPlaying, animate);
        RefreshTimeline();
    }

    private B.BitmapImage? CachedBitmap(string key, byte[] data)
    {
        if (artCache.TryGetValue(key, out var cached)) return cached;
        try
        {
            var decoded = UiTemplates.DecodeBitmap(data);
            artCache[key] = decoded;
            artCacheOrder.Enqueue(key);
            while (artCacheOrder.Count > 10)
                artCache.Remove(artCacheOrder.Dequeue());
            return decoded;
        }
        catch (Exception error) when (error is IOException or NotSupportedException or FileFormatException)
        {
            return null;
        }
    }

    private void SetSleepTimerMinutes(int minutes)
    {
        sleepAtTrackEnd = false;
        sleepTrackSignature = null;
        sleepUntilMs = minutes > 0 ? Environment.TickCount64 + minutes * 60_000L : 0;
        CloseModal();
        UpdateQuickChips();
    }

    private void SetSleepAtTrackEnd()
    {
        sleepUntilMs = 0;
        sleepAtTrackEnd = true;
        sleepTrackSignature = current is null ? null : $"{current.Id}|{current.Title}";
        CloseModal();
        UpdateQuickChips();
    }

    private void CheckSleepTimer()
    {
        if (sleepAtTrackEnd)
        {
            string? sig = current is null ? null : $"{current.Id}|{current.Title}";
            if (sleepTrackSignature is not null && sig != sleepTrackSignature)
            {
                sleepAtTrackEnd = false;
                sleepTrackSignature = null;
                if (current is { Playing: true }) Command("pause");
                UpdateQuickChips();
            }
            return;
        }
        if (sleepUntilMs <= 0 || Environment.TickCount64 < sleepUntilMs) return;
        sleepUntilMs = 0;
        if (current is { Playing: true }) Command("pause");
        UpdateQuickChips();
    }

    private string SleepTimerLabel()
    {
        if (sleepAtTrackEnd) return UiText.Text("Сон · конец трека");
        long rem = sleepUntilMs - Environment.TickCount64;
        if (rem <= 0) return UiText.Text("Таймер сна");
        var ts = TimeSpan.FromMilliseconds(rem);
        return $"{UiText.Text("Сон")} · {(int)ts.TotalMinutes:D2}:{ts.Seconds:D2}";
    }

    private string AudioChipLabel()
    {
        if (string.IsNullOrWhiteSpace(activeAudioName)) return UiText.Text("Аудиовыход");
        var name = activeAudioName;
        return name.Length > 26 ? name[..25] + "…" : name;
    }

    private void UpdateQuickChips()
    {
        if (sleepChip is not null)
        {
            bool active = sleepAtTrackEnd || sleepUntilMs > Environment.TickCount64;
            sleepChip.Content = SleepTimerLabel();
            sleepChip.Background = active ? palette.Accent : palette.Raised;
            sleepChip.Foreground = active ? palette.OnAccent : palette.Text;
        }
        if (audioChip is not null)
        {
            audioChip.Visibility = activeTarget.IsRemote ? W.Visibility.Collapsed : W.Visibility.Visible;
            audioChip.Content = AudioChipLabel();
        }
    }

    private bool HandlePlaybackShortcut(I.KeyEventArgs args)
    {
        if (I.Keyboard.FocusedElement is C.Primitives.TextBoxBase or C.Slider) return false;
        bool ctrl = (I.Keyboard.Modifiers & I.ModifierKeys.Control) != 0;
        switch (args.Key)
        {
            case I.Key.Space:
                if (I.Keyboard.FocusedElement is C.Button) return false;
                Command("toggle");
                return true;
            case I.Key.Left when ctrl:
                Command("previous");
                return true;
            case I.Key.Right when ctrl:
                Command("next");
                return true;
            case I.Key.Left:
            case I.Key.Right:
                if (current?.Timeline is { CanSeek: true } track)
                {
                    long delta = args.Key == I.Key.Right ? 5000 : -5000;
                    long target = Math.Clamp(activeTarget.ResolveTimelinePosition(current, track) + delta, track.MinSeekMs, track.MaxSeekMs);
                    _ = activeTarget.SeekAsync(current, target);
                    return true;
                }
                Command(args.Key == I.Key.Right ? "next" : "previous");
                return true;
            case I.Key.Up:
            case I.Key.Down:
                if (activeTarget.ReadState().Volume is int level)
                {
                    int nextLevel = Math.Clamp(level + (args.Key == I.Key.Up ? 5 : -5), 0, 100);
                    volumeQuietUntil = Environment.TickCount64 + 600;
                    if (volumeSlider is not null && volumeValue is not null)
                    {
                        syncingVolume = true;
                        volumeSlider.Value = nextLevel / 100d;
                        volumeValue.Text = $"{nextLevel}%";
                        syncingVolume = false;
                    }
                    _ = activeTarget.SetVolumeAsync(nextLevel);
                    return true;
                }
                return false;
            default:
                return false;
        }
    }

    private void PaintRating(C.Button button, string icon, bool selected)
    {
        var fill = selected ? palette.Accent : palette.Raised;
        if (button.Background == fill) return;
        button.Background = fill;
        button.Content = Glyph(icon, selected ? palette.OnAccent : palette.Text, 18);
        AutomationProperties.SetItemStatus(button, selected ? UiText.Text("Выбрано") : "");
    }

    private void BuildVolume(C.Grid playbackRow)
    {
        volumeButton = IconButton(UiText.Text("Громкость"), "ic_volume", 42, 42, false, () => OpenVolume(!(volumeButton?.IsMouseOver ?? false)));
        volumeButton.Tag = new W.CornerRadius(15);
        volumeButton.ToolTip = null;
        volumeButton.HorizontalAlignment = W.HorizontalAlignment.Right;
        volumeButton.VerticalAlignment = W.VerticalAlignment.Center;
        C.Grid.SetColumn(volumeButton, 2);
        playbackRow.Children.Add(volumeButton);

        var volumeRow = new C.DockPanel();
        volumeValue = Text("", 11, palette.Muted);
        volumeValue.Width = 33;
        volumeValue.TextAlignment = W.TextAlignment.Right;
        volumeValue.Margin = new W.Thickness(8, 0, 0, 0);
        C.DockPanel.SetDock(volumeValue, C.Dock.Right);
        volumeRow.Children.Add(volumeValue);
        volumeSlider = new C.Slider
        {
            Minimum = 0, Maximum = 1, SmallChange = .02, LargeChange = .1,
            Height = 28, IsMoveToPointEnabled = true, Template = volumeTemplate,
            Foreground = palette.Accent, Background = palette.DockSelection
        };
        AutomationProperties.SetName(volumeSlider, UiText.Text("Громкость"));
        volumeSlider.ValueChanged += (_, _) =>
        {
            if (volumeValue is not null) volumeValue.Text = $"{Math.Round(volumeSlider.Value * 100)}%";
            if (syncingVolume) return;
            volumeQuietUntil = Environment.TickCount64 + 900;
            volumeCommit.Stop();
            volumeCommit.Start();
        };
        volumeRow.Children.Add(volumeSlider);
        var surface = new C.Border
        {
            Width = 176, Padding = new W.Thickness(12, 7, 12, 7),
            CornerRadius = new W.CornerRadius(16), Background = palette.Raised, Child = volumeRow
        };
        var hoverArea = new C.Border
        {
            Background = M.Brushes.Transparent, Padding = new W.Thickness(0, 10, 0, 10), Child = surface
        };
        volumePopup = new C.Primitives.Popup
        {
            Placement = C.Primitives.PlacementMode.Custom,
            PlacementTarget = volumeButton,
            AllowsTransparency = true,
            Child = hoverArea,
            CustomPopupPlacementCallback = (popupSize, buttonSize, _) =>
            [
                new(new W.Point(buttonSize.Width - popupSize.Width, -popupSize.Height), C.Primitives.PopupPrimaryAxis.Vertical),
                new(new W.Point(buttonSize.Width - popupSize.Width, buttonSize.Height), C.Primitives.PopupPrimaryAxis.Vertical)
            ]
        };
        C.Grid.SetColumn(volumePopup, 2);
        playbackRow.Children.Add(volumePopup);
        volumeButton.MouseEnter += (_, _) => OpenVolume(false);
        volumeButton.MouseLeave += (_, _) => volumeDismiss.Start();
        hoverArea.MouseEnter += (_, _) => volumeDismiss.Stop();
        hoverArea.MouseLeave += (_, _) => volumeDismiss.Start();
        hoverArea.LostMouseCapture += (_, _) => volumeDismiss.Start();
        hoverArea.LostKeyboardFocus += (_, _) => volumeDismiss.Start();
        hoverArea.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != I.Key.Escape) return;
            CloseVolume();
            volumeButton.Focus();
            args.Handled = true;
        };
    }

    private void OpenVolume(bool keyboard)
    {
        if (volumeButton is null || volumePopup is null || volumeButton.Visibility != W.Visibility.Visible || modal != Modal.None) return;
        volumeDismiss.Stop();
        keyboardVolume |= keyboard;
        volumePopup.IsOpen = true;
        if (keyboard) volumeSlider?.Focus();
    }

    private void CloseVolume()
    {
        volumeDismiss.Stop();
        keyboardVolume = false;
        if (volumePopup is not null) volumePopup.IsOpen = false;
    }

    private void RefreshVolume()
    {
        if (volumeButton is null || volumeSlider is null || volumeValue is null) return;
        int? level = activeTarget.ReadState().Volume;
        volumeButton.Visibility = level.HasValue ? W.Visibility.Visible : W.Visibility.Collapsed;
        if (!level.HasValue)
        {
            if (volumePopup is { IsOpen: true }) CloseVolume();
            volumeCommit.Stop();
            return;
        }
        if (volumeSlider.IsMouseCaptureWithin || Environment.TickCount64 < volumeQuietUntil) return;
        syncingVolume = true;
        volumeSlider.Value = level.Value / 100d;
        volumeValue.Text = $"{level}%";
        syncingVolume = false;
    }

    private void SetPlayIcon(bool nextPlaying, bool animate)
    {
        if (toggle is null || playGlyph is null) return;
        AutomationProperties.SetName(toggle, nextPlaying ? UiText.Text("Пауза") : UiText.Text("Воспроизвести"));
        toggle.ToolTip = nextPlaying ? UiText.Text("Пауза") : UiText.Text("Воспроизвести");
        string icon = nextPlaying ? Pause : Play;
        if (!Equals(playGlyph.Tag, icon))
        {
            playGlyph = Glyph(icon, palette.OnAccent, miniMode ? 19 : 25);
            playGlyph.Tag = icon;
            playGlyph.RenderTransformOrigin = new W.Point(.5, .5);
            toggle.Content = playGlyph;
        }
        if (playing != nextPlaying && animate && Motion)
        {
            var scale = new M.ScaleTransform();
            playGlyph.RenderTransform = scale;
            scale.BeginAnimation(M.ScaleTransform.ScaleXProperty, UiTemplates.Bounce(.79, 1, 140));
            scale.BeginAnimation(M.ScaleTransform.ScaleYProperty, UiTemplates.Bounce(.79, 1, 140));
            playGlyph.BeginAnimation(OpacityProperty, UiTemplates.Ease(.58, 1, 90));
        }
        playing = nextPlaying;
    }

    private async void Command(string action)
    {
        var source = current;
        if (source is null) return;
        bool flip = action == "toggle";
        bool previousPlaying = playing;
        if (flip) SetPlayIcon(!previousPlaying, true);
        bool accepted = await activeTarget.SendCommandAsync(source, action, previousPlaying);
        if (!accepted && flip) SetPlayIcon(source.Playing, false);
    }

    private C.StackPanel BuildTimeline()
    {
        var wrap = new C.StackPanel { Margin = new W.Thickness(0, 7, 0, 0) };
        timelinePanel = wrap;
        seeking = null;
        seek = new C.Slider
        {
            Minimum = 0, Maximum = 1, SmallChange = .01, LargeChange = .06, IsMoveToPointEnabled = true,
            Height = 27, Template = seekTemplate, Foreground = palette.Accent, Background = palette.Raised
        };
        AutomationProperties.SetName(seek, UiText.Text("Перемотка трека"));
        seek.AddHandler(PreviewMouseLeftButtonDownEvent, new I.MouseButtonEventHandler((_, _) => seeking = current), true);
        seek.AddHandler(PreviewMouseLeftButtonUpEvent, new I.MouseButtonEventHandler((_, _) =>
        {
            var source = seeking;
            seeking = null;
            if (source is not null) SeekFrom(source);
        }), true);
        seek.LostMouseCapture += (_, _) => seeking = null;
        seek.PreviewKeyUp += (_, args) =>
        {
            if (current is Source source && args.Key is I.Key.Left or I.Key.Right or I.Key.Home or I.Key.End
                or I.Key.PageUp or I.Key.PageDown) SeekFrom(source);
        };
        seek.ValueChanged += (_, _) =>
        {
            if (seeking?.Timeline is TrackTimeline track && elapsed is not null)
                elapsed.Text = UiTemplates.TimeLabel((long)(seek.Value * track.DurationMs));
        };
        wrap.Children.Add(seek);
        var ends = new C.DockPanel { Margin = new W.Thickness(7, -1, 7, 0) };
        duration = Text("", 11, palette.Muted);
        C.DockPanel.SetDock(duration, C.Dock.Right);
        ends.Children.Add(duration);
        elapsed = Text("", 11, palette.Muted);
        ends.Children.Add(elapsed);
        wrap.Children.Add(ends);
        return wrap;
    }

    private void RefreshTimeline()
    {
        if (timelinePanel is null || seek is null || elapsed is null || duration is null || miniMode) return;
        var track = current?.Timeline;
        timelinePanel.Visibility = track is null ? W.Visibility.Collapsed : W.Visibility.Visible;
        if (track is null || seeking is not null || current is null) return;
        seek.IsEnabled = track.CanSeek;
        long position = activeTarget.ResolveTimelinePosition(current, track);
        seek.Value = (double)position / track.DurationMs;
        elapsed.Text = UiTemplates.TimeLabel(position);
        duration.Text = UiTemplates.TimeLabel(track.DurationMs);
    }

    private async void SeekFrom(Source start)
    {
        if (seek is null || current?.Id != start.Id || current.Title != start.Title || current.Timeline is not { CanSeek: true } track) return;
        long position = Math.Clamp((long)Math.Round(seek.Value * track.DurationMs), track.MinSeekMs, track.MaxSeekMs);
        await activeTarget.SeekAsync(current, position);
    }

    /// <summary>
    /// Centered modal dialog (only for Pairing, Unpair Confirmation, and Sleep Timer Picker — never cuts across the dock).
    /// </summary>
    private void OpenModal(Modal value, bool animate = true)
    {
        CloseVolume();
        if (modal == Modal.Pairing && value != Modal.Pairing) ClearInvitation();
        if (value != Modal.Unpair) unpairTarget = null;
        displayedAttempt = value == Modal.Pairing ? identity.PendingPair : null;
        if (overlay is not null) root.Children.Remove(overlay);
        modal = value;

        overlay = new C.Grid { Background = new M.SolidColorBrush(M.Color.FromArgb(110, 8, 9, 25)) };
        overlay.MouseLeftButtonDown += (_, args) =>
        {
            if (ReferenceEquals(args.OriginalSource, overlay)) DismissModal();
        };

        if (value == Modal.Unpair && unpairTarget is { } target)
        {
            modalCard = UnpairConfirmation(target.PairKey, target.DeviceName, animate);
            overlay.Children.Add(modalCard);
            root.Children.Add(overlay);
            return;
        }

        modalCard = Card(20);
        modalCard.Width = 400;
        modalCard.MaxHeight = 490;
        modalCard.HorizontalAlignment = W.HorizontalAlignment.Center;
        modalCard.VerticalAlignment = W.VerticalAlignment.Center;

        var layout = new C.DockPanel();
        var title = value switch
        {
            Modal.SleepTimer => UiText.Text("Таймер сна"),
            Modal.Pairing when displayedAttempt?.Status == "pending" => UiText.Text("Это твой телефон?"),
            Modal.Pairing when displayedAttempt?.Status == "approved" => UiText.Text("Подтверждено"),
            Modal.Pairing when displayedAttempt?.Status == "denied" => UiText.Text("Запрос отклонён"),
            _ => UiText.Text("Привязка телефона")
        };
        var titleRow = new C.DockPanel { Margin = new W.Thickness(0, 0, 0, 14) };
        var close = IconButton(UiText.Text("Закрыть"), CloseGlyph, 36, 36, false, DismissModal);
        C.DockPanel.SetDock(close, C.Dock.Right);
        titleRow.Children.Add(close);
        titleRow.Children.Add(Text(title, 21, palette.Text, true));
        C.DockPanel.SetDock(titleRow, C.Dock.Top);
        layout.Children.Add(titleRow);

        var scroll = new C.ScrollViewer
        {
            VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto,
            Template = drawerScrollTemplate, Foreground = palette.Accent, Background = palette.Raised
        };
        var content = new C.StackPanel();
        scroll.Content = content;
        layout.Children.Add(scroll);
        modalCard.Child = layout;
        overlay.Children.Add(modalCard);
        root.Children.Add(overlay);

        switch (value)
        {
            case Modal.Pairing: Pairing(content); break;
            case Modal.SleepTimer: BuildSleepTimerModal(content); break;
        }

        if (animate && Motion)
        {
            modalCard.RenderTransformOrigin = new W.Point(.5, .5);
            var scale = new M.ScaleTransform();
            modalCard.RenderTransform = scale;
            scale.BeginAnimation(M.ScaleTransform.ScaleXProperty, UiTemplates.Bounce(.95, 1, 240));
            scale.BeginAnimation(M.ScaleTransform.ScaleYProperty, UiTemplates.Bounce(.95, 1, 240));
            overlay.BeginAnimation(OpacityProperty, UiTemplates.Ease(.35, 1, 160));
        }
    }

    private void BuildSleepTimerModal(C.StackPanel content)
    {
        var presets = new C.Primitives.UniformGrid { Columns = 3, Margin = new W.Thickness(-3, 0, -3, 10) };
        foreach (int min in new[] { 5, 10, 15, 30, 45, 60 })
        {
            var btn = Button($"{min} {UiText.Text("мин")}", () => SetSleepTimerMinutes(min));
            btn.Margin = new W.Thickness(3);
            btn.MinHeight = 42;
            SpringPress(btn);
            presets.Children.Add(btn);
        }
        content.Children.Add(presets);

        var endOfTrack = Button(UiText.Text("В конце текущего трека"), SetSleepAtTrackEnd, primary: sleepAtTrackEnd);
        endOfTrack.MinHeight = 44;
        endOfTrack.Margin = new W.Thickness(0, 0, 0, 10);
        SpringPress(endOfTrack);
        content.Children.Add(endOfTrack);

        var customRow = new C.DockPanel { Margin = new W.Thickness(0, 0, 0, 10) };
        var customInput = new C.TextBox
        {
            Text = "20", MaxLength = 3, FontSize = 15, Width = 72,
            Foreground = palette.Text, Background = palette.Raised, BorderThickness = new W.Thickness(0),
            VerticalContentAlignment = W.VerticalAlignment.Center, HorizontalContentAlignment = W.HorizontalAlignment.Center,
            CaretBrush = palette.Text, Padding = new W.Thickness(6)
        };
        var inputWrap = new C.Border
        {
            Child = customInput, Background = palette.Raised, CornerRadius = new W.CornerRadius(14),
            Margin = new W.Thickness(0, 0, 8, 0), Padding = new W.Thickness(4)
        };
        C.DockPanel.SetDock(inputWrap, C.Dock.Left);
        customRow.Children.Add(inputWrap);
        var applyCustom = Button(UiText.Text("Задать минуты"), () =>
        {
            if (int.TryParse(customInput.Text.Trim(), out int m) && m is >= 1 and <= 360)
                SetSleepTimerMinutes(m);
        });
        applyCustom.MinHeight = 42;
        SpringPress(applyCustom);
        customRow.Children.Add(applyCustom);
        content.Children.Add(customRow);

        if (sleepAtTrackEnd || sleepUntilMs > Environment.TickCount64)
        {
            var cancel = Button(UiText.Text("Отключить таймер"), () => SetSleepTimerMinutes(0), primary: true);
            cancel.MinHeight = 44;
            SpringPress(cancel);
            content.Children.Add(cancel);
        }
    }

    private void DismissModal() => CloseModal();

    private void CloseModal(bool animate = true)
    {
        if (modal == Modal.Pairing) ClearInvitation();
        modal = Modal.None;
        unpairTarget = null;
        var closing = overlay;
        overlay = null;
        modalCard = null;
        if (closing is null) return;
        if (!animate || !Motion) { root.Children.Remove(closing); return; }
        var owner = root;
        closing.IsHitTestVisible = false;
        var fade = UiTemplates.Ease(1, 0, 130);
        fade.Completed += (_, _) => owner.Children.Remove(closing);
        closing.BeginAnimation(OpacityProperty, fade);
    }

    private bool Motion => !identity.ReduceMotion;

    private B.BitmapSource? Capture()
    {
        if (root.ActualWidth <= 0 || root.ActualHeight <= 0) return null;
        var dpi = M.VisualTreeHelper.GetDpi(root);
        var image = new B.RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, M.PixelFormats.Pbgra32);
        image.Render(root);
        image.Freeze();
        return image;
    }

    private void Reveal(B.BitmapSource previous, W.Point origin)
    {
        var target = root;
        var stage = new C.Grid();
        stage.Children.Add(new C.Image { Source = previous, Stretch = M.Stretch.Fill });
        var clip = new M.EllipseGeometry(origin, 0, 0);
        target.Clip = clip;
        Content = null;
        stage.Children.Add(target);
        Content = stage;
        stage.UpdateLayout();
        var radius = Math.Sqrt(Math.Pow(Math.Max(origin.X, stage.ActualWidth - origin.X), 2) +
            Math.Pow(Math.Max(origin.Y, stage.ActualHeight - origin.Y), 2));
        clip.BeginAnimation(M.EllipseGeometry.RadiusYProperty, UiTemplates.Ease(0, radius, 520));
        var ending = UiTemplates.Ease(0, radius, 520);
        ending.Completed += (_, _) =>
        {
            target.Clip = null;
            if (!ReferenceEquals(Content, stage)) return;
            stage.Children.Remove(target);
            Content = target;
        };
        clip.BeginAnimation(M.EllipseGeometry.RadiusXProperty, ending);
    }

    private C.Border Card(int padding) => new()
    {
        CornerRadius = new W.CornerRadius(25), Background = palette.Card, Padding = new W.Thickness(padding)
    };

    private void Section(C.StackPanel host, string label)
    {
        var header = Text(label, 13, palette.Accent, true);
        header.Margin = new W.Thickness(6, 12, 0, 7);
        host.Children.Add(header);
    }

    private C.Button Row(string title, string detail, bool selected, Action execute)
    {
        var button = Button(title, execute, selected);
        button.Margin = new W.Thickness(0, 0, 0, 7);
        button.MinHeight = detail.Length == 0 ? 42 : 57;
        button.HorizontalContentAlignment = W.HorizontalAlignment.Stretch;
        var label = new C.StackPanel();
        label.Children.Add(Text((selected ? "✓  " : "") + title, 14, selected ? palette.OnAccent : palette.Text, true));
        if (detail.Length != 0)
        {
            var second = Text(detail, 12, palette.Muted);
            second.TextWrapping = W.TextWrapping.Wrap;
            label.Children.Add(second);
        }
        button.Content = label;
        return button;
    }

    private C.Button Button(string name, Action execute, bool primary = false)
    {
        var button = new C.Button
        {
            Content = name, Style = buttonStyle, Tag = new W.CornerRadius(14), MinHeight = 38, Padding = new W.Thickness(11, 6, 11, 6),
            Background = primary ? palette.Accent : palette.Raised, Foreground = primary ? palette.OnAccent : palette.Text,
            FontSize = 14, FontWeight = W.FontWeights.SemiBold
        };
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => execute();
        return button;
    }

    private C.Button IconButton(string name, string geometry, int width, int height, bool primary, Action execute)
    {
        var button = Button(name, execute, primary);
        button.Content = Glyph(geometry, primary ? palette.OnAccent : palette.Text, primary ? 21 : 18);
        button.Width = width;
        button.Height = height;
        button.ToolTip = name;
        return button;
    }

    private static W.FrameworkElement Glyph(string icon, M.Brush fill, double size) => TempoIcons.Draw(icon, fill, size);

    private static C.TextBlock Text(string text, int size, M.Brush color, bool weight = false) => new()
    {
        Text = text, FontSize = size, Foreground = color, FontWeight = weight ? W.FontWeights.SemiBold : W.FontWeights.Normal,
        VerticalAlignment = W.VerticalAlignment.Center,
    };

    private enum Page { Player, Sources, Settings }
    private enum SettingsSubPage { Root, Appearance, Color, Language, Update, Diagnostics, AudioOutputs, Device }
    private enum Modal { None, Pairing, Unpair, SleepTimer }
}
