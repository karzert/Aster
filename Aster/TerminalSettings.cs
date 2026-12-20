using Microsoft.Terminal.Control;
using Microsoft.Terminal.Core;
using Windows.UI.Text;

namespace Aster;

// Native IControlSettings contract adapted from the MIT XamlToolkit.WinUI.Terminal sample.
internal sealed partial class TerminalSettings : IControlSettings
{
    public static TerminalScheme Scheme => TerminalScheme.All[Options.Scheme];
    readonly TerminalScheme scheme = Scheme;
    public static uint Background => Scheme.Background;
    public static ElementTheme Theme => Scheme.Light ? ElementTheme.Light : ElementTheme.Dark;
    public static string Face => Options.Font == "Cascadia Mono" && !File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "CascadiaMono.ttf")) ? "Consolas" : Options.Font;
    public const int NativeLimit = 32_000;
    public TerminalSettings(int? history = null, bool replay = false)
    {
        FontFace = Face;
        FontSize = Options.FontSize * .8f;
        int capacity = history ?? Options.History;
        HistorySize = replay ? 0 : Math.Min(NativeLimit, capacity);
        if (replay || capacity > NativeLimit)
            ScrollState = ScrollbarState.Hidden;
        DefaultBackground = Rgb(Background);
    }
    static Color Rgb(uint rgb) => new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
    public void GetColorTable(out Color[] table) => table = Array.ConvertAll(scheme.Palette, Rgb);
    public Color CursorColor => Rgb(scheme.Cursor);
    public Color DefaultForeground => Rgb(scheme.Foreground);
    public Color DefaultBackground
    {
        get;
    }
    public Color SelectionBackground => Rgb(scheme.Selection);
    public AdjustTextMode AdjustIndistinguishableColors { get; set; } = AdjustTextMode.Automatic;

    public uint CursorHeight { get; set; } = 25;

    public CursorStyle CursorShape { get; set; } = CursorStyle.Bar;

    public bool IntenseIsBold { get; set; } = false;

    public bool IntenseIsBright { get; set; } = true;

    // ==================== IControlAppearance ====================

    public string BackgroundImage { get; set; } = string.Empty;

    public HorizontalAlignment BackgroundImageHorizontalAlignment { get; set; } = HorizontalAlignment.Center;

    public float BackgroundImageOpacity { get; set; } = 1.0f;

    public Stretch BackgroundImageStretchMode { get; set; } = Stretch.UniformToFill;

    public VerticalAlignment BackgroundImageVerticalAlignment { get; set; } = VerticalAlignment.Center;

    public float Opacity { get; set; } = 1.0f;

    public string PixelShaderImagePath { get; set; } = string.Empty;

    public string PixelShaderPath { get; set; } = string.Empty;

    public bool RetroTerminalEffect { get; set; } = false;

    public bool UseAcrylic { get; set; } = false;

    // ==================== ICoreSettings ====================

    public bool AllowKittyKeyboardMode { get; set; } = true;

    public bool AllowVtChecksumReport { get; set; } = false;

    public bool AllowVtClipboardWrite { get; set; } = false;

    public bool AltGrAliasing { get; set; } = true;

    public string AnswerbackMessage { get; set; } = string.Empty;

    public bool AutoMarkPrompts { get; set; } = false;

    public bool DetectURLs { get; set; } = true;

    public bool ForceVTInput { get; set; } = false;

    public int HistorySize { get; set; }

    public int InitialCols { get; set; } = 80;

    public int InitialRows { get; set; } = 30;

    public bool RainbowSuggestions { get; set; } = true;

    public bool SnapOnInput { get; set; } = true;

    public Color? StartingTabColor { get; set; } = null;

    public string StartingTitle { get; set; } = string.Empty;

    public bool SuppressApplicationTitle { get; set; } = false;

    public Color? TabColor { get; set; } = null;

    public bool TrimBlockSelection { get; set; } = true;

    public string WordDelimiters { get; set; } = " ./\\()\"'-:,.;<>~!@#$%^&*|+=[]{}~?│";

    // ==================== IControlSettings ====================

    public AmbiguousWidth AmbiguousWidth { get; set; } = AmbiguousWidth.Narrow;

    public TextAntialiasingMode AntialiasingMode { get; set; } = TextAntialiasingMode.Grayscale;

    public string CellHeight { get; set; } = string.Empty;

    public string CellWidth { get; set; } = string.Empty;

    public string Commandline { get; set; } = string.Empty;

    public CopyFormat CopyFormatting { get; set; } = CopyFormat.None;

    public bool CopyOnSelect { get; set; } = false;

    public DefaultInputScope DefaultInputScope { get; set; } = DefaultInputScope.Default;

    public bool DisablePartialInvalidation { get; set; } = false;

    public string DragDropDelimiter { get; set; } = " ";

    public bool EnableBuiltinGlyphs { get; set; } = true;

    public bool EnableColorGlyphs { get; set; } = true;

    public bool EnableUnfocusedAcrylic { get; set; } = false;

    public bool FocusFollowMouse { get; set; } = false;

    public IDictionary<string, float> FontAxes { get; set; } = new Dictionary<string, float>();

    public string FontFace { get; set; } = "Cascadia Mono";

    public IDictionary<string, float> FontFeatures { get; set; } = new Dictionary<string, float>();

    public float FontSize { get; set; } = 12.0f;

    public FontWeight FontWeight { get; set; } = new FontWeight { Weight = 400 };

    public GraphicsAPI GraphicsAPI { get; set; } = GraphicsAPI.Automatic;

    public string Padding { get; set; } = "10, 9, 10, 8";

    public PathTranslationStyle PathTranslationStyle { get; set; } = PathTranslationStyle.None;

    public bool RepositionCursorWithMouse { get; set; } = false;

    public bool RightClickContextMenu { get; set; } = false;

    public ScrollbarState ScrollState { get; set; } = ScrollbarState.Visible;

    public bool ScrollToChangeOpacity { get; set; } = false;

    public bool ScrollToZoom { get; set; } = true;

    public Guid SessionId { get; set; } = Guid.NewGuid();

    public bool ShowMarks { get; set; } = false;

    public bool SoftwareRendering { get; set; } = false;

    public string StartingDirectory { get; set; } = string.Empty;

    public TextMeasurement TextMeasurement { get; set; } = TextMeasurement.Graphemes;

    public bool UseBackgroundImageForWindow { get; set; } = false;
}
