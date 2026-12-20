using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.Terminal.Control;
using Microsoft.Terminal.TerminalConnection;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.Graphics;
using Windows.UI.Core;

namespace Aster;

public sealed partial class MainWindow : Window
{
    internal readonly SshService Ssh;
    internal readonly List<HostProfile> Local = [];
    readonly List<Tab> tabs = [];
    Tab? active;
    Tab? lastSession;
    Pane? current => active?.Selected;
    bool closing, approved;
    internal bool Exiting => approved;
    readonly AppKeyBindings bindings = new();
    readonly Dictionary<Shell, string> executables = [];

    sealed class Tab
    {
        public readonly Grid Page = new();
        public PaneLayout Tree = new(0);
        public readonly Grid Header = new() { CornerRadius = new(6, 6, 0, 0), Width = 200 };
        public readonly FontIcon Icon = Ui.Icon("\uE756", 16);
        public readonly TextBlock Title = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        public List<Pane> Panes = [];
        public bool Vertical = true;
        public bool StartOnSelect;
        public string? Custom;
        public Pane? Selected;
        public SettingsPage? Settings;
    }

    sealed class Pane(HostProfile host)
    {
        public HostProfile Host = host;
        public bool Saved;
        public Grid View = new() { Background = Ink(TerminalSettings.Background), RequestedTheme = TerminalSettings.Theme };
        public ITerminalConnection? Connection;
        public TermControl? Terminal;
        public HistoryViewport? History;
        public int Capacity;
        public bool Live => Connection?.State is ConnectionState.Connected or ConnectionState.Connecting or ConnectionState.NotConnected;
        public readonly Border FocusMark = new() { IsHitTestVisible = false, BorderThickness = new(1), Opacity = .52 };
        public Action? Unsubscribe;
        public void Release()
        {
            Unsubscribe?.Invoke();
            Unsubscribe = null;
            History?.Dispose();
            History = null;
            var terminal = Terminal;
            Terminal = null;
            (Connection as SshConnection)?.Close();
            Connection = null;
            terminal?.Close();
            View.Children.Clear();
        }
    }

    internal void CaptionTint(bool dark)
    {
        var tint = Ink(dark ? 0x111111u : 0xFFFFFFu);
        tint.Opacity = Options.Material == 0 ? .32 : .08;
        CaptionArea.Background = tint;
    }

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(CaptionArea);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        Ssh = new(Store,
            (host, fp, ct) => OnUi(() => Ask(this, "首次连接到此主机", Stack(Text(host.Address), new TextBlock { Text = fp, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap },
                Text("请通过可信渠道核对指纹。信任后将保存此密钥。", 13, true)), "信任并连接", "取消", ct)),
            (host, retry, ct) => OnUi(() => PromptSecret(host, retry, ct)),
            (host, challenge, ct) => OnUi(async () =>
            {
                var panel = Stack(Heading(host.Address, 15), Text("以下提示来自远程主机", 12, true),
                    Text(challenge.Name), Text(challenge.Instructions));
                var inputs = new List<Control>();
                foreach (var (label, echo) in challenge.Prompts)
                {
                    Control input = echo ? new TextBox { Header = label } : new PasswordBox { Header = label };
                    panel.Children.Add(input);
                    inputs.Add(input);
                }
                if (!await Ask(this, "SSH 交互认证", new ScrollViewer { Content = panel, MaxHeight = 400 }, "继续", "取消", ct))
                    throw new OperationCanceledException("已取消认证。");
                return inputs.Select(i => i is PasswordBox p ? p.Password : ((TextBox)i).Text).ToArray();
            }), PasswordSaved);
        Add.Click += (_, _) => Quick();
        More.Click += (_, _) => Menu();
        Root.SizeChanged += (_, _) => ArrangeTabs();
        Controls.SizeChanged += (_, _) => HitTest();
        Root.Loaded += (_, _) => { Root.XamlRoot.Changed += (_, _) => ArrangeTabs(); ArrangeTabs(); };
        Strip.PointerWheelChanged += (_, e) =>
        {
            if (Strip.ScrollableWidth <= 0)
                return;
            Strip.ChangeView(Strip.HorizontalOffset - e.GetCurrentPoint(Strip).Properties.MouseWheelDelta, null, null, true);
            e.Handled = true;
        };
        Root.KeyDown += (_, e) =>
        {
            var mods = VirtualKeyModifiers.None;
            if (Down(VirtualKey.Control))
                mods |= VirtualKeyModifiers.Control;
            if (Down(VirtualKey.Shift))
                mods |= VirtualKeyModifiers.Shift;
            if (Down(VirtualKey.Menu))
                mods |= VirtualKeyModifiers.Menu;
            if (Shortcut(e.Key, mods))
                e.Handled = true;
        };
        AppWindow.Closing += Closing;
    }

    async Task<(string Secret, bool Remember)> PromptSecret(HostProfile host, bool retry, CancellationToken token)
    {
        if (retry && !Data.Hosts.Contains(host))
            throw new OperationCanceledException("主机配置已更改，请重新连接。");
        var password = new PasswordBox { Header = host.AuthType == Auth.Password ? "密码" : "私钥口令（未加密可留空）" };
        password.Loaded += (_, _) => password.Focus(FocusState.Programmatic);
        var panel = Stack(Text(host.Address));
        if (retry)
            panel.Children.Add(Text("已保存的密码未通过验证，请重新输入。", 13, true));
        panel.Children.Add(password);
        CheckBox? remember = null;
        if (host.AuthType == Auth.Password && Data.Hosts.Contains(host))
        {
            remember = new CheckBox { Content = retry ? "更新已保存的密码" : "保存密码", IsChecked = retry, Margin = new(0, -6, 0, 0) };
            Tip(remember, retry ? "登录成功后替换原密码。取消勾选仅用于本次连接。" : "登录成功后，在当前 Windows 账户下加密保存");
            panel.Children.Add(remember);
        }
        try
        {
            if (!await Ask(this, host.Name, panel, "连接", "取消", token))
                throw new OperationCanceledException("已取消认证。");
            if (retry && !Data.Hosts.Contains(host))
                throw new OperationCanceledException("主机配置已更改，请重新连接。");
            return (password.Password, remember?.IsChecked == true);
        }
        finally { password.Password = ""; }
    }

    void PasswordSaved(HostProfile previous, HostProfile? saved)
    {
        if (saved == null)
        {
            _ = Alert(this, "密码未保存", $"已连接到 {previous.Name}。请在连接管理中检查主机配置并重新保存密码。");
            return;
        }
        foreach (var pane in tabs.SelectMany(t => t.Panes))
            if (pane.Host == previous) pane.Host = saved;
        foreach (var editor in App.Windows.OfType<ConnectionManager>())
            editor.PasswordSaved(previous, saved);
    }

    static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);
    Task<T> OnUi<T>(Func<Task<T>> action)
    {
        var source = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                source.TrySetResult(await action());
            }
            catch (Exception ex) { source.TrySetException(ex); }
        }))
            source.TrySetCanceled();
        return source.Task;
    }

    internal void Start()
    {
        Register(this, "Main", 1184, 680, 520, 350);
        void AddLocal(Shell shell, string title, string exe)
        {
            if (!File.Exists(exe))
                return;
            executables[shell] = exe;
            Local.Add(new()
            {
                Name = title,
                Shell = shell,
                Id = new Guid((int)shell, 0, 0, new byte[8])
            });
        }
        var pwsh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"PowerShell\7\pwsh.exe");
        if (!File.Exists(pwsh))
            pwsh = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\pwsh.exe");
        AddLocal(Shell.PowerShell, "PowerShell", pwsh);
        AddLocal(Shell.WindowsPowerShell, "Windows PowerShell", Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"));
        AddLocal(Shell.Cmd, "命令提示符", Path.Combine(Environment.SystemDirectory, "cmd.exe"));
        Refresh();
        RestoreLayout();
    }

    internal void RestoreLayout(bool activateLast = true)
    {
        if (!Options.Restore) return;

        Tab? previous = null;
        for (int i = 0; i < Data.Workspace.Count; i++)
        {
            var layout = Data.Workspace[i];
            var hosts = layout.Hosts.Select(Resolve).ToList();
            var tree = layout.Tree;
            var focus = layout.Focus;
            for (int j = hosts.Count - 1; j >= 0; j--)
            {
                if (hosts[j] != null) continue;
                hosts.RemoveAt(j);
                tree = tree?.Remove(j);
                if (j < focus) focus--;
            }
            if (hosts.Count == 0) continue;

            var tab = CreateTab(layout.Title);
            tab.StartOnSelect = true;
            tab.Vertical = layout.Vertical;
            foreach (var host in hosts)
                AddPane(tab, host!, false);
            if (tree != null) tab.Tree = tree;
            tab.Selected = tab.Panes[Math.Clamp(focus, 0, tab.Panes.Count - 1)];
            UpdateTab(tab);
            if (i == Data.ActiveTab) previous = tab;
        }

        // Never substitute a different server for a missing active tab.
        if (activateLast && previous != null) Select(previous);
    }

    HostProfile? Resolve(Guid id) => Data.Hosts.Concat(Local).FirstOrDefault(h => h.Id == id);
    internal void Refresh()
    {
        ArrangeTabs();
        Body.Background = Ink(TerminalSettings.Background);
        Tip(Add, "快速连接   " + Hint("快速连接"));
        foreach (var tab in tabs)
        {
            foreach (var p in tab.Panes)
            {
                p.View.Background = Ink(TerminalSettings.Background);
                p.View.RequestedTheme = TerminalSettings.Theme;
                if (tab.StartOnSelect && Resolve(p.Host.Id) is { } saved)
                    p.Host = saved;
                if (p.Terminal is { } terminal)
                {
                    // A tab press moves focus before the click hides the previous terminal.
                    var settings = new TerminalSettings(p.Capacity);
                    terminal.UpdateControlSettings(settings, settings);
                    p.History?.Refresh();
                }
            }
            UpdateTab(tab);
        }
        if (active == null)
            HomeSearch();
    }

    void ArrangeTabs()
    {
        if (Root.XamlRoot == null)
            return;
        // Reserve the caption buttons, new-tab controls and a small draggable area.
        var inset = AppWindow.TitleBar.RightInset / Root.XamlRoot.RasterizationScale;
        var available = Math.Max(100, Root.ActualWidth - Math.Max(140, inset) - 116);
        Strip.MaxWidth = available;
        foreach (var tab in tabs)
            tab.Header.Width = Math.Clamp(Math.Floor((available + Tabs.Spacing) / tabs.Count - Tabs.Spacing), 100, 200);
        HitTest();
    }
    void HitTest()
    {
        if (Root.XamlRoot == null || Controls.ActualWidth == 0)
            return;
        var dpi = Root.XamlRoot.RasterizationScale;
        var offset = Controls.TransformToVisual(Root).TransformPoint(new(0, 0));
        InputNonClientPointerSource.GetForWindowId(AppWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough,
            [new RectInt32((int)(offset.X * dpi), (int)(offset.Y * dpi),
                (int)Math.Ceiling(Controls.ActualWidth * dpi), (int)Math.Ceiling(Controls.ActualHeight * dpi))]);
    }

    Tab? dragged;
    Tab CreateTab(string? title = null)
    {
        var tab = new Tab { Custom = title };
        var open = Btn("", () => Select(tab));
        open.Style = (Style)Application.Current.Resources["SubtleButtonStyle"];
        open.MinHeight = 0;
        open.Padding = new(9, 0, 32, 0);
        open.HorizontalAlignment = HorizontalAlignment.Stretch;
        open.VerticalAlignment = VerticalAlignment.Stretch;
        open.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        open.CornerRadius = tab.Header.CornerRadius;
        var content = new Grid { ColumnSpacing = 8, ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() } };
        content.Children.Add(tab.Icon);
        Grid.SetColumn(tab.Title, 1);
        content.Children.Add(tab.Title);
        open.Content = content;
        var close = Tool("关闭标签", "\uE711", () => _ = CloseTabs([tab]), 11);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Width = 28;
        close.MinHeight = 0;
        close.Height = 28;
        close.Margin = new(0, 0, 4, 0);
        tab.Header.Children.Add(open);
        tab.Header.Children.Add(close);
        tab.Header.RightTapped += (_, e) =>
        {
            if (!tab.StartOnSelect) Select(tab, reconnect: false);
            TabMenu(tab, e.GetPosition(tab.Header));
            e.Handled = true;
        };
        open.CanDrag = true;
        open.DragStarting += (_, e) => { dragged = tab; e.Data.SetData("Aster.Tab", "move"); e.AllowedOperations = DataPackageOperation.Move; };
        open.DropCompleted += (_, _) => dragged = null;
        tab.Header.AllowDrop = true;
        tab.Header.DragOver += (_, e) => { if (dragged != null) e.AcceptedOperation = DataPackageOperation.Move; };
        tab.Header.Drop += (_, e) =>
        {
            if (dragged == null || dragged == tab)
                return;
            int index = tabs.IndexOf(tab);
            tabs.Remove(dragged);
            tabs.Insert(index, dragged);
            Tabs.Children.Remove(dragged.Header);
            Tabs.Children.Insert(index, dragged.Header);
            dragged = null;
            Remember();
        };
        tabs.Add(tab);
        Tabs.Children.Add(tab.Header);
        tab.Page.Visibility = Visibility.Collapsed;
        Body.Children.Add(tab.Page);
        ArrangeTabs();
        return tab;
    }

    static string Glyph(HostProfile h) => h.Shell switch { Shell.Cmd => "\uE756", Shell.Ssh => "\uE968", _ => "\uE756" };
    void UpdateTab(Tab tab)
    {
        bool selected = tab == active;
        tab.Title.FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        if (tab.Settings != null)
        {
            tab.Title.Text = "设置";
            tab.Icon.Glyph = "\uE713";
            tab.Header.Style = selected ? ThemeStyle("Surface") : null;
            Tip((Button)tab.Header.Children[0], "设置   " + Hint("设置"));
            if (selected) Title = "设置 — Aster";
            return;
        }
        if (tab.Selected is not { } p) return;
        var state = p.Connection?.State;
        var status = state switch
        {
            ConnectionState.Connected => "已连接",
            ConnectionState.Closed => "已退出",
            ConnectionState.Failed => CanResume(p) ? "已断线，切回时自动重连" : "连接失败",
            null => tab.StartOnSelect ? "切换到此标签时连接" : "未连接",
            _ => "正在连接"
        };
        tab.Title.Text = tab.Custom ?? p.Host.Name;
        tab.Icon.Glyph = state switch
        {
            ConnectionState.Failed => "\uE7BA",
            ConnectionState.Connecting => "\uE916",
            ConnectionState.Closed or null => "\uE768",
            _ => Glyph(p.Host)
        };
        var scheme = TerminalSettings.Scheme;
        tab.Icon.Foreground = state == ConnectionState.Failed ? Ink(selected && scheme.Light ? 0xB52030u : 0xF7A189u)
            : selected && scheme.Light ? Ink(scheme.Palette[14])
            : tab != active ? Ink(Root.ActualTheme == ElementTheme.Dark ? 0xEEEEEEu : 0x303030u)
            : p.Host.Shell switch { Shell.Ssh => Ink(0x7EDBC4), Shell.Cmd => Ink(0xCCCCCC), _ => Ink(0x90C8FF) };
        tab.Header.Background = tab == active ? Ink(TerminalSettings.Background) : null;
        tab.Header.RequestedTheme = selected ? TerminalSettings.Theme : ElementTheme.Default;
        Tip((Button)tab.Header.Children[0], $"{p.Host.Name} · {status}\n{(p.Host.Local ? p.Host.Name : p.Host.Address)}");
        foreach (var pane in tab.Panes)
            pane.FocusMark.BorderBrush = tab.Panes.Count > 1 && pane == p ? Brush("AccentFillColorDefaultBrush") : null;
        if (tab == active)
            Title = tab.Title.Text + " — Aster";
    }

    bool CanResume(Pane pane)
    {
        if (pane.Connection is not SshConnection { CanReconnect: true }) return false;
        // Never silently connect to a modified or removed saved profile.
        return !pane.Saved || Resolve(pane.Host.Id) == pane.Host;
    }

    void Select(Tab tab, bool reconnect = true)
    {
        bool switching = active != tab;
        if (active != null && active != tab)
        {
            active.Page.Visibility = Visibility.Collapsed;
            var old = active;
            active = null;
            UpdateTab(old);
        }
        active = tab;
        if (tab.Settings == null) lastSession = tab;
        Home.Visibility = Visibility.Collapsed;
        if (tab.StartOnSelect)
        {
            tab.StartOnSelect = false;
            LayoutPanes(tab);
            foreach (var pane in tab.Panes)
                Connect(tab, pane, restoring: true);
        }
        else if (switching && reconnect)
        {
            foreach (var pane in tab.Panes)
            {
                if (pane.Connection is not SshConnection ssh || !CanResume(pane)) continue;
                var notice = pane.View.Children.OfType<InfoBar>().FirstOrDefault();
                if (notice != null) pane.View.Children.Remove(notice);
                pane.Terminal!.HardResetWithoutErase();
                ssh.Reconnect(pane.Host);
            }
        }
        tab.Page.Visibility = Visibility.Visible;
        UpdateTab(tab);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (active != tab)
                return;
            tab.Header.StartBringIntoView();
            if (tab.Settings != null) tab.Settings.FocusNavigation();
            else tab.Selected?.Terminal?.Focus(FocusState.Programmatic);
        });
    }

    internal void Open(HostProfile host, string? secret = null)
    {
        Activate();
        var tab = CreateTab();
        AddPane(tab, host, true, secret);
        Select(tab);
        Remember();
    }

    void AddPane(Tab tab, HostProfile host, bool start, string? secret = null)
    {
        if (tab.Panes.Count >= 16)
        {
            _ = Alert(this, "无法拆分", "单个标签最多 16 个窗格。");
            return;
        }
        var p = new Pane(host);
        if (tab.Panes.Count > 0)
            tab.Tree = tab.Tree.Split(tab.Panes.IndexOf(tab.Selected!), tab.Panes.Count, tab.Vertical);
        tab.Panes.Add(p);
        tab.Selected = p;
        p.View.GotFocus += (_, _) => { if (tab.Selected != p) { tab.Selected = p; UpdateTab(tab); } };
        if (start)
        {
            LayoutPanes(tab);
            Connect(tab, p, secret);
        }
    }

    void LayoutPanes(Tab tab)
    {
        foreach (var pane in tab.Panes)
            (pane.View.Parent as Grid)?.Children.Remove(pane.View);
        tab.Page.Children.Clear();
        tab.Page.Children.Add(Render(tab.Tree));

        Grid Render(PaneLayout node)
        {
            if (node.Index >= 0)
                return tab.Panes[node.Index].View;

            var split = new Grid();
            var a = Render(node.First!);
            var b = Render(node.Second!);
            var vertical = node.Vertical;
            if (vertical)
            {
                split.ColumnDefinitions.Add(new());
                split.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                split.ColumnDefinitions.Add(new());
                Grid.SetColumn(b, 2);
            }
            else
            {
                split.RowDefinitions.Add(new());
                split.RowDefinitions.Add(new() { Height = GridLength.Auto });
                split.RowDefinitions.Add(new());
                Grid.SetRow(b, 2);
            }
            void Resize(double delta)
            {
                var span = Math.Max(1, (vertical ? split.ActualWidth : split.ActualHeight) - 6);
                var limit = delta == 0 ? .05 : Math.Clamp((vertical ? 120 : 72) / span, .05, .5);
                node.Ratio = Math.Clamp(node.Ratio + delta / span, limit, 1 - limit);
                var left = new GridLength(node.Ratio, GridUnitType.Star);
                var right = new GridLength(1 - node.Ratio, GridUnitType.Star);
                if (vertical)
                {
                    split.ColumnDefinitions[0].Width = left;
                    split.ColumnDefinitions[2].Width = right;
                }
                else
                {
                    split.RowDefinitions[0].Height = left;
                    split.RowDefinitions[2].Height = right;
                }
            }
            var grip = new ResizeGrip(vertical, Resize, Remember);
            if (vertical) Grid.SetColumn(grip, 1); else Grid.SetRow(grip, 1);
            split.Children.Add(a);
            split.Children.Add(grip);
            split.Children.Add(b);
            Resize(0);
            return split;
        }
    }

    void Connect(Tab tab, Pane p, string? secret = null, bool restoring = false)
    {
        p.Release();
        if (!restoring) tab.Selected = p;
        var saved = Resolve(p.Host.Id);
        if (restoring && saved == null)
        {
            p.View.Children.Add(new InfoBar
            {
                IsOpen = true, IsClosable = false, Title = p.Host.Name,
                Message = "此连接已删除，请关闭窗格或重新选择主机。",
                VerticalAlignment = VerticalAlignment.Bottom, Margin = new(12)
            });
            return;
        }
        p.Saved = saved != null;
        p.Host = saved ?? p.Host;
        var h = p.Host;
        try
        {
            var hwnd = (ulong)WinRT.Interop.WindowNative.GetWindowHandle(this);
            ITerminalConnection conn;
            if (h.Local)
            {
                var c = new ConptyConnection();
                c.Initialize(ConptyConnection.CreateSettings("\"" + executables[h.Shell] + "\"",
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), h.Name, false, "",
                    new Dictionary<string, string>(), 30, 80, Guid.NewGuid(), h.Id));
                c.ReparentWindow(hwnd);
                conn = c;
            }
            else
                conn = new SshConnection(Ssh, h, secret);
            p.Connection = conn;
            var settings = new TerminalSettings();
            var tc = new TermControl(settings, settings, conn) { OwningHwnd = hwnd };
            p.Terminal = tc;
            p.Capacity = Options.History;
            if (p.Capacity > TerminalSettings.NativeLimit) p.History = new HistoryViewport(tc, conn, p.Capacity);
            tc.KeyBindings(bindings);
            tc.WriteToClipboard += Copy;
            void Paste(object sender, PasteFromClipboardEventArgs args) => _ = Guard(this, async () =>
            {
                var content = Clipboard.GetContent();
                if (!content.Contains(StandardDataFormats.Text))
                    return;
                var value = await content.GetTextAsync();
                if (Options.ConfirmPaste && value.Any(ch => char.IsControl(ch) && ch != '\t') &&
                   !await Confirm(this, "粘贴到 " + h.Name + "？", "内容包含换行或控制字符，可能立即执行命令。", "粘贴"))
                    return;
                if (p.Terminal == tc && current == p)
                    args.HandleClipboardData(value);
            });
            void Link(object sender, OpenHyperlinkEventArgs a) => _ = Guard(this, async () =>
            {
                if (Uri.TryCreate(a.Uri, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" &&
                   await Confirm(this, "在浏览器打开链接？", uri.AbsoluteUri, "打开"))
                    await Launcher.LaunchUriAsync(uri);
            });
            void Restart(object sender, object args) => DispatcherQueue.TryEnqueue(() => { if (p.Terminal == tc) _ = Reconnect(tab, p); });
            void ExitPane(object sender, object args) => DispatcherQueue.TryEnqueue(() => { if (p.Terminal == tc) _ = ClosePane(tab, p); });
            void StateChanged(ITerminalConnection sender, object args) => DispatcherQueue.TryEnqueue(() =>
            {
                if (p.Connection != conn)
                    return;
                UpdateTab(tab);
                if (conn.State is ConnectionState.Failed or ConnectionState.Closed)
                    Ended(tab, p, CanResume(p) ? "SSH 连接已中断。切回此标签时将自动重连，也可以立即重连。"
                        : (conn as SshConnection)?.Error ?? "会话已结束");
                else if (conn.State == ConnectionState.Connected)
                {
                    if (active == tab && tab.Selected == p)
                        tc.Focus(FocusState.Programmatic);
                    if (Resolve(h.Id) == null)
                        return;
                    Data.Recent.Remove(h.Id);
                    Data.Recent.Insert(0, h.Id);
                    Data.Recent = Data.Recent.Take(12).ToList();
                    _ = Save();
                }
            });
            void Loaded(object sender, RoutedEventArgs args)
            {
                if (current == p)
                    tc.Focus(FocusState.Programmatic);
            }
            tc.Loaded += Loaded;
            tc.PasteFromClipboard += Paste;
            tc.OpenHyperlink += Link;
            tc.RestartTerminalRequested += Restart;
            tc.CloseTerminalRequested += ExitPane;
            conn.StateChanged += StateChanged;
            p.Unsubscribe = () =>
            {
                conn.StateChanged -= StateChanged;
                tc.Loaded -= Loaded;
                tc.PasteFromClipboard -= Paste;
                tc.OpenHyperlink -= Link;
                tc.RestartTerminalRequested -= Restart;
                tc.CloseTerminalRequested -= ExitPane;
                tc.WriteToClipboard -= Copy;
            };
            p.View.Children.Add(p.History is { } history ? history.Root : tc);
            p.View.Children.Add(p.FocusMark);

        }
        catch (Exception e) { p.Release(); Ended(tab, p, e.GetBaseException().Message); }
        UpdateTab(tab);
    }

    void Ended(Tab tab, Pane p, string message)
    {
        if (p.View.Children.OfType<InfoBar>().Any())
            return;
        var info = new InfoBar
        {
            IsOpen = true,
            Title = p.Host.Name,
            Message = message,
            VerticalAlignment = VerticalAlignment.Bottom,
            Severity = message == "会话已结束" ? InfoBarSeverity.Informational : InfoBarSeverity.Error,
            ActionButton = Btn("重新连接", () => Connect(tab, p)),
            Margin = new(12)
        };
        p.View.Children.Add(info);
    }

    internal static void Copy(object sender, WriteToClipboardEventArgs args)
    {
        if (string.IsNullOrEmpty(args.Plain))
            return;
        var data = new DataPackage();
        data.SetText(args.Plain);
        try
        {
            Clipboard.SetContent(data);
        }
        catch (Exception e) { _ = Alert(App.Main, "复制失败", e.Message); }
    }

    async Task Reconnect(Tab tab, Pane p)
    {
        if (!p.Live || await Confirm(this, "重新连接？", "当前会话及其文件通道和隧道将断开。", "重新连接"))
        {
            Connect(tab, p);
            ReclaimRenderers();
        }
    }
    async Task ClosePane(Tab tab, Pane p)
    {
        if (tab.Panes.Count == 1)
        {
            await CloseTabs([tab]);
            return;
        }
        if (p.Live && !await Confirm(this, "关闭窗格？", p.Host.Name + " 将断开连接。", "关闭"))
            return;
        p.Release();
        tab.Tree = tab.Tree.Remove(tab.Panes.IndexOf(p))!;
        tab.Panes.Remove(p);
        tab.Selected = tab.Panes.Last();
        LayoutPanes(tab);
        Select(tab);
        Remember();
        ReclaimRenderers();
    }
    async Task CloseTabs(Tab[] set)
    {
        if (set.Length == 0)
            return;
        var count = set.Sum(t => t.Panes.Count(p => p.Live));
        if (count > 0 && !await Confirm(this, "关闭标签？", $"将断开 {count} 个会话及相关的文件传输和隧道。", "关闭"))
            return;
        int next = tabs.IndexOf(active!);
        var closingSettings = active?.Settings != null && set.Contains(active);
        foreach (var tab in set)
        {
            foreach (var p in tab.Panes)
                p.Release();
            Body.Children.Remove(tab.Page);
            Tabs.Children.Remove(tab.Header);
            tabs.Remove(tab);
            if (active == tab) active = null;
            if (lastSession == tab) lastSession = null;
        }
        if (tabs.Count == 0 || next < 0 || (closingSettings && lastSession == null))
        {
            Title = "Aster";
            HomeSearch();
        }
        else
            Select(active ?? (closingSettings ? lastSession : null) ?? tabs[Math.Clamp(next, 0, tabs.Count - 1)]);
        ArrangeTabs();
        Remember();
        ReclaimRenderers();
    }
    // A closed native renderer can retain large graphics buffers until its WinRT wrapper is finalized.
    // Coalesce tab-close bursts and collect off the input thread.
    int reclaimVersion;
    async void ReclaimRenderers()
    {
        var version = ++reclaimVersion;
        await Task.Delay(1400);
        if (version != reclaimVersion || approved)
            return;
        await Task.Run(() => GC.Collect(2, GCCollectionMode.Forced, blocking: false));
    }

    internal void Remember()
    {
        Data.Workspace = [];
        Data.ActiveTab = -1;
        if (Options.Restore)
        {
            foreach (var tab in tabs)
            {
                if (tab.Selected == null) continue;
                var tree = tab.Tree;
                var ids = tab.Panes.Select(p => p.Host.Id).ToList();
                var focus = tab.Panes.IndexOf(tab.Selected);
                for (int i = ids.Count - 1; i >= 0; i--)
                {
                    if (Resolve(ids[i]) != null) continue;
                    if (i < focus) focus--;
                    ids.RemoveAt(i);
                    tree = tree?.Remove(i);
                }
                if (ids.Count == 0) continue;
                if (tab == lastSession) Data.ActiveTab = Data.Workspace.Count;
                Data.Workspace.Add(new(ids, tab.Custom, tab.Vertical, Math.Min(focus, ids.Count - 1), tree));
            }
        }
    }
    void Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (approved)
            return;
        args.Cancel = true;
        _ = RequestExitAsync();
    }

    internal async Task<bool> RequestExitAsync(FileStream? installer = null)
    {
        if (closing || !Ready)
            return false;
        closing = true;
        try
        {
            if (App.Windows.OfType<ConnectionManager>().FirstOrDefault() is { } manager && !await manager.Discard())
                return false;
            var count = tabs.Sum(t => t.Panes.Count(p => p.Live));
            string notice = count > 0 ? $"将关闭 {count} 个会话。正在进行的传输和转发也会停止。" : "";
            if (installer != null)
            {
                if (!await Confirm(this, "退出并安装更新？", "更新签名和文件校验已通过。将保存工作区并打开 Windows 安装向导。" + notice, "退出并安装"))
                    return false;
            }
            else if (count > 0 && !await Confirm(this, "退出 Aster？", notice, "退出"))
                return false;
            Remember();
            await Store.SaveAsync();
            if (installer != null) OnlineUpdate.Launch(installer);
            approved = true;
            foreach (var w in App.Windows.Where(w => w != this).ToArray())
                w.Close();
            foreach (var p in tabs.SelectMany(t => t.Panes))
                p.Release();
            DispatcherQueue.TryEnqueue(Close);
            return true;
        }
        catch (Exception e)
        {
            await Alert(this, installer == null ? "退出前保存失败" : "无法启动更新", e.Message);
            return false;
        }
        finally { closing = false; }
    }
}
