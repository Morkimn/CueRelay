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
    private bool miniMode;
    private double savedWidth = 765, savedHeight = 582;
    private long sleepUntilMs;

    private C.Grid root = null!;
    private C.Grid? overlay;
    private C.Border? drawer;
    private C.ScrollViewer? drawerScroll;
    private C.ScrollViewer? pageScroll;
    private C.StackPanel pageHost = null!;
    private C.StackPanel? sourcesHost;
    private string? sourcesSignature;

    private C.Button updateNotice = null!;
    private C.Button checkUpdateButton = null!, installUpdateButton = null!;
    private C.TextBlock updateDetails = null!;
    private ReleaseUpdates.Release? availableUpdate;
    private string updateStatus = "";
    private bool checkingUpdates, installingUpdate;
    private long nextUpdateCheck;

    private C.TextBlock headerTitle = null!, headerSubtitle = null!;
    private C.Button pcSwitch = null!, phoneSwitch = null!, connectQuickButton = null!, miniToggle = null!;
    private System.Windows.Shapes.Ellipse phoneDot = null!;
    private C.Button? sleepChip, audioChip;

    private C.TextBlock song = null!, details = null!;
    private C.Button detailsButton = null!;
    private C.Image artwork = null!;
    private W.FrameworkElement artworkPlaceholder = null!;
    private C.Button previous = null!, toggle = null!, next = null!;
    private C.Slider seek = null!;
    private C.Slider volumeSlider = null!;
    private C.TextBlock volumeValue = null!;
    private C.Button volumeButton = null!;
    private C.Primitives.Popup volumePopup = null!;
    private C.Button dislike = null!, like = null!;
    private readonly DispatcherTimer volumeCommit = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer volumeDismiss = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private bool syncingVolume, keyboardVolume;
    private long volumeQuietUntil;
    private C.StackPanel timelinePanel = null!;
    private C.TextBlock elapsed = null!, duration = null!;
    private W.FrameworkElement playGlyph = null!;
    private readonly Dictionary<Page, C.Button> dockButtons = new();
    private readonly Dictionary<Panel, double> settingsOffsets = new();

    private Source? current, seeking;
    private Panel panel;
    private string? payload, artKey;
    private Identity.PairAttempt? displayedAttempt;
    private (string PairKey, string DeviceName)? unpairTarget;
    private W.Point? appearanceOrigin;
    private long revision = -1;
    private bool paired, playing, firstShow = true, exiting;
    private string lastPhoneStatus = "";
    private string? activeAudioName;
    private long nextAudioPoll;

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
            if (!volumeButton.IsMouseOver && volumePopup.Child is { IsMouseOver: false, IsMouseCaptureWithin: false } child &&
                (!keyboardVolume || !child.IsKeyboardFocusWithin))
                CloseVolume();
        };
        volumeCommit.Tick += async (_, _) =>
        {
            volumeCommit.Stop();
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
                ClosePanel(animate: false);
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
                if (restoreFocus) volumeButton.Focus();
                args.Handled = true;
                return;
            }
            if (args.Key == I.Key.Escape && panel != Panel.None)
            {
                DismissPanel();
                args.Handled = true;
                return;
            }
            if (panel == Panel.None && (volumePopup is null || !volumePopup.IsOpen) &&
                currentPage == Page.Player && HandlePlaybackShortcut(args))
                args.Handled = true;
        };
        Deactivated += (_, _) => CloseVolume();
        SourceInitialized += (_, _) => palette.ApplyTitleBar(this);
    }

    public void CloseProgram() { exiting = true; Close(); }

    private ThemePalette ResolvePalette() =>
        ThemePalette.Resolve(identity, identity.DynamicAccent ? dynamicCoverAccent : null);

    private void Build()
    {
        if (volumePopup is not null) CloseVolume();
        volumeCommit.Stop();
        volumeQuietUntil = 0;
        sourcesHost = null;
        sourcesSignature = null;
        sleepChip = null;
        audioChip = null;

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
        var header = new C.DockPanel { LastChildFill = true, MinHeight = 52 };

        var rightControls = new C.StackPanel
        {
            Orientation = C.Orientation.Horizontal,
            VerticalAlignment = W.VerticalAlignment.Center
        };

        // Segmented target switcher [ ПК | Телефон ] — eliminates button duplication and clarifies active device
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

        miniToggle = IconButton(UiText.Text("Мини-плеер поверх окон"), "ic_monitor", 38, 38, false, () => ToggleMiniMode(true));
        miniToggle.Tag = new W.CornerRadius(14);
        miniToggle.Margin = new W.Thickness(8, 0, 0, 0);
        SpringPress(miniToggle);
        rightControls.Children.Add(miniToggle);

        C.DockPanel.SetDock(rightControls, C.Dock.Right);
        header.Children.Add(rightControls);

        var brand = new C.StackPanel { Orientation = C.Orientation.Horizontal, VerticalAlignment = W.VerticalAlignment.Center };
        brand.Children.Add(new C.Border
        {
            Width = 44, Height = 44, CornerRadius = new W.CornerRadius(14), Background = palette.Accent,
            Child = Glyph(Logo, palette.OnAccent, 24),
        });
        var brandText = new C.StackPanel { Margin = new W.Thickness(12, 0, 12, 0), VerticalAlignment = W.VerticalAlignment.Center };
        headerTitle = Text(Program.Title, 26, palette.Text, true);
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
            if (destination == Page.Player && toggle is not null) toggle.Focus();
            return;
        }
        CloseVolume();
        currentPage = destination;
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

    private void RenderCurrentPage(bool animate)
    {
        pageHost.Children.Clear();
        sourcesHost = null;
        sourcesSignature = null;
        sleepChip = null;
        audioChip = null;

        headerTitle.Text = currentPage switch
        {
            Page.Sources => UiText.Text("Источники"),
            Page.Settings => UiText.Text("Настройки"),
            _ => Program.Title
        };
        if (miniToggle is not null)
            miniToggle.Visibility = currentPage == Page.Player ? W.Visibility.Visible : W.Visibility.Collapsed;

        switch (currentPage)
        {
            case Page.Player:
                pageHost.Children.Add(BuildPlayerCard());
                pageHost.Children.Add(BuildQuickBar());
                updateNotice = Button("", () => OpenPanel(Panel.Update), primary: true);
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
                RenderSettingsPage(pageHost);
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

        // Clickable source/artist line (matches Android's "Artist · App ›" jumping straight to Sources page)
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

        sleepChip = Button(SleepTimerLabel(), CycleSleepTimer);
        sleepChip.Tag = new W.CornerRadius(16);
        sleepChip.MinHeight = 36;
        sleepChip.Padding = new W.Thickness(13, 5, 13, 5);
        sleepChip.Margin = new W.Thickness(4);
        sleepChip.FontSize = 13;
        SpringPress(sleepChip);
        bar.Children.Add(sleepChip);

        audioChip = Button(AudioChipLabel(), () => OpenPanel(Panel.AudioOutputs));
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
        var expand = IconButton(UiText.Text("Развернуть окно"), "ic_right", 32, 32, false, () => ToggleMiniMode(false));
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
        detailsButton = new C.Button { Content = details, Visibility = W.Visibility.Visible };
        info.Children.Add(details);
        timelinePanel = new C.StackPanel { Visibility = W.Visibility.Collapsed };
        seek = new C.Slider { Minimum = 0, Maximum = 1 };
        elapsed = Text("", 10, palette.Muted);
        duration = Text("", 10, palette.Muted);
        like = new C.Button();
        dislike = new C.Button();
        row.Children.Add(info);

        card.Child = row;
        root.Children.Add(card);
    }

    private void ToggleMiniMode(bool enable)
    {
        if (miniMode == enable) return;
        ClosePanel(animate: false);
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
            var open = panel;
            var origin = appearanceOrigin;
            appearanceOrigin = null;
            var old = origin is not null && Motion ? Capture() : null;
            palette = colors;
            overlay = null;
            drawer = null;
            Build();
            if (open != Panel.None) OpenPanel(open, animate: false);
            if (old is not null && origin is W.Point hit) Reveal(old, hit);
        }
        var phoneStatus = phoneTarget.ReadState().Status;
        if (!miniMode && (paired != identity.Paired || (paired && phoneStatus != lastPhoneStatus)))
            ReadDevice();
        if (panel == Panel.Pairing && payload is not null && !identity.Pairing)
        {
            payload = null;
            if (identity.Paired) ClosePanel();
            else OpenPanel(Panel.Pairing, animate: false);
        }
        else if (panel == Panel.Pairing && displayedAttempt != identity.PendingPair)
        {
            OpenPanel(Panel.Pairing, animate: false);
        }
        if (activeTarget.ExpirePendingState()) revision = -1;
        ReadMedia(animate: true);
        if (!miniMode && currentPage == Page.Sources) RenderSourcesPage();
        RefreshTimeline();
        if (!miniMode)
        {
            RefreshVolume();
            if (Environment.TickCount64 >= nextAudioPoll)
            {
                nextAudioPoll = Environment.TickCount64 + 4000;
                var def = AudioOutputs.List().FirstOrDefault(d => d.IsDefault);
                activeAudioName = def?.Name;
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
        if (song is null) return;
        song.Text = current is null ? UiText.Text("Сейчас ничего не играет")
            : string.IsNullOrWhiteSpace(current.Title) ? current.App : current.Title;
        details.Text = current is null ? "" :
            (string.IsNullOrWhiteSpace(current.Artist) ? current.App : $"{current.Artist}  ·  {current.App}") + (miniMode ? "" : "  ›");
        detailsButton.Visibility = details.Text.Length == 0 ? W.Visibility.Collapsed : W.Visibility.Visible;
        if (!miniMode)
        {
            bool canLike = ((current?.Rating ?? 0) & 1) != 0;
            bool canDislike = ((current?.Rating ?? 0) & 2) != 0;
            like.Visibility = canLike ? W.Visibility.Visible : canDislike ? W.Visibility.Hidden : W.Visibility.Collapsed;
            dislike.Visibility = canDislike ? W.Visibility.Visible : canLike ? W.Visibility.Hidden : W.Visibility.Collapsed;
            int selectedRating = current?.RatingSelected ?? 0;
            PaintRating(like, "ic_like", (selectedRating & 1) != 0);
            PaintRating(dislike, "ic_dislike", (selectedRating & 2) != 0);
        }
        previous.IsEnabled = current?.Previous == true;
        next.IsEnabled = current?.Next == true;
        toggle.IsEnabled = current?.Toggle == true;
        if (current?.Art != artKey)
        {
            artKey = current?.Art;
            byte[]? data = !identity.ShowArtwork || string.IsNullOrEmpty(artKey) ? null : activeTarget.ReadArtwork(artKey);
            artwork.Source = data is null || artKey is null ? null : CachedBitmap(artKey, data);
            artworkPlaceholder.Visibility = artwork.Source is null ? W.Visibility.Visible : W.Visibility.Collapsed;
            if (identity.DynamicAccent)
                dynamicCoverAccent = ThemePalette.ExtractDominantHex(data);
        }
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

    private void CycleSleepTimer()
    {
        long now = Environment.TickCount64;
        if (sleepUntilMs <= now) sleepUntilMs = now + 15 * 60_000L;
        else
        {
            long remMin = (sleepUntilMs - now) / 60_000L;
            if (remMin < 20) sleepUntilMs = now + 30 * 60_000L;
            else if (remMin < 45) sleepUntilMs = now + 60 * 60_000L;
            else sleepUntilMs = 0;
        }
        UpdateQuickChips();
    }

    private void CheckSleepTimer()
    {
        if (sleepUntilMs <= 0 || Environment.TickCount64 < sleepUntilMs) return;
        sleepUntilMs = 0;
        if (current is { Playing: true }) Command("pause");
        UpdateQuickChips();
    }

    private string SleepTimerLabel()
    {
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
            bool active = sleepUntilMs > Environment.TickCount64;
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
                    if (volumeSlider is not null)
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
        volumeButton = IconButton(UiText.Text("Громкость"), "ic_volume", 42, 42, false, () => OpenVolume(!volumeButton.IsMouseOver));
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
            volumeValue.Text = $"{Math.Round(volumeSlider.Value * 100)}%";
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
        if (volumeButton is null || volumeButton.Visibility != W.Visibility.Visible || panel != Panel.None) return;
        volumeDismiss.Stop();
        keyboardVolume |= keyboard;
        volumePopup.IsOpen = true;
        if (keyboard) volumeSlider.Focus();
    }

    private void CloseVolume()
    {
        volumeDismiss.Stop();
        keyboardVolume = false;
        if (volumePopup is not null) volumePopup.IsOpen = false;
    }

    private void RefreshVolume()
    {
        if (volumeButton is null || volumeSlider is null) return;
        int? level = activeTarget.ReadState().Volume;
        volumeButton.Visibility = level.HasValue ? W.Visibility.Visible : W.Visibility.Collapsed;
        if (!level.HasValue)
        {
            if (volumePopup.IsOpen) CloseVolume();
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
            if (seeking?.Timeline is TrackTimeline track) elapsed.Text = UiTemplates.TimeLabel((long)(seek.Value * track.DurationMs));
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
        if (timelinePanel is null || miniMode) return;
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
        if (current?.Id != start.Id || current.Title != start.Title || current.Timeline is not { CanSeek: true } track) return;
        long position = Math.Clamp((long)Math.Round(seek.Value * track.DurationMs), track.MinSeekMs, track.MaxSeekMs);
        await activeTarget.SeekAsync(current, position);
    }

    private void OpenPanel(Panel value, bool animate = true)
    {
        CloseVolume();
        bool returnFromConfirmation = panel == Panel.Unpair && value == Panel.Device;
        if (panel is Panel.Appearance && drawerScroll is not null)
            settingsOffsets[panel] = drawerScroll.VerticalOffset;
        if (panel == Panel.Pairing && value != Panel.Pairing) ClearInvitation();
        if (value != Panel.Unpair) unpairTarget = null;
        displayedAttempt = value == Panel.Pairing ? identity.PendingPair : null;
        bool pairingConfirmation = displayedAttempt is not null;
        if (overlay is not null) root.Children.Remove(overlay);
        panel = value;
        overlay = new C.Grid { Background = new M.SolidColorBrush(M.Color.FromArgb(86, 8, 9, 25)) };
        overlay.MouseLeftButtonDown += (_, args) =>
        {
            if (ReferenceEquals(args.OriginalSource, overlay)) DismissPanel();
        };
        if (value == Panel.Unpair && unpairTarget is { } target)
        {
            drawerScroll = null;
            drawer = UnpairConfirmation(target.PairKey, target.DeviceName, animate);
            overlay.Children.Add(drawer);
            root.Children.Add(overlay);
            return;
        }
        drawer = new C.Border
        {
            Width = pairingConfirmation ? 407 : 372, Background = palette.Card, CornerRadius = new W.CornerRadius(25),
            Padding = new W.Thickness(pairingConfirmation ? 18 : 17),
            HorizontalAlignment = pairingConfirmation ? W.HorizontalAlignment.Center : W.HorizontalAlignment.Right,
            VerticalAlignment = pairingConfirmation ? W.VerticalAlignment.Bottom : W.VerticalAlignment.Stretch,
            Margin = pairingConfirmation ? new W.Thickness(16) : new W.Thickness(0, 12, 12, 12)
        };
        var scroll = new C.ScrollViewer
        {
            VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto,
            Template = drawerScrollTemplate, Foreground = palette.Accent, Background = palette.Raised
        };
        drawerScroll = scroll;
        var content = new C.StackPanel();
        scroll.Content = content;
        var layout = new C.DockPanel();
        drawer.Child = layout;
        overlay.Children.Add(drawer);
        root.Children.Add(overlay);
        var title = value switch
        {
            Panel.Appearance => UiText.Text("Оформление"),
            Panel.Language => UiText.Text("Язык"),
            Panel.Color => UiText.Text("Свой цвет"),
            Panel.Update => UiText.Text("Обновления"),
            Panel.Diagnostics => UiText.Text("Диагностика"),
            Panel.AudioOutputs => UiText.Text("Аудиовыход"),
            Panel.Pairing when displayedAttempt?.Status == "pending" => UiText.Text("Это твой телефон?"),
            Panel.Pairing when displayedAttempt?.Status == "approved" => UiText.Text("Подтверждено"),
            Panel.Pairing when displayedAttempt?.Status == "denied" => UiText.Text("Запрос отклонён"),
            Panel.Device => UiText.Text("Телефон"),
            _ => UiText.Text("Привязка телефона")
        };
        var titleRow = new C.DockPanel();
        bool hasParent = value == Panel.Color;
        var close = IconButton(hasParent ? UiText.Text("Назад") : UiText.Text("Закрыть"),
            hasParent ? "ic_left" : CloseGlyph, 39, 39, false, DismissPanel);
        if (hasParent) close.Margin = new W.Thickness(0, 0, 11, 0);
        C.DockPanel.SetDock(close, hasParent ? C.Dock.Left : C.Dock.Right);
        titleRow.Children.Add(close);
        titleRow.Children.Add(Text(title, 22, palette.Text, true));
        titleRow.Margin = new W.Thickness(0, 0, 0, 14);
        C.DockPanel.SetDock(titleRow, C.Dock.Top);
        layout.Children.Add(titleRow);
        layout.Children.Add(scroll);
        switch (value)
        {
            case Panel.Update: ShowUpdates(content); break;
            case Panel.Diagnostics: ShowDiagnostics(content); break;
            case Panel.Appearance: AppearanceSettings(content); break;
            case Panel.Language: LanguageSettings(content); break;
            case Panel.Color: CustomColor(content); break;
            case Panel.Device: ManageDevice(content, returnFromConfirmation); break;
            case Panel.Pairing: Pairing(content); break;
            case Panel.AudioOutputs: ShowAudioOutputs(content); break;
        }
        if (settingsOffsets.TryGetValue(value, out double offset) && offset > 0)
        {
            scroll.UpdateLayout();
            scroll.ScrollToVerticalOffset(offset);
            scroll.UpdateLayout();
        }
        if (!animate || !Motion) return;
        var motion = new M.TranslateTransform();
        var zoom = new M.ScaleTransform();
        var transforms = new M.TransformGroup();
        transforms.Children.Add(zoom);
        transforms.Children.Add(motion);
        drawer.RenderTransformOrigin = new W.Point(.75, .5);
        drawer.RenderTransform = transforms;
        motion.BeginAnimation(pairingConfirmation ? M.TranslateTransform.YProperty : M.TranslateTransform.XProperty,
            UiTemplates.Bounce(32, 0, 390));
        zoom.BeginAnimation(M.ScaleTransform.ScaleXProperty, UiTemplates.Bounce(.97, 1, 390));
        zoom.BeginAnimation(M.ScaleTransform.ScaleYProperty, UiTemplates.Bounce(.97, 1, 390));
        overlay.BeginAnimation(OpacityProperty, UiTemplates.Ease(.42, 1, 230));
    }

    private void DismissPanel()
    {
        if (panel == Panel.Unpair && identity.Paired) OpenPanel(Panel.Device, animate: false);
        else if (panel == Panel.Color) OpenPanel(Panel.Appearance, animate: false);
        else ClosePanel();
    }

    private void ClosePanel(bool animate = true)
    {
        bool centered = panel == Panel.Unpair;
        bool pairingConfirmation = panel == Panel.Pairing && displayedAttempt is not null;
        if (panel == Panel.Pairing) ClearInvitation();
        panel = Panel.None;
        unpairTarget = null;
        drawerScroll = null;
        settingsOffsets.Clear();
        var closing = overlay;
        var surface = drawer;
        overlay = null;
        drawer = null;
        if (closing is null) return;
        if (!animate || !Motion || surface is null) { root.Children.Remove(closing); return; }
        var owner = root;
        closing.IsHitTestVisible = false;
        if (!centered)
        {
            var motion = new M.TranslateTransform();
            surface.RenderTransform = motion;
            motion.BeginAnimation(pairingConfirmation ? M.TranslateTransform.YProperty : M.TranslateTransform.XProperty,
                UiTemplates.Ease(0, 30, 145));
        }
        var fade = UiTemplates.Ease(1, 0, 145);
        fade.Completed += (_, _) => owner.Children.Remove(closing);
        closing.BeginAnimation(OpacityProperty, fade);
    }

    // Controlled solely by CueRelay's own ReduceMotion setting so animations always work when desired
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
    private enum Panel { None, Appearance, Pairing, Device, Unpair, Color, Update, Diagnostics, Language, AudioOutputs }
}
