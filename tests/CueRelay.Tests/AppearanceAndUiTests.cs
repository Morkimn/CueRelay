using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PocketPlayer;
using Xunit;

namespace CueRelay.Tests;

public sealed class AppearanceAndUiTests : IDisposable
{
    private readonly string tempDir = Path.Combine(Path.GetTempPath(), "cuerelay-ui-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); }
        catch { }
    }

    [Theory]
    [InlineData("green", true)]
    [InlineData("green", false)]
    [InlineData("blue", true)]
    [InlineData("blue", false)]
    [InlineData("violet", true)]
    [InlineData("violet", false)]
    [InlineData("amber", true)]
    [InlineData("amber", false)]
    [InlineData("#FF3366", true)]
    [InlineData("#FF3366", false)]
    [InlineData("#FFFFFF", false)]
    [InlineData("#000000", true)]
    public void ThemePalette_HasValidFrozenBrushesAndDistinctSurfaces(string accent, bool dark)
    {
        var palette = ThemePalette.Get(accent, dark);
        Assert.Equal(dark, palette.IsDark);
        Assert.True(palette.Background.IsFrozen);
        Assert.True(palette.Card.IsFrozen);
        Assert.True(palette.Raised.IsFrozen);
        Assert.True(palette.Accent.IsFrozen);

        var bg = ((SolidColorBrush)palette.Background).Color;
        var card = ((SolidColorBrush)palette.Card).Color;
        var raised = ((SolidColorBrush)palette.Raised).Color;
        Assert.NotEqual(bg, card);
        Assert.NotEqual(card, raised);
    }

    [Fact]
    public void ThemePalette_ExtractDominantHex_IgnoresNearBlackAndNearWhite()
    {
        using var black = new System.Drawing.Bitmap(16, 16);
        using (var g = System.Drawing.Graphics.FromImage(black)) g.Clear(System.Drawing.Color.FromArgb(10, 10, 10));
        using var msBlack = new MemoryStream();
        black.Save(msBlack, System.Drawing.Imaging.ImageFormat.Png);
        Assert.Null(ThemePalette.ExtractDominantHex(msBlack.ToArray()));

        using var white = new System.Drawing.Bitmap(16, 16);
        using (var g = System.Drawing.Graphics.FromImage(white)) g.Clear(System.Drawing.Color.FromArgb(250, 250, 250));
        using var msWhite = new MemoryStream();
        white.Save(msWhite, System.Drawing.Imaging.ImageFormat.Png);
        Assert.Null(ThemePalette.ExtractDominantHex(msWhite.ToArray()));

        Assert.Null(ThemePalette.ExtractDominantHex([1, 2, 3, 4]));
    }

    [Fact]
    public void UiTemplates_SwitchTemplate_BindsRowRadiusAttachedProperty()
    {
        RunOnSta(() =>
        {
            var template = UiTemplates.CreateSwitchTemplate();
            Assert.NotNull(template);
            var chk = new System.Windows.Controls.CheckBox { Template = template };
            var expected = new CornerRadius(21, 21, 8, 8);
            UiTemplates.SetRowRadius(chk, expected);
            Assert.Equal(expected, UiTemplates.GetRowRadius(chk));
            Assert.True(chk.ApplyTemplate());
            var outerBorder = Assert.IsType<Border>(VisualTreeHelper.GetChild(chk, 0));
            Assert.Equal(expected, outerBorder.CornerRadius);
        });
    }

    [Fact]
    public void Dashboard_MiniPlayerToggle_DoesNotCrash()
    {
        RunOnSta(() =>
        {
            using var identity = new Identity(tempDir);
            using var media = new Media(identity);
            var phone = new PhoneRemote(identity);
            var dashboard = new Dashboard(identity, media, phone);
            try
            {
                // Directly guards against the BuildMiniPlayer logical-parent crash
                dashboard.ToggleMiniMode();
                dashboard.ToggleMiniMode();
            }
            finally
            {
                dashboard.CloseProgram();
            }
        });
    }

    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(10_000), "STA UI test timed out");
        if (failure is not null) throw failure;
    }
}
