global using Microsoft.UI.Xaml;
global using Microsoft.UI.Xaml.Controls;
global using Microsoft.UI.Xaml.Media;
global using Microsoft.UI.Xaml.Input;
global using static Aster.Ui;
global using static Aster.App;
using Microsoft.UI.Windowing;

namespace Aster;

public partial class App : Application
{
    internal static readonly ProfileStore Store = new(
#if DESKTOP_CHECKS
        Path.Combine(AppContext.BaseDirectory,File.Exists(Path.Combine(AppContext.BaseDirectory,"bench.flag"))?"bench-"+Environment.ProcessId:"sandbox")
#else
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aster")
#endif
        );
    internal static Profiles Data => Store.Data;
    internal static Preferences Options => Data.Settings;
    internal static MainWindow Main = null!;
    internal static readonly List<Window> Windows = [];
#if DESKTOP_CHECKS
    static readonly Mutex Instance = new(false, @"Local\Aster.DesktopChecks");
#else
    static readonly Mutex Instance = new(false, @"Local\Aster.Single");
#endif
    internal static bool Ready;
    public App() => InitializeComponent();

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
#if DESKTOP_CHECKS
        UnhandledException+=(_,e)=>MainWindow.Log(e.Exception.ToString());
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>MainWindow.Log(e.ExceptionObject.ToString()!);
#endif
        Main = new MainWindow();
        Main.Activate();
        bool owns;
        try
        {
            owns = Instance.WaitOne(0);
        }
        catch (AbandonedMutexException) { owns = true; }
        if (!owns)
        {
            await Alert(Main, "应用已打开", "请切换到已运行的 Aster 窗口。");
            Exit();
            return;
        }
        try
        {
            Directory.CreateDirectory(Store.Folder);
            if (File.Exists(Store.FileName))
                Store.Data = await ProfileStore.ReadAsync(Store.FileName);
        }
        catch (Exception ex)
        {
            if (!await Confirm(Main, "无法读取配置", $"{ex.Message}\n\n保留原文件并重新开始？也可退出后手动修复文件。\n{Store.FileName}", "保留副本并重建"))
            {
                Exit();
                return;
            }
            try
            {
                File.Move(Store.FileName, Store.FileName + "." + DateTime.Now.ToString("yyyyMMddHHmmss") + ".invalid");
            }
            catch (Exception e) { await Alert(Main, "无法保留原文件", e.Message); Exit(); return; }
        }
        Ready = true;
        Main.Start();
#if DESKTOP_CHECKS
        Main.CheckDesktop();
#endif
    }

    internal static async Task Save()
    {
        if (!Ready)
            return;
        try
        {
            await Store.SaveAsync();
        }
        catch (Exception e) { await Alert(Main, "配置未能保存", e.Message); }
    }

    internal static void Register(Window window, string id, int width, int height, int minWidth, int minHeight)
    {
        Windows.Add(window);
        window.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(window)) / 96d;
        var area = DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        if (Data.Sizes.TryGetValue(id, out var size))
            (width, height) = (size.Width, size.Height);
        var w = Math.Clamp((int)(width * scale), Math.Min(area.Width, (int)(scale * minWidth)), area.Width);
        var h = Math.Clamp((int)(height * scale), Math.Min(area.Height, (int)(scale * minHeight)), area.Height);
        window.AppWindow.MoveAndResize(new(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h));
        if (window.AppWindow.Presenter is OverlappedPresenter p)
        {
            p.PreferredMinimumWidth = Math.Min(area.Width, (int)(scale * minWidth));
            p.PreferredMinimumHeight = Math.Min(area.Height, (int)(scale * minHeight));
        }
        window.AppWindow.Changed += (_, e) =>
        {
            if (!e.DidSizeChange || window.AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored })
                return;
            var factor = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(window)) / 96d;
            Data.Sizes[id] = new((int)(window.AppWindow.Size.Width / factor), (int)(window.AppWindow.Size.Height / factor));
        };
        var root = (FrameworkElement)window.Content;
        void ThemeChanged(FrameworkElement sender, object args) => Caption(window);
        root.ActualThemeChanged += ThemeChanged;
        window.Closed += (_, _) =>
        {
            root.ActualThemeChanged -= ThemeChanged;
            Windows.Remove(window);
        };
        Apply(window);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetDpiForWindow(nint hwnd);

    static void Caption(Window window)
    {
        if (!Windows.Contains(window) || window.Content is not FrameworkElement root || window.AppWindow?.TitleBar is not { } bar)
            return;
        var dark = root.ActualTheme == ElementTheme.Dark;
        if (window is MainWindow main) main.ApplyTabAcrylic();
        bar.ButtonForegroundColor = dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        if (window == Main)
            bar.ButtonBackgroundColor = bar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        else
        {
            bar.BackgroundColor = bar.ButtonBackgroundColor = dark ? Ink(0x252525).Color : Ink(0xF3F3F3).Color;
            bar.ForegroundColor = bar.ButtonForegroundColor;
        }
        bar.PreferredTheme = dark ? TitleBarTheme.Dark : TitleBarTheme.Light;
    }

    internal static void Apply(Window window)
    {
        var root = (Grid)window.Content;
        root.RequestedTheme = Options.Theme switch
        {
            1 => ElementTheme.Dark,
            2 => ElementTheme.Light,
            _ => ElementTheme.Default
        };
        try
        {
            if (window is MainWindow main && main.UseTabAcrylic(Options.Material == 0))
            {
                root.Style = null;
                Caption(window);
                return;
            }
            SystemBackdrop? backdrop = Options.Material switch
            {
                0 => window.SystemBackdrop as DesktopAcrylicBackdrop ?? new DesktopAcrylicBackdrop(),
                1 or 2 => window.SystemBackdrop as MicaBackdrop ?? new MicaBackdrop(),
                _ => null
            };
            if (backdrop is MicaBackdrop mica)
                mica.Kind = Options.Material == 1 ? Microsoft.UI.Composition.SystemBackdrops.MicaKind.Base : Microsoft.UI.Composition.SystemBackdrops.MicaKind.BaseAlt;
            if (window.SystemBackdrop != backdrop)
                window.SystemBackdrop = backdrop;
        }
        catch (System.Runtime.InteropServices.COMException) { window.SystemBackdrop = null; }
        root.Style = window.SystemBackdrop == null ? ThemeStyle("Surface") : null;
        Caption(window);
    }

    internal static void Refresh()
    {
        foreach (var w in Windows.ToArray())
            Apply(w);
        Main.Refresh();
        _ = Save();
    }
}
