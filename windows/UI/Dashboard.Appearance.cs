using System.Windows.Automation;
using W = System.Windows;
using C = System.Windows.Controls;
using I = System.Windows.Input;
using M = System.Windows.Media;

namespace PocketPlayer;

internal sealed partial class Dashboard
{
    private void AppearanceSettings(C.StackPanel content)
    {
        content.Children.Add(ThemePreview());
        Section(content, UiText.Text("Тема"));
        content.Children.Add(SettingsGroup(
            ThemeOption("system", UiText.Text("Как на устройстве"), "ic_monitor"),
            ThemeOption("light", UiText.Text("Светлая"), "ic_sun"),
            ThemeOption("dark", UiText.Text("Тёмная"), "ic_moon")
        ));

        Section(content, UiText.Text("Акцентный цвет"));
        var colors = new C.Primitives.UniformGrid { Rows = 1 };
        foreach (var (key, name) in new[]
        {
            ("green", UiText.Text("Зелёный")), ("blue", UiText.Text("Голубой")),
            ("violet", UiText.Text("Сиреневый")), ("amber", UiText.Text("Янтарный"))
        })
        {
            int fill = ThemePalette.Seed(key);
            colors.Children.Add(ColorChoice(name, ThemePalette.Brush(fill), !identity.DynamicAccent && identity.Accent == key, false,
                () => ChooseAppearance(() => { identity.SetDynamicAccent(false); identity.SetAccent(key); })));
        }
        bool custom = !identity.DynamicAccent && identity.Accent.StartsWith('#');
        colors.Children.Add(ColorChoice(UiText.Text("Свой цвет"),
            custom ? ThemePalette.Brush(ThemePalette.Seed(identity.Accent)) : palette.Raised,
            custom, true, () => OpenSettingsSub(SettingsSubPage.Color)));
        content.Children.Add(new C.Border
        {
            Background = palette.GroupInset, CornerRadius = new W.CornerRadius(24),
            Padding = new W.Thickness(7, 11, 7, 11), Margin = new W.Thickness(0, 0, 0, 10), Child = colors
        });

        content.Children.Add(SettingsGroup(
            SettingsSwitch("Цвет из обложки", "ic_image", identity.DynamicAccent, enabled =>
            {
                identity.SetDynamicAccent(enabled);
                if (!enabled) dynamicCoverAccent = null;
                else if (!string.IsNullOrEmpty(artKey))
                    dynamicCoverAccent = ThemePalette.ExtractDominantHex(activeTarget.ReadArtwork(artKey));
                Refresh();
            }, UiText.Text("Подстраивает акцент окна под текущую обложку.")),
            SettingsSwitch("Синхронизация темы", "ic_auto", identity.SyncAppearance,
                enabled => { identity.SetSyncAppearance(enabled); media.RefreshAppearance(); },
                UiText.Text("Применяет тему и акцент на ПК и телефоне."))
        ));

        Section(content, UiText.Text("Плеер"));
        content.Children.Add(SettingsGroup(SettingsSwitch("Показывать обложки", "ic_image", identity.ShowArtwork, enabled =>
        {
            identity.SetShowArtwork(enabled);
            artKey = "\0";
            revision = -1;
            ReadMedia(animate: false);
        })));
    }

    private C.Button ThemeOption(string key, string name, string icon)
    {
        bool selected = identity.Theme == key;
        var row = SettingsRow(name, "", icon, selected ? "ic_selected" : "ic_unselected",
            () => ChooseAppearance(() => identity.SetTheme(key)), selected);
        AutomationProperties.SetItemStatus(row, selected ? UiText.Text("Выбрано") : "");
        return row;
    }

    private C.Button ColorChoice(string name, M.Brush surface, bool selected, bool custom, Action choose)
    {
        var button = Button(name, choose);
        button.Width = button.Height = 48;
        button.Padding = new W.Thickness(0);
        button.Background = M.Brushes.Transparent;
        button.Tag = new W.CornerRadius(24);
        button.ToolTip = name;
        var fill = ((M.SolidColorBrush)surface).Color;
        var ink = ThemePalette.Contrast(fill);
        var disk = new C.Border
        {
            Width = 37, Height = 37, CornerRadius = new W.CornerRadius(19),
            Background = surface, Child = custom ? Glyph("ic_add", ink, 19) : null
        };
        button.Content = new C.Border
        {
            Width = 47, Height = 47, CornerRadius = new W.CornerRadius(24),
            BorderThickness = new W.Thickness(selected ? 2 : 0), BorderBrush = palette.Accent, Child = disk
        };
        AutomationProperties.SetItemStatus(button, selected ? UiText.Text("Выбрано") : "");
        SpringPress(button);
        return button;
    }

    private C.Border ThemePreview()
    {
        var rows = new C.StackPanel { VerticalAlignment = W.VerticalAlignment.Center };
        var player = new C.DockPanel();
        var play = new C.Border
        {
            Width = 31, Height = 31, CornerRadius = new W.CornerRadius(13),
            Background = palette.Accent, Child = Glyph(Play, palette.OnAccent, 16)
        };
        C.DockPanel.SetDock(play, C.Dock.Right);
        player.Children.Add(play);
        var lines = new C.StackPanel { VerticalAlignment = W.VerticalAlignment.Center };
        lines.Children.Add(new C.Border
        {
            Width = 58, Height = 5, CornerRadius = new W.CornerRadius(3),
            Background = palette.Text, HorizontalAlignment = W.HorizontalAlignment.Left
        });
        lines.Children.Add(new C.Border
        {
            Width = 36, Height = 4, CornerRadius = new W.CornerRadius(2),
            Background = palette.Muted, HorizontalAlignment = W.HorizontalAlignment.Left, Margin = new W.Thickness(0, 6, 0, 0)
        });
        player.Children.Add(lines);
        rows.Children.Add(new C.Border
        {
            Background = palette.Raised, CornerRadius = new W.CornerRadius(16),
            Padding = new W.Thickness(9), Child = player
        });
        var rail = new C.Grid { Width = 147, Height = 15, Margin = new W.Thickness(0, 6, 0, 0) };
        rail.Children.Add(new WaveTrack { Fraction = .58, Played = palette.Accent, Rest = palette.Muted });
        rail.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Width = 6, Height = 6, Fill = palette.Accent,
            HorizontalAlignment = W.HorizontalAlignment.Left, VerticalAlignment = W.VerticalAlignment.Center,
            Margin = new W.Thickness(4 + 133 * .58, 0, 0, 0)
        });
        rows.Children.Add(rail);
        return new C.Border
        {
            Background = palette.GroupInset, CornerRadius = new W.CornerRadius(27), Height = 116,
            Child = new C.Border
            {
                Background = palette.Background, CornerRadius = new W.CornerRadius(20),
                Width = 167, Height = 94, Padding = new W.Thickness(10), Child = rows
            },
            IsHitTestVisible = false
        };
    }

    private void ChooseAppearance(Action change)
    {
        appearanceOrigin = I.Mouse.GetPosition(root);
        change();
        media.RefreshAppearance();
        var previous = palette;
        Refresh();
        if (previous != palette) return;
        appearanceOrigin = null;
        OpenSettingsSub(SettingsSubPage.Appearance, animate: false);
    }

    private void CustomColor(C.StackPanel content)
    {
        int seed = ThemePalette.Seed(identity.Accent);
        int selected = seed;
        double hue = 0, saturation = 0, value = 0;
        bool fromPicker = false;
        var plane = new ColorField(false) { Height = 155, Focusable = true, Cursor = I.Cursors.Cross };
        var strip = new ColorField(true)
        {
            Height = 28, Focusable = true, Cursor = I.Cursors.Hand, Margin = new W.Thickness(0, 9, 0, 0)
        };
        AutomationProperties.SetName(plane, UiText.Text("Насыщенность и яркость"));
        AutomationProperties.SetHelpText(plane, UiText.Text("Стрелки влево и вправо меняют насыщенность, вверх и вниз — яркость."));
        AutomationProperties.SetName(strip, UiText.Text("Тон"));
        AutomationProperties.SetHelpText(strip, UiText.Text("Стрелки влево и вправо меняют тон."));
        var picker = new C.StackPanel();
        picker.Children.Add(plane);
        picker.Children.Add(strip);
        content.Children.Add(new C.Border
        {
            Child = picker, Background = palette.GroupInset,
            CornerRadius = new W.CornerRadius(22), Padding = new W.Thickness(9)
        });

        var sample = new C.Border
        {
            Width = 36, Height = 36, Background = ThemePalette.Brush(seed),
            CornerRadius = new W.CornerRadius(11), Margin = new W.Thickness(0, 0, 10, 0)
        };
        var hex = new C.TextBox
        {
            Text = $"#{seed:X6}", MaxLength = 7, FontSize = 16,
            Foreground = palette.Text, Background = M.Brushes.Transparent, BorderThickness = new W.Thickness(0),
            VerticalContentAlignment = W.VerticalAlignment.Center, CaretBrush = palette.Text
        };
        AutomationProperties.SetName(hex, UiText.Text("Цвет HEX"));
        var hexRow = new C.DockPanel();
        C.DockPanel.SetDock(sample, C.Dock.Left);
        hexRow.Children.Add(sample);
        var hexLabel = Text("HEX", 12, palette.Muted, true);
        hexLabel.Margin = new W.Thickness(12, 0, 2, 0);
        C.DockPanel.SetDock(hexLabel, C.Dock.Right);
        hexRow.Children.Add(hexLabel);
        hexRow.Children.Add(hex);
        var input = new C.Border
        {
            Child = hexRow, Background = palette.Raised, CornerRadius = new W.CornerRadius(16),
            Margin = new W.Thickness(0, 12, 0, 0), Padding = new W.Thickness(7)
        };
        content.Children.Add(input);

        void Apply()
        {
            OpenSettingsSub(SettingsSubPage.Appearance, animate: false);
            ChooseAppearance(() => { identity.SetDynamicAccent(false); identity.SetAccent($"#{selected:X6}"); });
        }
        var apply = Button(UiText.Text("Применить"), Apply, primary: true);
        apply.MinHeight = 44;
        apply.Margin = new W.Thickness(0, 10, 0, 0);
        content.Children.Add(apply);

        void Paint()
        {
            sample.Background = ThemePalette.Brush(selected);
            plane.Show(hue, saturation, value);
            strip.Show(hue, saturation, value);
        }

        void Pick()
        {
            var rgb = ColorField.Rgb(hue, saturation, value);
            selected = rgb.R << 16 | rgb.G << 8 | rgb.B;
            fromPicker = true;
            hex.Text = $"#{selected:X6}";
            fromPicker = false;
            apply.IsEnabled = true;
            Paint();
        }

        void ReadHex()
        {
            string raw = hex.Text.Trim();
            apply.IsEnabled = ThemePalette.TryColor(raw.StartsWith('#') ? raw : "#" + raw, out int rgb);
            if (!apply.IsEnabled) return;
            selected = rgb;
            var color = Color.FromArgb(rgb | unchecked((int)0xff000000));
            int max = Math.Max(color.R, Math.Max(color.G, color.B));
            int min = Math.Min(color.R, Math.Min(color.G, color.B));
            if (max != min) hue = color.GetHue() / 360d;
            saturation = max == 0 ? 0 : (max - min) / (double)max;
            value = max / 255d;
            Paint();
        }

        plane.Picked += (s, v) => { (saturation, value) = (s, v); Pick(); };
        strip.Picked += (h, _) => { hue = h; Pick(); };
        hex.TextChanged += (_, _) => { if (!fromPicker) ReadHex(); };
        hex.KeyDown += (_, args) =>
        {
            if (args.Key != I.Key.Enter || !apply.IsEnabled) return;
            args.Handled = true;
            Apply();
        };
        ReadHex();
    }
}
