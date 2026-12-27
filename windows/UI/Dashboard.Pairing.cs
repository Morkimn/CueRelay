using System.IO;
using System.Windows.Automation;
using QRCoder;
using W = System.Windows;
using C = System.Windows.Controls;
using I = System.Windows.Input;
using M = System.Windows.Media;

namespace PocketPlayer;

internal sealed partial class Dashboard
{
    private void StartPairing()
    {
        secureClipboard.ClearIfUnchanged();
        var addresses = Network.LocalAddresses();
        if (addresses.Count == 0)
        {
            OpenPanel(Panel.Pairing);
            return;
        }
        try { payload = identity.OpenPairing(addresses, Program.Port); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            payload = null;
            Diagnostics.Record("pairing", "open_failed", error);
        }
        OpenPanel(Panel.Pairing);
    }

    private void ClearInvitation()
    {
        payload = null;
        secureClipboard.ClearIfUnchanged();
        try { identity.CancelPairing(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Record("pairing", "cancel_failed", error);
        }
    }

    /// <summary>
    /// Full-page Sources tab (matching Android design code) with live auto-refresh.
    /// </summary>
    private void RenderSourcesPage()
    {
        if (sourcesHost is null) return;
        var selected = activeTarget.SelectedSourceId ?? "";
        var sources = activeTarget.ReadState().Sources;
        var sig = new System.Text.StringBuilder(activeTarget.IsRemote ? "phone|" : "pc|").Append(selected);
        foreach (var s in sources) sig.Append('|').Append(s.Id).Append('|').Append(s.Title).Append('|').Append(s.Playing);
        var nextSig = sig.ToString();
        if (nextSig == sourcesSignature) return;
        sourcesSignature = nextSig;

        sourcesHost.Children.Clear();
        void Choose(string? id)
        {
            activeTarget.SelectedSourceId = id;
            revision = -1;
            NavigatePage(Page.Player);
        }

        if (sources.Length == 0)
        {
            var empty = Text(UiText.Text("Нет активных источников"), 15, palette.Muted);
            empty.Margin = new W.Thickness(12, 14, 12, 14);
            sourcesHost.Children.Add(SettingsGroup(empty));
            return;
        }

        bool automatic = string.IsNullOrEmpty(selected) || !sources.Any(source => source.Id == selected);
        sourcesHost.Children.Add(SettingsGroup(SettingsRow(UiText.Text("Автовыбор"),
            activeTarget.IsRemote ? UiText.Text("Текущая сессия Android") : UiText.Text("Текущая сессия Windows"),
            "ic_auto", automatic ? "ic_check" : "ic_right", () => Choose(null), automatic)));

        var grid = new C.Primitives.UniformGrid { Columns = 2, Margin = new W.Thickness(-5, 14, -5, 0) };
        foreach (var source in sources)
        {
            bool active = selected == source.Id;
            var title = string.IsNullOrWhiteSpace(source.Title) ? source.App : source.Title;
            var tile = Button(source.App, () => Choose(source.Id));
            tile.Tag = new W.CornerRadius(24);
            tile.Margin = new W.Thickness(5, 0, 5, 10);
            tile.Padding = new W.Thickness(15, 14, 15, 14);
            tile.MinHeight = 112;
            tile.HorizontalContentAlignment = W.HorizontalAlignment.Stretch;
            tile.Background = active ? palette.DockSelection : palette.Card;
            AutomationProperties.SetItemStatus(tile, active ? UiText.Text("Выбрано") : "");

            var labels = new C.StackPanel();
            var topRow = new C.DockPanel { Margin = new W.Thickness(0, 0, 0, 8) };
            var icon = Glyph(active ? "ic_check" : (source.Playing ? "ic_play" : "ic_note"),
                active || source.Playing ? palette.Accent : palette.Muted, 20);
            icon.HorizontalAlignment = W.HorizontalAlignment.Left;
            topRow.Children.Add(icon);
            labels.Children.Add(topRow);

            var app = Text(source.App, 16, palette.Text, true);
            app.TextTrimming = W.TextTrimming.CharacterEllipsis;
            labels.Children.Add(app);
            var track = Text(title, 13, palette.Muted);
            track.TextTrimming = W.TextTrimming.CharacterEllipsis;
            track.Margin = new W.Thickness(0, 2, 0, 0);
            labels.Children.Add(track);
            tile.Content = labels;
            SpringPress(tile);
            grid.Children.Add(tile);
        }
        sourcesHost.Children.Add(grid);
    }

    private void ManageDevice(C.StackPanel content, bool focusUnpair)
    {
        var header = SettingsLabel(DeviceTitle(), PhoneStatusLabel(lastPhoneStatus), Phone);
        header.Margin = new W.Thickness(9, 8, 8, 8);
        content.Children.Add(SettingsGroup(header));

        Section(content, UiText.Text("Подключение"));
        var replace = SettingsRow(UiText.Text("Заменить телефон"), UiText.Text("После новой привязки прежний доступ будет отозван"),
            "ic_qr", "ic_right", StartPairing);
        var unpair = SettingsRow(UiText.Text("Отвязать телефон"), "", "ic_unlink", "ic_right", () =>
        {
            if (identity.PairKey is not { } pairKey) return;
            unpairTarget = (pairKey, DeviceTitle());
            OpenPanel(Panel.Unpair);
        });
        if (focusUnpair) unpair.Loaded += (_, _) => { if (panel == Panel.Device) unpair.Focus(); };
        content.Children.Add(SettingsGroup(replace, unpair));
    }

    private C.Border UnpairConfirmation(string pairKey, string deviceTitle, bool animate)
    {
        var card = Card(23);
        card.Width = 390;
        card.HorizontalAlignment = W.HorizontalAlignment.Center;
        card.VerticalAlignment = W.VerticalAlignment.Center;
        I.KeyboardNavigation.SetTabNavigation(card, I.KeyboardNavigationMode.Cycle);
        AutomationProperties.SetName(card, UiText.Text("Подтверждение отвязки телефона"));
        var content = new C.StackPanel();
        card.Child = content;
        content.Children.Add(new C.Border
        {
            Width = 44, Height = 44, CornerRadius = new W.CornerRadius(14), Background = palette.Raised,
            HorizontalAlignment = W.HorizontalAlignment.Left,
            Child = Glyph("ic_unlink", palette.Accent, 23)
        });
        var heading = Text(UiText.Text("Отвязать телефон?"), 23, palette.Text, true);
        heading.Margin = new W.Thickness(0, 12, 0, 6);
        content.Children.Add(heading);
        var message = Text(string.Format(UiText.Text("«{0}» потеряет доступ к управлению воспроизведением. Для повторного подключения понадобится новая привязка."), deviceTitle),
            14, palette.Muted);
        message.TextWrapping = W.TextWrapping.Wrap;
        content.Children.Add(message);

        var actions = new C.Primitives.UniformGrid { Rows = 1, Margin = new W.Thickness(0, 20, 0, 0) };
        var cancel = Button(UiText.Text("Отмена"), DismissPanel);
        cancel.Margin = new W.Thickness(0, 0, 4, 0);
        cancel.Loaded += (_, _) => { if (panel == Panel.Unpair && ReferenceEquals(drawer, card)) cancel.Focus(); };
        var confirm = Button(UiText.Text("Отвязать"), () =>
        {
            if (panel != Panel.Unpair) return;
            if (!identity.Forget(expectedPairKey: pairKey)) { DismissPanel(); return; }
            if (activeTarget.IsRemote) SelectTarget(false);
            ReadDevice();
            ClosePanel();
            if (currentPage == Page.Settings) RenderCurrentPage(animate: false);
        }, primary: true);
        confirm.Margin = new W.Thickness(4, 0, 0, 0);
        SpringPress(cancel);
        SpringPress(confirm);
        actions.Children.Add(cancel);
        actions.Children.Add(confirm);
        content.Children.Add(actions);

        if (animate && Motion)
        {
            card.RenderTransformOrigin = new W.Point(.5, .5);
            var scale = new M.ScaleTransform();
            card.RenderTransform = scale;
            scale.BeginAnimation(M.ScaleTransform.ScaleXProperty, UiTemplates.Bounce(.95, 1, 260));
            scale.BeginAnimation(M.ScaleTransform.ScaleYProperty, UiTemplates.Bounce(.95, 1, 260));
            card.BeginAnimation(OpacityProperty, UiTemplates.Ease(.35, 1, 160));
        }
        return card;
    }

    private void Pairing(C.StackPanel content)
    {
        if (displayedAttempt is { } pending)
        {
            PairConfirmation(content, pending);
            return;
        }
        var note = Text(payload is null ? UiText.Text("Подключи ПК к домашней сети или обнови код.") :
            UiText.Text("Открой приложение CueRelay на телефоне и отсканируй код. Код действует три минуты."),
            14, palette.Muted);
        note.TextWrapping = W.TextWrapping.Wrap;
        content.Children.Add(note);
        if (payload is not null)
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
            using var png = new PngByteQRCode(data);
            var image = new C.Image { Source = UiTemplates.DecodeBitmap(png.GetGraphic(6)), Width = 209, Height = 209 };
            AutomationProperties.SetName(image, UiText.Text("QR-код привязки"));
            M.RenderOptions.SetBitmapScalingMode(image, M.BitmapScalingMode.NearestNeighbor);
            content.Children.Add(new C.Border
            {
                Background = M.Brushes.White, CornerRadius = new W.CornerRadius(17), Width = 225, Height = 225,
                Margin = new W.Thickness(0, 14, 0, 12), Child = image,
            });
            content.Children.Add(Row(UiText.Text("Скопировать временный код"), "", false, () =>
            {
                if (payload is null) return;
                note.Text = secureClipboard.CopyTemporary(payload, TimeSpan.FromMinutes(1))
                    ? UiText.Text("Временный код скопирован на 60 секунд.")
                    : UiText.Text("Не удалось скопировать код. Попробуй ещё раз.");
            }));
        }
        content.Children.Add(Row(UiText.Text("Обновить QR-код"), "", false, StartPairing));
    }

    private void PairConfirmation(C.StackPanel content, Identity.PairAttempt attempt)
    {
        var deviceRow = new C.DockPanel();
        var icon = new C.Border
        {
            Width = 35, Height = 35, CornerRadius = new W.CornerRadius(11), Background = palette.Accent,
            Margin = new W.Thickness(0, 0, 11, 0), Child = Glyph(Phone, palette.OnAccent, 21)
        };
        C.DockPanel.SetDock(icon, C.Dock.Left);
        deviceRow.Children.Add(icon);
        var name = Text(attempt.Device, 17, palette.Text, true);
        name.TextWrapping = W.TextWrapping.Wrap;
        deviceRow.Children.Add(name);
        content.Children.Add(new C.Border
        {
            Child = deviceRow, Background = palette.Raised,
            CornerRadius = new W.CornerRadius(19), Padding = new W.Thickness(12, 10, 12, 10)
        });

        var code = new C.StackPanel();
        var caption = Text(UiText.Text("Код проверки"), 13, palette.Text, true);
        caption.TextAlignment = W.TextAlignment.Center;
        code.Children.Add(caption);
        var digits = Text(attempt.Check.Insert(3, " "), 34, palette.Text, true);
        digits.TextAlignment = W.TextAlignment.Center;
        code.Children.Add(digits);
        content.Children.Add(new C.Border
        {
            Child = code, Background = palette.CodeSurface, CornerRadius = new W.CornerRadius(19),
            Margin = new W.Thickness(0, 10, 0, 12), Padding = new W.Thickness(14, 11, 14, 10)
        });

        var message = Text(attempt.Status switch
        {
            "approved" => UiText.Text("На телефоне нажми «Код совпадает», если ещё не нажал, и дождись подключения."),
            "denied" => UiText.Text("Можно начать привязку заново."),
            _ => UiText.Text("Сверь цифры с кодом в CueRelay на телефоне.")
        }, 15, palette.Muted);
        message.TextWrapping = W.TextWrapping.Wrap;
        content.Children.Add(message);

        if (attempt.Status == "pending")
        {
            var approve = Button(UiText.Text("Это мой телефон"), () =>
            {
                try { identity.DecidePair(attempt.Id, true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    message.Text = UiText.Text("Windows не смогла сохранить привязку. Проверь доступ к папке данных CueRelay и повтори.");
                }
            }, primary: true);
            approve.Margin = new W.Thickness(0, 12, 0, 5);
            approve.MinHeight = 49;
            approve.Tag = new W.CornerRadius(17);
            var reject = Button(UiText.Text("Это не мой телефон"), () => identity.DecidePair(attempt.Id, false));
            reject.MinHeight = 46;
            reject.Tag = new W.CornerRadius(17);
            SpringPress(approve);
            SpringPress(reject);
            content.Children.Add(approve);
            content.Children.Add(reject);
        }
        else
        {
            var retry = Button(UiText.Text("Новый QR-код"), StartPairing);
            retry.Margin = new W.Thickness(0, 12, 0, 0);
            retry.MinHeight = 46;
            retry.Tag = new W.CornerRadius(17);
            content.Children.Add(retry);
        }
    }
}
