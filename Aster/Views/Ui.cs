using Microsoft.UI.Xaml.Automation;
using System.Runtime.CompilerServices;
using Windows.Storage.Pickers;

namespace Aster;

internal static class Ui
{
    public static Style ThemeStyle(string key) => (Style)Application.Current.Resources[key];
    public static Brush Brush(string key) => (Brush)Application.Current.Resources[key];
    public static SolidColorBrush Ink(uint rgb) => new(Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
    public static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
    public static TextBlock Text(string text, double size = 14, bool subtle = false) => new()
    {
        Text = text,
        FontSize = size,
        Opacity = subtle ? .7 : 1,
        TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center
    };
    public static TextBlock Heading(string text, double size = 20)
    {
        var title = Text(text, size);
        title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        return title;
    }
    public static FontIcon Icon(string glyph, double size = 16) => new() { Glyph = glyph, FontSize = size };
    public static StackPanel Stack(params UIElement[] children)
    {
        var panel = new StackPanel { Spacing = 12 };
        foreach (var child in children)
            panel.Children.Add(child);
        return panel;
    }
    public static StackPanel Row(params UIElement[] children)
    {
        var panel = Stack(children);
        panel.Orientation = Orientation.Horizontal;
        panel.Spacing = 8;
        return panel;
    }
    public static Grid Pair(UIElement left, UIElement right, double width = 0)
    {
        var grid = new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions ={
            new ColumnDefinition(), new ColumnDefinition{ Width=width==0 ? GridLength.Auto : new GridLength(width) }}
        };
        grid.Children.Add(left);
        Grid.SetColumn((FrameworkElement)right, 1);
        grid.Children.Add(right);
        return grid;
    }
    public static StackPanel Section(string title, string glyph, UIElement content)
    {
        var box = new Grid { Style = ThemeStyle("SettingRow"), Padding = new(16, 12, 16, 14), CornerRadius = new(8) };
        box.Children.Add(content);
        var panel = Stack(Row(Icon(glyph, 15), Heading(title, 14)), box);
        panel.Spacing = 8;
        return panel;
    }

    public static void Tip(FrameworkElement item, string name)
    {
        ToolTipService.SetToolTip(item, name);
        AutomationProperties.SetName(item, name);
    }
    public static Button Btn(string title, Action click, string? glyph = null, bool accent = false)
    {
        var b = new Button { Content = glyph == null ? title : Row(Icon(glyph, 15), Text(title)) };
        if (glyph != null) AutomationProperties.SetName(b, title);
        if (accent)
            b.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        b.Click += (_, _) => click();
        return b;
    }
    public static Button Tool(string title, string glyph, Action? click, double size = 15)
    {
        var b = new Button();
        if (click != null)
            b.Click += (_, _) => click();
        b.Style = (Style)Application.Current.Resources["SubtleButtonStyle"];
        b.Content = Icon(glyph, size);
        b.Width = 34;
        b.Height = 32;
        b.Padding = new(0);
        Tip(b, title);
        return b;
    }
    public static MenuFlyoutItem Item(string title, Action click, string? icon = null, string hint = "")
    {
        var item = new MenuFlyoutItem { Text = title, KeyboardAcceleratorTextOverride = hint };
        if (icon != null)
            item.Icon = Icon(icon);
        item.Click += (_, _) => click();
        return item;
    }
    public static ComboBox Choice(string label, params string[] values)
    {
        var combo = new ComboBox { Header = label, HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var v in values)
            combo.Items.Add(v);
        combo.SelectedIndex = 0;
        return combo;
    }
    public static NumberBox Number(string label, int initial, int min = 1, int max = 65535) => new()
    {
        Header = label,
        Value = initial,
        Minimum = min,
        Maximum = max,
        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact
    };
    public static int Int(NumberBox box)
    {
        var number = box.Value;
        if (!double.IsFinite(number) || number != Math.Truncate(number) || number < box.Minimum || number > box.Maximum)
            throw new InvalidDataException($"请为{box.Header ?? "此项"}输入 {box.Minimum} 到 {box.Maximum} 之间的整数。");
        return (int)number;
    }

    static readonly ConditionalWeakTable<Window, SemaphoreSlim> Dialogs = new();
    public static async Task<bool> Ask(Window owner, string title, object content, string ok, string cancel = "取消", CancellationToken ct = default)
    {
        var gate = Dialogs.GetValue(owner, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (owner.Content is not FrameworkElement root)
                return false;
            if (root.XamlRoot == null)
            {
                await Task.Yield();
                if (root.XamlRoot == null)
                    return false;
            }
            var dlg = new ContentDialog
            {
                XamlRoot = root.XamlRoot,
                Title = title,
                Content = content,
                RequestedTheme = root.RequestedTheme,
                PrimaryButtonText = ok,
                CloseButtonText = cancel,
                DefaultButton = ok is "确定" or "连接" or "继续" ? ContentDialogButton.Primary : ContentDialogButton.Close
            };
            using var cancelDialog = ct.Register(() => owner.DispatcherQueue.TryEnqueue(() => dlg.Hide()));
            return await dlg.ShowAsync() == ContentDialogResult.Primary;
        }
        finally { gate.Release(); }
    }
    public static Task<bool> Confirm(Window w, string title, string text, string ok) => Ask(w, title, Text(text), ok);
    public static Task<bool> Alert(Window w, string title, string message) => Ask(w, title, Text(message), "", "关闭");
    public static async Task<string?> Input(Window w, string title, string value = "", string label = "名称")
    {
        var box = new TextBox { Header = label, Text = value, MaxLength = 256 };
        box.Loaded += (_, _) => { box.Focus(FocusState.Programmatic); box.SelectAll(); };
        return await Ask(w, title, box, "确定") && !string.IsNullOrWhiteSpace(box.Text) ? box.Text.Trim() : null;
    }

    public static async Task<string?> Pick(Window w, string? saveName = null, string extension = "*")
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(w);
        if (saveName == null)
        {
            var open = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(open, hwnd);
            open.FileTypeFilter.Add(extension);
            return (await open.PickSingleFileAsync())?.Path;
        }
        var save = new FileSavePicker { SuggestedFileName = saveName };
        WinRT.Interop.InitializeWithWindow.Initialize(save, hwnd);
        save.FileTypeChoices.Add("文件", [extension]);
        return (await save.PickSaveFileAsync())?.Path;
    }

    public static async Task Guard(Window owner, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { await Alert(owner, "操作未完成", e.GetBaseException().Message); }
    }
}
