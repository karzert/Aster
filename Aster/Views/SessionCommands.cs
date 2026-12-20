using Microsoft.Terminal.Control;
using Windows.System;
using Windows.Foundation;

namespace Aster;

public sealed partial class MainWindow
{
    static string Hint(string title) => Options.Keys.TryGetValue(title, out var key) ? Preferences.Chord(key) : "";
    internal bool Shortcut(VirtualKey key, VirtualKeyModifiers mods)
    {
        if (!Ready)
            return false;
        if (mods == VirtualKeyModifiers.Control && key == VirtualKey.Tab && tabs.Count != 0)
        {
            Select(tabs[active == null ? 0 : (tabs.IndexOf(active) + 1) % tabs.Count]);
            return true;
        }
        var modifiers = mods switch
        {
            VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift => "Ctrl+Shift",
            VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu => "Ctrl+Alt",
            VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift => "Alt+Shift",
            VirtualKeyModifiers.Control | VirtualKeyModifiers.Menu | VirtualKeyModifiers.Shift => "Ctrl+Alt+Shift",
            _ => null
        };
        if (modifiers == null || key is not (>= VirtualKey.A and <= VirtualKey.Z or >= VirtualKey.F1 and <= VirtualKey.F12))
            return false;
        var binding = Preferences.Binding(modifiers, key.ToString());
        var name = Options.Keys.FirstOrDefault(x => x.Value == binding).Key;
        if (name == null)
            return false;
        DispatcherQueue.TryEnqueue(() => Command(name));
        return true;
    }
    void Command(string name)
    {
        switch (name)
        {
            case "快速连接":
                Quick();
                return;
            case "连接管理":
                Manage();
                return;
            case "设置":
                var settings = tabs.FirstOrDefault(t => t.Settings != null);
                if (settings == null)
                {
                    settings = CreateTab();
                    settings.Settings = new SettingsPage(settings.Page);
                }
                Select(settings);
                return;
            case "关闭标签":
                if (active != null) _ = CloseTabs([active]);
                return;
            case "命令片段":
                _ = Snippets();
                return;
        }
        if (active is not { } tab || current is not { } p)
            return;
        var tc = p.Terminal;
        switch (name)
        {
            case "复制":
                (p.History?.Display ?? tc)?.CopySelectionToClipboard(true, false, false, CopyFormat.None);
                break;
            case "粘贴":
                if (p.History is { Reviewing: true } history) history.Jump(long.MaxValue);
                tc?.PasteTextFromClipboard();
                break;
            case "清屏":
                tc?.ClearBuffer(ClearBufferType.All);
                p.History?.Clear();
                break;
            case "查找历史":
                if (p.History != null) _ = Guard(this, p.History.Find);
                break;
            case "导出历史":
                if (p.History != null) _ = Guard(this, p.History.Export);
                break;
            case "查找":
                if (p.History is { Reviewing: true } older) _ = Guard(this, older.Find);
                else tc?.CreateSearchBoxControl();
                break;
            case "关闭窗格":
                _ = ClosePane(tab, p);
                break;
            case "重新连接":
                _ = Reconnect(tab, p);
                break;
            case "复制会话":
                Open(p.Host);
                break;
            case "拆分窗格":
                Split(tab, p.Host, true);
                break;
            case "上下拆分":
                Split(tab, p.Host, false);
                break;
            case "切换窗格":
                tab.Selected = tab.Panes[(tab.Panes.IndexOf(p) + 1) % tab.Panes.Count];
                Select(tab);
                break;
            case "文件传输":
            case "SSH 隧道":
                if (p.Connection is SshConnection { Client: { } client })
                {
                    Window w = name == "文件传输" ? FilesWindow.For(client, p.Host) : TunnelsWindow.For(client, p.Host);
                    w.Activate();
                }
                break;
        }
    }
    void Split(Tab t, HostProfile h, bool vertical)
    {
        t.Vertical = vertical;
        AddPane(t, h, true);
        Select(t);
        Remember();
    }
    void Manage()
    {
        var w = App.Windows.OfType<ConnectionManager>().FirstOrDefault() ?? new ConnectionManager();
        w.Activate();
    }
    void TabMenu(Tab t, Point at)
    {
        var m = new MenuFlyout();
        void AddAction(string name, string glyph) => m.Items.Add(Item(name, () => Command(name), glyph, Hint(name)));
        if (t.Settings != null)
        {
            if (tabs.Count > 1)
                m.Items.Add(Item("关闭其他标签", () => _ = CloseTabs(tabs.Where(x => x != t).ToArray())));
            AddAction("关闭标签", "\uE711");
            m.ShowAt(t.Header, at);
            return;
        }
        if (t.StartOnSelect)
            m.Items.Add(Item("打开标签", () => Select(t), "\uE768"));
        else
            AddAction("复制会话", "\uE8C8");
        m.Items.Add(Item("重命名标签", async () =>
        {
            var name = await Input(this, "重命名标签", t.Title.Text);
            if (name != null)
            {
                t.Custom = name;
                UpdateTab(t);
                Remember();
            }
        }, "\uE8AC"));
        if (t.StartOnSelect)
        {
            m.Items.Add(Item("关闭标签", () => _ = CloseTabs([t]), "\uE711"));
            m.ShowAt(t.Header, at);
            return;
        }
        AddAction("重新连接", "\uE72C");
        m.Items.Add(new MenuFlyoutSeparator());
        AddAction("拆分窗格", "\uE8C4");
        AddAction("上下拆分", "\uE8C5");
        m.Items.Add(Item("选择连接拆分…", () => Quick(t)));
        if (t.Panes.Count > 1)
        {
            AddAction("切换窗格", "\uE8AB");
            AddAction("关闭窗格", "\uE711");
        }
        if (t.Selected?.Terminal != null)
        {
            m.Items.Add(new MenuFlyoutSeparator());
            AddAction("查找", "\uE721");
            if (t.Selected.History is { Available: true })
            {
                var history = new MenuFlyoutSubItem { Text = "滚动历史", Icon = Icon("\uE81C") };
                history.Items.Add(Item("查找历史…", () => Command("查找历史"), "\uE721"));
                history.Items.Add(Item("导出历史…", () => Command("导出历史"), "\uE74E"));
                m.Items.Add(history);
            }
            AddAction("清屏", "\uE75C");
            AddAction("复制", "\uE8C8");
            AddAction("粘贴", "\uE77F");
        }
        if (t.Selected?.Connection is SshConnection { Client: not null })
        {
            AddAction("文件传输", "\uE8B7");
            AddAction("SSH 隧道", "\uE968");
        }
        m.Items.Add(new MenuFlyoutSeparator());
        if (tabs.Count > 1)
            m.Items.Add(Item("关闭其他标签", () => _ = CloseTabs(tabs.Where(x => x != t).ToArray())));
        AddAction("关闭标签", "\uE711");
        m.ShowAt(t.Header, at);
    }
    void Menu()
    {
        var m = new MenuFlyout();
        void Hosts(string label, IEnumerable<HostProfile> list, string glyph)
        {
            var group = new MenuFlyoutSubItem { Text = label, Icon = Icon(glyph) };
            foreach (var h in list)
                group.Items.Add(Item(h.Name, () => Open(h), Glyph(h)));
            if (group.Items.Count != 0)
                m.Items.Add(group);
        }
        foreach (var h in Local)
            m.Items.Add(Item(h.Name, () => Open(h), Glyph(h)));
        Hosts("最近连接", Data.Recent.Select(Resolve).OfType<HostProfile>(), "\uE81C");
        Hosts("收藏", Data.Hosts.Where(h => h.Favorite), "\uE734");
        foreach (var g in Data.Hosts.GroupBy(h => h.Group).OrderBy(g => g.Key))
            Hosts(g.Key == "" ? "未分组" : g.Key, g, "\uE8B7");
        m.Items.Add(new MenuFlyoutSeparator());
        void AddItem(string name, string glyph) => m.Items.Add(Item(name, () => Command(name), glyph, Hint(name)));
        if (current?.Connection is SshConnection { Client: not null })
        {
            AddItem("文件传输", "\uE8B7");
            AddItem("SSH 隧道", "\uE968");
        }
        AddItem("连接管理", "\uE968");
        AddItem("命令片段", "\uE8D2");
        AddItem("设置", "\uE713");
        m.ShowAt(More);
    }
    void HomeSearch()
    {
        Home.Visibility = Visibility.Visible;
        Home.Children.Clear();
        var panel = Picker(null, null);
        var surface = new Grid
        {
            Style = ThemeStyle("SettingRow"),
            Padding = new(20, 17, 20, 17),
            Margin = new(20, 20, 20, 40),
            CornerRadius = new(11),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { panel }
        };
        var scroll = new ScrollViewer { Content = surface, VerticalContentAlignment = VerticalAlignment.Center };
        scroll.SizeChanged += (_, e) => surface.Width = Math.Clamp(e.NewSize.Width - 48, 320, 482);
        Home.Children.Add(scroll);
    }

    static FrameworkElement SessionIcon(Shell shell)
    {
        if (shell == Shell.Ssh)
        {
            var server = Icon("\uE968", 19);
            server.Width = 24;
            return server;
        }
        var mark = Heading(">_", 13);
        mark.FontFamily = new("Consolas");
        mark.Foreground = Ink(0xFFFFFF);
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        var tile = new Border
        {
            Width = 23, Height = 18, CornerRadius = new(3), Child = mark,
            Background = Ink(shell switch
            {
                Shell.PowerShell => 0x3269CBu,
                Shell.WindowsPowerShell => 0x174577u,
                _ => 0x181818u
            }),
            BorderBrush = Ink(shell == Shell.Cmd ? 0x898989u : 0x6AA4EFu),
            BorderThickness = new(1)
        };
        if (shell != Shell.Cmd)
        {
            tile.RenderTransformOrigin = new Point(.5, .5);
            tile.RenderTransform = new SkewTransform { AngleX = -10 };
        }
        return tile;
    }

    void Quick(Tab? split = null)
    {
        var flyout = new Flyout();
        var panel = Picker(flyout, split);
        panel.Width = Math.Min(420, Root.ActualWidth - 100);
        flyout.Content = panel;
        flyout.ShowAt(Add);
    }
    StackPanel Picker(Flyout? flyout, Tab? split)
    {
        var query = new TextBox { PlaceholderText = "搜索主机、分组或输入 user@host:port" };
        var results = new ListView { IsItemClickEnabled = true, MaxHeight = flyout == null ? 330 : 232 };
        var empty = Text("没有匹配的连接", 14, true);
        Tip(query, "搜索名称、分组或 SSH 地址");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(results, "可用会话");
        var panel = Stack();
        bool home = flyout == null;
        if (home)
        {
            var settings = Tool("设置", "\uE713", () => Command("设置"), 17);
            panel.Children.Add(Pair(Heading("新建会话", 24), settings));
            query.MinHeight = 34;
            query.FontSize = 14;
            query.Padding = new(34, 5, 8, 5);
            var search = Icon("\uE721", 16);
            search.IsHitTestVisible = false;
            search.HorizontalAlignment = HorizontalAlignment.Left;
            search.Margin = new(10, 0, 0, 0);
            search.Opacity = .75;
            panel.Children.Add(new Grid { Children = { query, search } });
            panel.Spacing = 13;
            results.CornerRadius = new(8);
            results.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        }
        else
        {
            var caption = Heading(split != null ? "选择要拆分的连接" : "快速连接", 17);
            var manager = Tool("连接管理", "\uE968", () => { flyout!.Hide(); Manage(); });
            panel.Children.Add(Pair(caption, manager));
            panel.Children.Add(query);
        }
        panel.Children.Add(results);
        panel.Children.Add(empty);
        if (home)
        {
            var manager = Btn("连接管理", () => Manage(), "\uE968");
            Tip(manager, "新建或管理 SSH 连接   " + Hint("连接管理"));
            var footer = Pair(manager, Text("↑ ↓  选择        Enter  打开", 12, true));
            footer.Margin = new(0, 1, 0, 0);
            panel.Children.Add(footer);
        }

        void Launch(HostProfile h)
        {
            flyout?.Hide();
            if (split == null)
                Open(h);
            else
                Split(split, h, true);
        }
        void Filter()
        {
            var search = query.Text.Trim();
            var list = Local.Concat(Data.Hosts).Where(h =>
                $"{h.Name} {h.Group} {h.Address}".Contains(search, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(h => h.Favorite).ThenBy(h => Data.Recent.Contains(h.Id) ? Data.Recent.IndexOf(h.Id) : 100).ToList();
            if (search.Contains('@') && !search.Contains('#') && !search.Contains('?') && Uri.TryCreate("ssh://" + search, UriKind.Absolute, out var uri)
                && uri.UserInfo.Length > 0 && !uri.UserInfo.Contains(':') && uri.Host.Length > 0 && uri.Port != 0 && uri.AbsolutePath is "" or "/")
                list.Insert(0, new()
                {
                    Name = uri.Host,
                    Username = uri.UserInfo,
                    Host = uri.IdnHost,
                    Port = uri.Port < 0 ? 22 : uri.Port,
                    Timeout = Options.Timeout,
                    KeepAlive = Options.KeepAlive
                });
            results.Items.Clear();
            foreach (var h in list.Take(100))
            {
                var name = Heading(h.Name, 14);
                name.TextWrapping = TextWrapping.NoWrap;
                name.TextTrimming = TextTrimming.CharacterEllipsis;
                var detail = Text(h.Local ? "本地" : h.Address, 12, true);
                detail.MaxWidth = home ? 174 : 162;
                detail.TextWrapping = TextWrapping.NoWrap;
                detail.TextTrimming = TextTrimming.CharacterEllipsis;
                var next = Icon(h.Favorite ? "\uE735" : "\uE76C", 13);
                next.Opacity = h.Favorite ? 1 : .6;
                var line = new Grid { ColumnSpacing = 9, ColumnDefinitions =
                {
                    new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition(),
                    new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto }
                }};
                line.Children.Add(home ? SessionIcon(h.Shell) : Icon(Glyph(h), 16));
                Grid.SetColumn(name, 1);
                Grid.SetColumn(detail, 2);
                Grid.SetColumn(next, 3);
                line.Children.Add(name);
                line.Children.Add(detail);
                line.Children.Add(next);
                line.Tag = h;
                var item = new ListViewItem
                {
                    Tag = h,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    MinHeight = home ? 46 : 50,
                    Content = line
                };
                if (!h.Local)
                    Tip(item, $"{h.Group}  {h.Address}");
                results.Items.Add(item);
            }
            results.Visibility = Visible(results.Items.Count > 0);
            empty.Visibility = Visible(results.Items.Count == 0);
            if (results.Items.Count > 0)
                results.SelectedIndex = 0;
        }
        query.TextChanged += (_, _) => Filter();
        query.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
            {
                flyout?.Hide();
                query.Text = "";
                e.Handled = true;
            }
            if (results.Items.Count == 0)
                return;
            if (e.Key is VirtualKey.Down or VirtualKey.Up)
            {
                results.SelectedIndex = Math.Clamp(results.SelectedIndex + (e.Key == VirtualKey.Up ? -1 : 1), 0, results.Items.Count - 1);
                results.ScrollIntoView(results.SelectedItem);
                e.Handled = true;
            }
            if (e.Key == VirtualKey.Enter && results.SelectedItem is ListViewItem { Tag: HostProfile h })
            {
                Launch(h);
                e.Handled = true;
            }
        };
        results.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is FrameworkElement { Tag: HostProfile h })
                DispatcherQueue.TryEnqueue(() => Launch(h));
        };
        query.Loaded += (_, _) => query.Focus(FocusState.Programmatic);
        Filter();
        return panel;
    }

    async Task Snippets()
    {
        var target = current;
        var terminal = target?.Terminal;
        var list = new ComboBox { Header = "已保存的片段", HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = Data.Snippets };
        var name = new TextBox { Header = "名称" };
        var command = new TextBox { Header = "命令", FontFamily = new(TerminalSettings.Face), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 96, MaxHeight = 220 };
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is Snippet s)
            {
                name.Text = s.Name;
                command.Text = s.Command;
            }
        };

        var mode = Choice("操作", "保存片段", "删除所选片段");
        if (target?.Connection?.State == Microsoft.Terminal.TerminalConnection.ConnectionState.Connected)
            mode.Items.Add("在当前窗格执行…");
        if (!await Ask(this, "命令片段", Stack(list, name, command, mode, Text("片段保存在本机，请勿填写密码或密钥。", 12, true), Text("当前目标  " + (target?.Host.Name ?? "未连接"), 13, true)), "继续"))
            return;
        if (mode.SelectedIndex == 1)
        {
            if (list.SelectedItem is not Snippet s)
            {
                await Alert(this, "未选择片段", "请先选择要删除的命令片段。");
                return;
            }
            if (await Confirm(this, "删除片段？", s.Name, "删除"))
                Data.Snippets.Remove(s);
        }
        else if (string.IsNullOrWhiteSpace(command.Text))
            await Alert(this, "无法继续", "请输入命令。");
        else if (mode.SelectedIndex == 2)
        {
            if (target != null && await Confirm(this, "在 " + target.Host.Name + " 执行？", command.Text, "执行") && target == current && target.Terminal == terminal)
                target.Terminal?.SendInput(command.Text.ReplaceLineEndings("\r") + "\r");
        }
        else if (string.IsNullOrWhiteSpace(name.Text))
            await Alert(this, "无法保存", "请输入片段名称。");
        else
        {
            Data.Snippets.RemoveAll(s => s.Name == name.Text);
            Data.Snippets.Add(new(name.Text, command.Text));
        }
        await Save();
    }
}
