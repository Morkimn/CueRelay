using System.IO;
using System.Windows.Automation;
using W = System.Windows;
using C = System.Windows.Controls;
using I = System.Windows.Input;
using M = System.Windows.Media;
using A = System.Windows.Media.Animation;

namespace PocketPlayer;

internal sealed partial class Dashboard
{
    private void RenderSettingsPage(C.StackPanel content)
    {
        Section(content, UiText.Text("Подключение"));
        var phoneItem = identity.Paired
            ? SettingsRow(DeviceTitle(), PhoneStatusLabel(lastPhoneStatus), Phone, "ic_right", () => OpenSettingsSub(SettingsSubPage.Device))
            : SettingsRow(UiText.Text("Подключить телефон"), UiText.Text("Привязка по QR"), "ic_qr", "ic_right", StartPairing);
        content.Children.Add(SettingsGroup(phoneItem));

        Section(content, UiText.Text("Интерфейс"));
        content.Children.Add(SettingsGroup(
            SettingsRow(UiText.Text("Оформление"), UiText.Text("Тема, цвет и обложки"), "ic_appearance", "ic_right",
                () => OpenSettingsSub(SettingsSubPage.Appearance)),
            SettingsSwitch("Упростить анимации", "ic_appearance", identity.ReduceMotion, identity.SetReduceMotion,
                UiText.Text("Убирает переходы и эффекты движения."))
        ));

        Section(content, UiText.Text("Управление"));
        content.Children.Add(SettingsGroup(
            SettingsRow(UiText.Text("Устройство при запуске"),
                identity.StartWithPhone ? UiText.Text("Телефон") : UiText.Text("ПК"), Computer, "ic_right", () =>
                {
                    identity.SetStartWithPhone(!identity.StartWithPhone);
                    RenderCurrentPage(animate: false);
                }),
            SettingsRow(UiText.Text("Аудиовыход"), AudioChipLabel(), "ic_volume", "ic_right",
                () => OpenSettingsSub(SettingsSubPage.AudioOutputs)),
            SettingsRow(UiText.Text("Мини-плеер поверх окон"), UiText.Text("Компактное плавающее окно"), "ic_note", "ic_right",
                () => SetMiniMode(true))
        ));

        Section(content, "Windows");
        var installed = File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));
        var start = SettingsSwitch("Автозапуск", "ic_monitor", installed && StartupManager.StartsAtLogin(), null,
            installed ? "" : UiText.Text("Доступен после установки"));
        start.IsEnabled = installed;
        var errorNote = Text(UiText.Text("Не удалось изменить автозапуск."), 13, palette.Muted);
        errorNote.Margin = new W.Thickness(8, 8, 0, 0);
        errorNote.Visibility = W.Visibility.Collapsed;
        start.Click += (_, _) =>
        {
            try
            {
                StartupManager.SetStartup(start.IsChecked == true);
                errorNote.Visibility = W.Visibility.Collapsed;
            }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException)
            {
                start.IsChecked = StartupManager.StartsAtLogin();
                errorNote.Visibility = W.Visibility.Visible;
            }
        };
        content.Children.Add(SettingsGroup(
            start,
            SettingsSwitch("Экономия памяти в трее", "ic_monitor", identity.ReleaseWindow, identity.SetReleaseWindow,
                UiText.Text("Освобождает окно при закрытии. Связь продолжает работать."))
        ));
        content.Children.Add(errorNote);

        Section(content, UiText.Text("Приложение"));
        content.Children.Add(SettingsGroup(
            SettingsRow(UiText.Text("Язык"), identity.Language == "en" ? "English" : "Русский",
                "ic_language", "ic_right", () => OpenSettingsSub(SettingsSubPage.Language)),
            SettingsRow(UiText.Text("Обновления"), UiText.Text("Версия ") + ReleaseUpdates.CurrentVersion.ToString(3),
                "ic_retry", "ic_right", () => OpenSettingsSub(SettingsSubPage.Update)),
            SettingsRow(UiText.Text("Диагностика"), UiText.Text("Просмотреть или сохранить журнал"),
                "ic_source", "ic_right", () => OpenSettingsSub(SettingsSubPage.Diagnostics))
        ));
    }

    private void ShowAudioOutputs(C.StackPanel content)
    {
        var devices = AudioOutputs.List();
        if (devices.Length == 0)
        {
            var empty = Text(UiText.Text("Устройства вывода не найдены"), 14, palette.Muted);
            empty.Margin = new W.Thickness(12);
            content.Children.Add(SettingsGroup(empty));
            return;
        }
        var items = new W.FrameworkElement[devices.Length];
        for (int i = 0; i < devices.Length; i++)
        {
            var dev = devices[i];
            items[i] = SettingsRow(dev.Name, dev.IsDefault ? UiText.Text("Активно сейчас") : "", "ic_volume",
                dev.IsDefault ? "ic_selected" : "ic_unselected", () =>
                {
                    if (AudioOutputs.SetDefault(dev.Id))
                    {
                        activeAudioName = dev.Name;
                        OpenSettingsSub(SettingsSubPage.AudioOutputs, animate: false);
                    }
                }, dev.IsDefault);
        }
        content.Children.Add(SettingsGroup(items));
    }

    private void LanguageSettings(C.StackPanel content)
    {
        var choices = new[] { ("ru", "Русский"), ("en", "English") };
        var items = new W.FrameworkElement[choices.Length];
        for (int i = 0; i < choices.Length; i++)
        {
            var (language, name) = choices[i];
            bool selected = identity.Language == language;
            var row = SettingsRow(name, "", "ic_language", selected ? "ic_selected" : "ic_unselected",
                () => ChangeLanguage(language), selected);
            AutomationProperties.SetItemStatus(row, selected ? UiText.Text("Выбрано") : "");
            items[i] = row;
        }
        content.Children.Add(SettingsGroup(items));
    }

    private void ChangeLanguage(string language)
    {
        if (identity.Language == language) return;
        identity.SetLanguage(language);
        UiText.Language = identity.Language;
        Build();
        OpenSettingsSub(SettingsSubPage.Language, animate: false);
    }

    private C.CheckBox SettingsSwitch(string title, string icon, bool value, Action<bool>? change, string detail = "")
    {
        var control = new C.CheckBox
        {
            Template = settingSwitchTemplate, MinHeight = 58, Cursor = I.Cursors.Hand,
            Background = palette.Card, Foreground = palette.OnAccent, BorderBrush = palette.Raised,
            Tag = palette.Accent, IsChecked = value, Content = SettingsLabel(UiText.Text(title), detail, icon)
        };
        AutomationProperties.SetName(control, UiText.Text(title));
        void Move(bool animate)
        {
            if (control.Template.FindName("Knob", control) is not W.FrameworkElement knob ||
                knob.RenderTransform is not M.TranslateTransform offset) return;
            if (offset.IsFrozen) knob.RenderTransform = offset = offset.CloneCurrentValue();
            double before = offset.X, target = control.IsChecked == true ? 20 : 0;
            offset.BeginAnimation(M.TranslateTransform.XProperty, null);
            offset.X = target;
            if (animate && Motion)
            {
                var slide = UiTemplates.Ease(before, target, 160);
                slide.FillBehavior = A.FillBehavior.Stop;
                offset.BeginAnimation(M.TranslateTransform.XProperty, slide);
            }
        }
        control.Loaded += (_, _) => Move(false);
        void Change(object sender, W.RoutedEventArgs args)
        {
            if (!control.IsLoaded) return;
            change?.Invoke(control.IsChecked == true);
            Move(true);
        }
        control.Checked += Change;
        control.Unchecked += Change;
        return control;
    }

    private void PaintUpdateNotice()
    {
        if (updateNotice is null) return;
        updateNotice.Visibility = availableUpdate is null ? W.Visibility.Collapsed : W.Visibility.Visible;
        if (availableUpdate is { } release)
        {
            updateNotice.Content = UiText.Text("Доступно обновление ") + release.Version;
            AutomationProperties.SetName(updateNotice, (string)updateNotice.Content);
        }
    }

    private async Task CheckUpdates()
    {
        if (checkingUpdates || installingUpdate) return;
        checkingUpdates = true;
        nextUpdateCheck = Environment.TickCount64 + (long)TimeSpan.FromHours(6).TotalMilliseconds;
        updateStatus = UiText.Text("Проверяем GitHub…");
        PaintUpdatePanel();
        try
        {
            availableUpdate = await ReleaseUpdates.Check(CancellationToken.None);
            updateStatus = availableUpdate is null ? UiText.Text("Версия актуальна") : "";
            Diagnostics.Record("updates", availableUpdate is null ? "up_to_date" : "update_available");
        }
        catch (Exception error)
        {
            updateStatus = UiText.Text("Не удалось проверить обновления. Попробуй позже.");
            Diagnostics.Record("updates", "check_failed", error);
        }
        finally
        {
            checkingUpdates = false;
            PaintUpdateNotice();
            PaintUpdatePanel();
        }
    }

    private void ShowUpdates(C.StackPanel content)
    {
        if (Program.IsDevelopment)
        {
            content.Children.Add(Text(UiText.Text("Локальная сборка Dev"), 15, palette.Text, true));
            return;
        }
        var summary = new C.StackPanel();
        var heading = new C.DockPanel();
        var version = new C.Border
        {
            Child = Text($"v{ReleaseUpdates.CurrentVersion.ToString(3)}", 12, palette.Text, true),
            Background = palette.Card, CornerRadius = new W.CornerRadius(13),
            Padding = new W.Thickness(10, 5, 10, 5), VerticalAlignment = W.VerticalAlignment.Center
        };
        C.DockPanel.SetDock(version, C.Dock.Right);
        heading.Children.Add(version);
        var logo = new C.Border
        {
            Width = 35, Height = 35, CornerRadius = new W.CornerRadius(11), Background = palette.Accent,
            Margin = new W.Thickness(0, 0, 10, 0), Child = Glyph(Logo, palette.OnAccent, 20)
        };
        C.DockPanel.SetDock(logo, C.Dock.Left);
        heading.Children.Add(logo);
        heading.Children.Add(Text(Program.Title, 16, palette.Text, true));
        summary.Children.Add(heading);
        updateDetails = Text("", 13, palette.Muted);
        updateDetails.TextWrapping = W.TextWrapping.Wrap;
        updateDetails.Margin = new W.Thickness(0, 8, 0, 0);
        summary.Children.Add(updateDetails);
        content.Children.Add(new C.Border
        {
            Child = summary, Background = palette.GroupInset, CornerRadius = new W.CornerRadius(20),
            Padding = new W.Thickness(13, 12, 13, 12), Margin = new W.Thickness(0, 0, 0, 12)
        });
        installUpdateButton = Button(UiText.Text("Скачать и установить"), () =>
        {
            if (availableUpdate is { } update) _ = InstallUpdate(update);
        }, primary: true);
        installUpdateButton.MinHeight = 49;
        installUpdateButton.Margin = new W.Thickness(0, 0, 0, 6);
        content.Children.Add(installUpdateButton);
        checkUpdateButton = Button(UiText.Text("Проверить обновления"), () => _ = CheckUpdates());
        checkUpdateButton.MinHeight = 46;
        content.Children.Add(checkUpdateButton);
        PaintUpdatePanel();
    }

    private void PaintUpdatePanel()
    {
        if (currentPage != Page.Settings || settingsSub != SettingsSubPage.Update ||
            updateDetails is null || checkUpdateButton is null || installUpdateButton is null) return;
        updateDetails.Text = updateStatus.Length > 0 ? updateStatus : availableUpdate is { } update
            ? UiText.Text("Доступна версия ") + update.Version : UiText.Text("Проверка через GitHub Releases");
        updateDetails.Foreground = availableUpdate is not null && updateStatus.Length == 0 ? palette.Accent : palette.Muted;
        checkUpdateButton.IsEnabled = installUpdateButton.IsEnabled = !checkingUpdates && !installingUpdate;
        installUpdateButton.Visibility = availableUpdate is null ? W.Visibility.Collapsed : W.Visibility.Visible;
    }

    private async Task InstallUpdate(ReleaseUpdates.Release update)
    {
        if (installingUpdate) return;
        installingUpdate = true;
        updateStatus = UiText.Text("Загружаем и проверяем установщик…");
        PaintUpdatePanel();
        try
        {
            await ReleaseUpdates.Install(update, CancellationToken.None);
            updateStatus = UiText.Text("Продолжи в установщике Windows.");
            Diagnostics.Record("updates", "installer_started");
        }
        catch (Exception error)
        {
            updateStatus = UiText.Text("Не удалось запустить обновление.");
            Diagnostics.Record("updates", "install_failed", error);
        }
        finally
        {
            installingUpdate = false;
            PaintUpdatePanel();
        }
    }

    private void ShowDiagnostics(C.StackPanel content)
    {
        string log;
        try { log = Diagnostics.Read(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            log = "";
        }
        var snapshot = Text(log.Length == 0 ? UiText.Text("Журнал пока пуст.") : UiText.Text("Последние события"), 14, palette.Muted);
        content.Children.Add(snapshot);
        if (log.Length == 0) return;
        content.Children.Add(new C.TextBox
        {
            Text = string.Join('\n', log.Split('\n').TakeLast(100)), IsReadOnly = true, TextWrapping = W.TextWrapping.Wrap,
            VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto, MaxHeight = 275, FontSize = 12,
            Background = palette.Background, Foreground = palette.Text, BorderThickness = new W.Thickness(0),
            Margin = new W.Thickness(0, 8, 0, 10), Padding = new W.Thickness(8)
        });
        content.Children.Add(Button(UiText.Text("Сохранить журнал"), () =>
        {
            var save = new Microsoft.Win32.SaveFileDialog { FileName = "CueRelay-Diagnostics.jsonl", Filter = "JSON Lines (*.jsonl)|*.jsonl" };
            if (save.ShowDialog(this) != true) return;
            try { File.WriteAllText(save.FileName, log); snapshot.Text = UiText.Text("Журнал сохранён."); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                snapshot.Text = UiText.Text("Не удалось сохранить журнал.");
                Diagnostics.Record("diagnostics", "export_failed", error);
            }
        }));
    }

    /// <summary>
    /// Automatically stitches CornerRadius and 2px gaps for BOTH Button rows and CheckBox switches.
    /// </summary>
    private C.Border SettingsGroup(params W.FrameworkElement[] items)
    {
        var stack = new C.StackPanel();
        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i];
            if (i > 0) item.Margin = new W.Thickness(0, 2, 0, 0);
            W.CornerRadius radius = items.Length == 1
                ? new W.CornerRadius(21)
                : i == 0 ? new W.CornerRadius(21, 21, 8, 8)
                : i == items.Length - 1 ? new W.CornerRadius(8, 8, 21, 21)
                : new W.CornerRadius(8);
            if (item is C.Button btn) btn.Tag = radius;
            else if (item is C.CheckBox chk) UiTemplates.SetRowRadius(chk, radius);
            stack.Children.Add(item);
        }
        return new C.Border
        {
            Background = palette.GroupInset, CornerRadius = new W.CornerRadius(25),
            Padding = new W.Thickness(4), Child = stack
        };
    }

    private C.Button SettingsRow(string title, string detail, string icon, string indicator, Action choose, bool selected = false)
    {
        var row = Button(title, choose);
        row.Tag = new W.CornerRadius(21);
        row.MinHeight = 58;
        row.Padding = new W.Thickness(8, 5, 10, 5);
        row.HorizontalContentAlignment = W.HorizontalAlignment.Stretch;
        row.Background = selected ? palette.Raised : palette.Card;
        var line = new C.DockPanel();
        var trailing = Glyph(indicator, selected ? palette.Accent : palette.Muted, 20);
        C.DockPanel.SetDock(trailing, C.Dock.Right);
        line.Children.Add(trailing);
        line.Children.Add(SettingsLabel(title, detail, icon));
        row.Content = line;
        return row;
    }

    private C.DockPanel SettingsLabel(string title, string detail, string icon)
    {
        var line = new C.DockPanel();
        var leading = new C.Border
        {
            Width = 37, Height = 37, Background = palette.Raised,
            CornerRadius = new W.CornerRadius(12), Margin = new W.Thickness(0, 0, 11, 0),
            Child = Glyph(icon, palette.Accent, 20)
        };
        C.DockPanel.SetDock(leading, C.Dock.Left);
        line.Children.Add(leading);
        var labels = new C.StackPanel { VerticalAlignment = W.VerticalAlignment.Center, Margin = new W.Thickness(0, 0, 7, 0) };
        var heading = Text(title, 15, palette.Text, true);
        heading.TextWrapping = W.TextWrapping.Wrap;
        labels.Children.Add(heading);
        if (detail.Length > 0)
        {
            var summary = Text(detail, 12, palette.Muted);
            summary.TextWrapping = W.TextWrapping.Wrap;
            labels.Children.Add(summary);
        }
        line.Children.Add(labels);
        return line;
    }
}
