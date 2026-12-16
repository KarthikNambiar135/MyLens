using System.Windows;
using System.Windows.Media;
using MyLens.Models;

namespace MyLens.Services;

public sealed record ThemePalette(
    AppTheme Theme,
    string DisplayName,
    string ShortLabel,
    Color BgPitchBlack,
    Color SurfaceGlass,
    Color SurfaceCard,
    Color SurfaceButton,
    Color SurfaceHover,
    Color SurfacePress,
    Color HairlineBorder,
    Color ActiveModeBg,
    Color AccentSolid,
    Color AccentHighlight,
    Color AccentHighlightHover,
    Color AccentInk,
    Color AccentTextHighlight,
    Color PrimaryInk,
    Color WarmInk,
    Color MutedInk,
    Color BannerInfoBg,
    Color BannerGateBg,
    Color BannerErrorBg,
    Color SelectionInner,
    Color FreeformStroke,
    Color FreeformGlow,
    Color CopiedBg,
    Color OcrSelectedFill,
    Color OcrSelectedStroke,
    Color ScrollThumb);

public static class ThemeManager
{
    public static AppTheme CurrentTheme { get; private set; } = AppTheme.OliveBlack;

    public static ThemePalette GetPalette(AppTheme theme) => theme switch
    {
        AppTheme.BlueBlack => new ThemePalette(
            Theme: AppTheme.BlueBlack,
            DisplayName: "Blue & Black",
            ShortLabel: "Blue",
            BgPitchBlack: FromHex("#000000"),
            SurfaceGlass: FromHex("#EE05070B"),
            SurfaceCard: FromHex("#080B10"),
            SurfaceButton: FromHex("#0B0F17"),
            SurfaceHover: FromHex("#111E33"),
            SurfacePress: FromHex("#172B4A"),
            HairlineBorder: FromHex("#1F2D45"),
            ActiveModeBg: FromHex("#10284D"),
            AccentSolid: FromHex("#2563EB"),
            AccentHighlight: FromHex("#2563EB"),
            AccentHighlightHover: FromHex("#3B82F6"),
            AccentInk: FromHex("#FFFFFF"),
            AccentTextHighlight: FromHex("#60A5FA"),
            PrimaryInk: FromHex("#FFFFFF"),
            WarmInk: FromHex("#F1F5F9"),
            MutedInk: FromHex("#93C5FD"),
            BannerInfoBg: FromHex("#09111E"),
            BannerGateBg: FromHex("#111827"),
            BannerErrorBg: FromHex("#1D0B0D"),
            SelectionInner: FromHex("#BB60A5FA"),
            FreeformStroke: FromHex("#60A5FA"),
            FreeformGlow: FromHex("#2563EB"),
            CopiedBg: FromHex("#0B1A33"),
            OcrSelectedFill: Color.FromArgb(105, 37, 99, 235),
            OcrSelectedStroke: Color.FromArgb(235, 96, 165, 250),
            ScrollThumb: FromHex("#1F3557")),

        AppTheme.WhiteBlack => new ThemePalette(
            Theme: AppTheme.WhiteBlack,
            DisplayName: "White & Black",
            ShortLabel: "Mono",
            BgPitchBlack: FromHex("#000000"),
            SurfaceGlass: FromHex("#EE050505"),
            SurfaceCard: FromHex("#0A0A0A"),
            SurfaceButton: FromHex("#0E0E0E"),
            SurfaceHover: FromHex("#1E1E1E"),
            SurfacePress: FromHex("#2C2C2C"),
            HairlineBorder: FromHex("#2E2E2E"),
            ActiveModeBg: FromHex("#242424"),
            AccentSolid: FromHex("#737373"),
            AccentHighlight: FromHex("#FFFFFF"),
            AccentHighlightHover: FromHex("#E5E5E5"),
            AccentInk: FromHex("#000000"),
            AccentTextHighlight: FromHex("#FFFFFF"),
            PrimaryInk: FromHex("#FFFFFF"),
            WarmInk: FromHex("#FFFFFF"),
            MutedInk: FromHex("#A3A3A3"),
            BannerInfoBg: FromHex("#0E0E0E"),
            BannerGateBg: FromHex("#171717"),
            BannerErrorBg: FromHex("#1D0B0D"),
            SelectionInner: FromHex("#BBFFFFFF"),
            FreeformStroke: FromHex("#FFFFFF"),
            FreeformGlow: FromHex("#D4D4D4"),
            CopiedBg: FromHex("#161616"),
            OcrSelectedFill: Color.FromArgb(85, 255, 255, 255),
            OcrSelectedStroke: Color.FromArgb(245, 255, 255, 255),
            ScrollThumb: FromHex("#3A3A3A")),

        _ => new ThemePalette(
            Theme: AppTheme.OliveBlack,
            DisplayName: "Olive & Black (karthiknambiar.in)",
            ShortLabel: "Olive",
            BgPitchBlack: FromHex("#000000"),
            SurfaceGlass: FromHex("#EE060705"),
            SurfaceCard: FromHex("#0C0E09"),
            SurfaceButton: FromHex("#0E100B"),
            SurfaceHover: FromHex("#1D2215"),
            SurfacePress: FromHex("#2A311E"),
            HairlineBorder: FromHex("#262A1D"),
            ActiveModeBg: FromHex("#3D4127"),
            AccentSolid: FromHex("#636B2F"),
            AccentHighlight: FromHex("#D4DE95"),
            AccentHighlightHover: FromHex("#E5EDB3"),
            AccentInk: FromHex("#000000"),
            AccentTextHighlight: FromHex("#D4DE95"),
            PrimaryInk: FromHex("#FFFFFF"),
            WarmInk: FromHex("#F5F5F0"),
            MutedInk: FromHex("#BAC095"),
            BannerInfoBg: FromHex("#0E1109"),
            BannerGateBg: FromHex("#18170C"),
            BannerErrorBg: FromHex("#1D0B0D"),
            SelectionInner: FromHex("#BBD4DE95"),
            FreeformStroke: FromHex("#D4DE95"),
            FreeformGlow: FromHex("#636B2F"),
            CopiedBg: FromHex("#191E11"),
            OcrSelectedFill: Color.FromArgb(110, 99, 107, 47),
            OcrSelectedStroke: Color.FromArgb(230, 212, 222, 149),
            ScrollThumb: FromHex("#2D3223"))
    };

    public static AppTheme NextTheme(AppTheme current) => current switch
    {
        AppTheme.OliveBlack => AppTheme.BlueBlack,
        AppTheme.BlueBlack => AppTheme.WhiteBlack,
        _ => AppTheme.OliveBlack
    };

    public static ThemePalette CurrentPalette => GetPalette(CurrentTheme);

    public static void ApplyTheme(AppTheme theme)
    {
        CurrentTheme = Enum.IsDefined(theme) ? theme : AppTheme.OliveBlack;
        var p = GetPalette(CurrentTheme);

        var res = Application.Current?.Resources;
        if (res is null) return;

        res["BgPitchBlackBrush"] = Frozen(p.BgPitchBlack);
        res["SurfaceGlassBrush"] = Frozen(p.SurfaceGlass);
        res["SurfaceCardBrush"] = Frozen(p.SurfaceCard);
        res["SurfaceButtonBrush"] = Frozen(p.SurfaceButton);
        res["SurfaceHoverBrush"] = Frozen(p.SurfaceHover);
        res["SurfacePressBrush"] = Frozen(p.SurfacePress);
        res["HairlineBorderBrush"] = Frozen(p.HairlineBorder);
        res["ActiveModeBgBrush"] = Frozen(p.ActiveModeBg);
        res["AccentSolidBrush"] = Frozen(p.AccentSolid);
        res["AccentHighlightBrush"] = Frozen(p.AccentHighlight);
        res["AccentHighlightHoverBrush"] = Frozen(p.AccentHighlightHover);
        res["AccentInkBrush"] = Frozen(p.AccentInk);
        res["AccentTextHighlightBrush"] = Frozen(p.AccentTextHighlight);
        res["PrimaryInkBrush"] = Frozen(p.PrimaryInk);
        res["WarmInkBrush"] = Frozen(p.WarmInk);
        res["MutedInkBrush"] = Frozen(p.MutedInk);
        res["BannerInfoBgBrush"] = Frozen(p.BannerInfoBg);
        res["BannerGateBgBrush"] = Frozen(p.BannerGateBg);
        res["BannerErrorBgBrush"] = Frozen(p.BannerErrorBg);
        res["SelectionInnerBrush"] = Frozen(p.SelectionInner);
        res["FreeformStrokeBrush"] = Frozen(p.FreeformStroke);
        res["FreeformGlowColor"] = p.FreeformGlow;
        res["CopiedBgBrush"] = Frozen(p.CopiedBg);
        res["ScrollThumbBrush"] = Frozen(p.ScrollThumb);
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Color FromHex(string hex) => (Color)ColorConverter.ConvertFromString(hex);
}
