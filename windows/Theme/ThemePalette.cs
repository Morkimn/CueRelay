using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Microsoft.Win32;
using W = System.Windows;
using M = System.Windows.Media;

namespace PocketPlayer;

/// <summary>
/// Dynamic color palette, theme resolution, dominant cover color extraction, and Windows DWM title bar styling.
/// </summary>
internal sealed record ThemePalette(
    bool IsDark, M.Brush Background, M.Brush Card, M.Brush Raised,
    M.Brush Text, M.Brush Muted, M.Brush Accent, M.Brush OnAccent)
{
    public M.Brush GroupInset => Between(Card, Raised, .36);
    public M.Brush CodeSurface => Between(Raised, Accent, .16);
    public M.Brush DockSelection => Between(Raised, Accent, IsDark ? .20 : .23);

    private static readonly Dictionary<string, int> Seeds = new()
    {
        ["green"] = 0x4a9a65,
        ["blue"] = 0x468cc6,
        ["violet"] = 0x865ac8,
        ["amber"] = 0xb48430
    };

    private static readonly Dictionary<(int, bool), ThemePalette> Cache = new();

    public static ThemePalette Resolve(Identity identity, string? accentOverride = null)
    {
        var mode = identity.Theme;
        var systemLight = Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 1) is not 0;
        return Get(accentOverride ?? identity.Accent, mode == "dark" || mode == "system" && !systemLight);
    }

    public static string? ExtractDominantHex(byte[]? imageBytes)
    {
        if (imageBytes is null || imageBytes.Length == 0) return null;
        try
        {
            using var ms = new MemoryStream(imageBytes);
            using var bmp = new Bitmap(ms);
            long rSum = 0, gSum = 0, bSum = 0, weightSum = 0;
            int stepX = Math.Max(1, bmp.Width / 16);
            int stepY = Math.Max(1, bmp.Height / 16);
            for (int y = 0; y < bmp.Height; y += stepY)
            {
                for (int x = 0; x < bmp.Width; x += stepX)
                {
                    var c = bmp.GetPixel(x, y);
                    int max = Math.Max(c.R, Math.Max(c.G, c.B));
                    int min = Math.Min(c.R, Math.Min(c.G, c.B));
                    if (max < 35 || min > 235) continue;
                    int sat = max - min;
                    long weight = 1 + (sat * sat) / 256;
                    rSum += c.R * weight;
                    gSum += c.G * weight;
                    bSum += c.B * weight;
                    weightSum += weight;
                }
            }
            if (weightSum == 0) return null;
            byte r = (byte)Math.Clamp(rSum / weightSum, 0, 255);
            byte g = (byte)Math.Clamp(gSum / weightSum, 0, 255);
            byte b = (byte)Math.Clamp(bSum / weightSum, 0, 255);
            return $"#{r:X2}{g:X2}{b:X2}";
        }
        catch { return null; }
    }

    public static bool TryColor(string value, out int rgb)
    {
        rgb = 0;
        var clean = value.Trim();
        if (clean.StartsWith('#')) clean = clean[1..];
        return clean.Length == 6 && int.TryParse(clean, System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out rgb);
    }

    public static int Seed(string key) => TryColor(key, out int rgb) ? rgb : Seeds.GetValueOrDefault(key, Seeds["green"]);

    public static M.Brush Contrast(M.Color fill) => Luminance(Rgb(fill)) > .179 ? M.Brushes.Black : M.Brushes.White;

    public static ThemePalette Get(string key, bool dark)
    {
        int seed = Seed(key);
        if (Cache.TryGetValue((seed, dark), out var palette)) return palette;
        var primary = Mix(seed, 0x15151a, .37);
        while (Luminance(primary) > .178) primary = Mix(primary, 0, .1);
        var value = dark
            ? new ThemePalette(true, Brush(Mix(0x15151a, seed, .18)), Brush(Mix(0x202126, seed, .24)),
                Brush(Mix(0x303036, seed, .30)), Brush(Mix(0xf8f8fb, seed, .055)), Brush(Mix(0xd0d0d7, seed, .17)),
                Brush(Mix(seed, 0xffffff, .59)), Brush(Mix(0x101015, seed, .26)))
            : new ThemePalette(false, Brush(Mix(0xfcfcff, seed, .065)), Brush(Mix(0xf7f7fc, seed, .14)),
                Brush(Mix(0xf1f1f7, seed, .20)), Brush(Mix(0x181822, seed, .075)), Brush(Mix(0x343442, seed, .23)),
                Brush(primary), M.Brushes.White);
        if (Cache.Count > 30) Cache.Clear();
        return Cache[(seed, dark)] = value;
    }

    public static M.Brush Brush(int rgb)
    {
        var value = new M.SolidColorBrush(M.Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        value.Freeze();
        return value;
    }

    public void ApplyTitleBar(W.Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero) return;
        int dark = IsDark ? 1 : 0;
        DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        int background = CaptionColor(Background), foreground = CaptionColor(Text);
        DwmSetWindowAttribute(handle, 34, ref background, sizeof(int));
        DwmSetWindowAttribute(handle, 35, ref background, sizeof(int));
        DwmSetWindowAttribute(handle, 36, ref foreground, sizeof(int));
    }

    private static M.Brush Between(M.Brush one, M.Brush other, double amount) =>
        Brush(Mix(Rgb(((M.SolidColorBrush)one).Color), Rgb(((M.SolidColorBrush)other).Color), amount));

    private static int Rgb(M.Color color) => color.R << 16 | color.G << 8 | color.B;

    private static int Mix(int a, int b, double amount)
    {
        int Channel(int shift) => (int)Math.Round(((a >> shift) & 255) * (1 - amount) + ((b >> shift) & 255) * amount,
            MidpointRounding.AwayFromZero);
        return Channel(16) << 16 | Channel(8) << 8 | Channel(0);
    }

    private static double Luminance(int value)
    {
        double Channel(int shift)
        {
            double component = ((value >> shift) & 255) / 255d;
            return component <= .04045 ? component / 12.92 : Math.Pow((component + .055) / 1.055, 2.4);
        }
        return .2126 * Channel(16) + .7152 * Channel(8) + .0722 * Channel(0);
    }

    private static int CaptionColor(M.Brush brush)
    {
        var color = ((M.SolidColorBrush)brush).Color;
        return color.R | color.G << 8 | color.B << 16;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
