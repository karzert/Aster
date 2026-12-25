using Microsoft.UI.Xaml.Documents;

namespace Aster;

internal sealed class SettingsPage
{
    readonly ListView nav = new() { SelectionMode = ListViewSelectionMode.Single };
    readonly StackPanel body = Stack();
    readonly TextBlock preview = Text("");
    readonly Grid swatches = new() { Height = 12, CornerRadius = new(3) };
    readonly Border sample = new() { Padding = new(18), CornerRadius = new(6) };
    static readonly string[] Pages = ["外观", "终端", "连接", "快捷键", "安全", "关于"];
    static readonly string[] Icons = ["\uE790", "\uE756", "\uE968", "\uE765", "\uEA18", "\uE946"];

    public void FocusNavigation() => nav.Focus(FocusState.Programmatic);

    public SettingsPage(Grid root)
    {
        root.Style = ThemeStyle("Surface");
        var rail = new ColumnDefinition { Width = new(204) };
        root.ColumnDefinitions.Add(rail);
        root.ColumnDefinitions.Add(new());
        var title = Heading("设置", 24);
        title.Margin = new(12, 6, 0, 16);
        var left = Stack(title, nav);
        left.Margin = new(12, 20, 12, 16);
        for (int i = 0; i < Pages.Length; i++)
        {
            var item = new ListViewItem { Content = Row(Icon(Icons[i]), Text(Pages[i])), MinHeight = 42 };
            Tip(item, Pages[i]);
            nav.Items.Add(item);
        }
        root.Children.Add(new ScrollViewer { Content = left });
        body.Margin = new(32, 28, 32, 36);
        body.Spacing = 10;
        body.MaxWidth = 790;
        var scroll = new ScrollViewer { Content = new Grid { Style = ThemeStyle("Surface"), Children = { body } } };
        Grid.SetColumn(scroll, 1);
        root.Children.Add(scroll);
        root.SizeChanged += (_, e) =>
        {
            bool compact = e.NewSize.Width < 730;
            rail.Width = new(compact ? 72 : 204);
            title.Visibility = Visible(!compact);
            foreach (ListViewItem item in nav.Items)
                ((StackPanel)item.Content).Children[1].Visibility = Visible(!compact);
            body.Margin = compact ? new(14, 18, 14, 22) : new(32, 28, 32, 36);
        };
        nav.SelectionChanged += (_, _) => { scroll.ChangeView(null, 0, null, true); Build(); };
        nav.SelectedIndex = 0;
        sample.Child = Stack(preview, swatches);
    }

    Grid Line(string label, FrameworkElement control, string? note = null)
    {
        var text = Stack(Text(label));
        text.VerticalAlignment = VerticalAlignment.Center;
        text.Spacing = 4;
        if (note != null)
            text.Children.Add(Text(note, 12, true));
        if (control is ComboBox or NumberBox)
            control.Width = 170;
        Tip(control, label);
        var panel = Pair(text, control);
        panel.Padding = new(16, 13, 16, 13);
        panel.CornerRadius = new(8);
        panel.Style = ThemeStyle("SettingRow");
        body.Children.Add(panel);
        return panel;
    }

    void WindowMaterial(Preferences settings)
    {
        var material = Option("窗口材质", settings.Material, ["Acrylic", "Mica", "Mica Alt", "纯色"], value => settings.Material = value);
        var slider = new Slider
        {
            Width = 170, Minimum = 0, Maximum = 100, StepFrequency = 1,
            Value = settings.TabBarTransparency, IsThumbToolTipEnabled = false
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider, "标签栏透明度");
        var percent = Text($"{settings.TabBarTransparency}%");
        percent.Width = 42;
        percent.TextAlignment = TextAlignment.Right;
        percent.VerticalAlignment = VerticalAlignment.Center;
        var saveDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        saveDelay.Tick += (_, _) =>
        {
            saveDelay.Stop();
            _ = Save();
        };
        slider.ValueChanged += (_, e) =>
        {
            settings.TabBarTransparency = (int)Math.Round(e.NewValue);
            percent.Text = $"{settings.TabBarTransparency}%";
            Main.SetTabTransparency(settings.TabBarTransparency);
            saveDelay.Stop();
            saveDelay.Start();
        };

        var row = Line("标签栏透明度", Row(slider, percent));
        row.Visibility = Visible(settings.Material == 0);
        material.SelectionChanged += (_, _) => row.Visibility = Visible(material.SelectedIndex == 0);
    }

    ComboBox Option(string label, int index, string[] items, Action<int> update)
    {
        var combo = Choice(label, items);
        combo.Header = null;
        combo.SelectedIndex = index;
        combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) { update(combo.SelectedIndex); Changed(); } };
        if (label == "字体")
        {
            combo.FontFamily = new(TerminalSettings.Face);
            combo.SelectionChanged += (_, _) => combo.FontFamily = new(TerminalSettings.Face);
        }
        Line(label, combo);
        return combo;
    }
    void Toggle(string label, bool value, Action<bool> update, string note)
    {
        var toggle = new ToggleSwitch { IsOn = value, OnContent = "开", OffContent = "关" };
        toggle.Toggled += (_, _) => { update(toggle.IsOn); _ = Save(); };
        Line(label, toggle, note);
    }
    void Numeric(string label, int value, int min, int max, Action<int> update, string? note = null)
    {
        var box = Number(label, value, min, max);
        box.Header = null;
        box.ValueChanged += (sender, e) =>
        {
            if (!double.IsFinite(e.NewValue) || e.NewValue != Math.Truncate(e.NewValue))
            {
                box.Value = e.OldValue;
                _ = Alert(Main, label, $"请输入 {min} 到 {max} 之间的整数。");
                return;
            }
            update(Int(box));
            Changed();
        };
        Line(label, box, note);
    }

    void Preview()
    {
        sample.Background = Ink(TerminalSettings.Background);
        preview.FontFamily = new(TerminalSettings.Face);
        preview.FontSize = Options.FontSize;
        preview.Inlines.Clear();
        swatches.Children.Clear();
        swatches.ColumnDefinitions.Clear();
        var scheme = TerminalSettings.Scheme;
        foreach (var color in scheme.Palette)
        {
            var tile = new Border { Background = Ink(color) };
            Tip(tile, $"#{color:X6}");
            Grid.SetColumn(tile, swatches.ColumnDefinitions.Count);
            swatches.ColumnDefinitions.Add(new());
            swatches.Children.Add(tile);
        }
        void Part(string text, int index = -1) => preview.Inlines.Add(new Run
        {
            Text = text, Foreground = Ink(index < 0 ? scheme.Foreground : scheme.Palette[index])
        });
        Part("admin", 10);
        Part("@");
        Part("web-01", 14);
        Part(":~/app$ tail -f app.log\n");
        Part("DEBUG  ", 12);
        Part("INFO  ", 10);
        Part("WARN  ", 11);
        Part("ERROR  ", 9);
        Part("FATAL", 13);
    }
    void Changed()
    {
        Preview();
        App.Refresh();
    }
    void Build()
    {
        body.Children.Clear();
        var page = nav.SelectedIndex;
        if (page < 0) return;
        var title = Heading(Pages[page], 24);
        title.Margin = new(0, 0, 0, 14);
        body.Children.Add(title);
        var s = Options;
        switch (page)
        {
            case 0:
                Option("应用主题", s.Theme, ["跟随系统", "深色", "浅色"], v => s.Theme = v);
                WindowMaterial(s);
                Option("终端配色", s.Scheme, Array.ConvertAll(TerminalScheme.All, scheme => scheme.Name), v => s.Scheme = v);
                body.Children.Add(Text("系统关闭透明效果或窗口失焦时，材质可能显示为纯色。", 12, true));
                break;
            case 1:
                var fonts = new[] { "Cascadia Mono", "Cascadia Code", "Consolas", "Lucida Console", "Courier New" }.Append(s.Font).Distinct().ToArray();
                Option("字体", Array.IndexOf(fonts, s.Font), fonts, v => s.Font = fonts[v]);
                Numeric("字号（DIP）", s.FontSize, 8, 40, v => s.FontSize = v);
                Numeric("滚动历史行数", s.History, 100, 1_000_000, v => s.History = v, "新会话生效，最多 100 万行。超过 32,000 行时使用加密临时缓存。");
                break;
            case 2:
                Toggle("自动识别 rz/sz", s.ZmodemEnabled, v => s.ZmodemEnabled = v, "通过 SSH 终端传输文件");
                Toggle("下载时询问保存位置", s.AskDownloadPath, v => s.AskDownloadPath = v, "关闭后，sz 文件保存到下载文件夹");
                Toggle("恢复工作区", s.Restore, v => s.Restore = v, "启动时连接上次选中的标签，其他标签在首次切换时连接");
                Numeric("连接超时（秒）", s.Timeout, 1, 600, v => s.Timeout = v, "应用于新建主机");
                Numeric("保活间隔（秒）", s.KeepAlive, 0, 3600, v => s.KeepAlive = v, "应用于新建主机，0 表示关闭");
                Line("备份配置", Btn("导出…", () => _ = Guard(Main, async () =>
                {
                    if (await Pick(Main, "Aster-backup", ".json") is { } path)
                    {
                        Main.Remember();
                        await ProfileStore.ExportAsync(path, Data, true);
                    }
                })), "含主机、设置、布局与转发规则，不含凭据、指纹和片段");
                Line("从备份恢复", Btn("选择文件…", () => _ = Guard(Main, Restore)), "覆盖主机与偏好设置。已连接的会话不受影响");
                break;
            case 3:
                body.Children.Add(Text("Ctrl+Tab 切换标签。选择组合键，重复时自动交换。", 13, true));
                foreach (var name in s.Keys.Keys.ToArray())
                {
                    var chord = Preferences.Chord(s.Keys[name]);
                    var separator = chord.LastIndexOf('+');
                    var mods = Choice("", Preferences.Modifiers);
                    var key = Choice("", Preferences.KeyNames);
                    mods.Header = key.Header = null;
                    mods.Width = 160;
                    key.Width = 80;
                    mods.SelectedItem = chord[..separator];
                    key.SelectedItem = chord[(separator + 1)..];
                    Tip(mods, name + "修饰键");
                    Tip(key, name + "按键");
                    void Assign(object sender, SelectionChangedEventArgs args)
                    {
                        if (mods.SelectedItem is not string prefix || key.SelectedItem is not string value) return;
                        s.AssignKey(name, Preferences.Binding(prefix, value));
                        Main.Refresh();
                        _ = Save();
                        Main.DispatcherQueue.TryEnqueue(Build);
                    }
                    mods.SelectionChanged += Assign;
                    key.SelectionChanged += Assign;
                    Line(name, Row(mods, key));
                }
                break;
            case 4:
                Toggle("同时校验 OpenSSH known_hosts", s.CheckKnownHosts, v => s.CheckKnownHosts = v, "只读核对当前用户的 .ssh 文件，仍需确认首次连接");
                Toggle("确认多行粘贴", s.ConfirmPaste, v => s.ConfirmPaste = v, "包含换行或转义字符时先询问");
                Line("已信任的主机密钥", Btn("管理…", () => _ = Guard(Main, Trust)), "密钥变更时始终阻止连接");
                Line("已保存的凭据", Btn("清除…", () => _ = Guard(Main, ClearCredentials)), "由 Windows DPAPI 按当前用户加密");
                break;
            case 5:
                body.Children.Add(Heading("Aster", 22));
                body.Children.Add(Text($"版本 {OnlineUpdate.Current}  ·  Windows 11 x64", 14, true));
                AddUpdateRow();
                Line("项目主页", Btn("打开 GitHub", () => _ = Guard(Main, async () =>
                    await Windows.System.Launcher.LaunchUriAsync(new Uri("https://github.com/karzert/Aster")))), "karzert / Aster");
                Line("数据目录", Btn("打开", () => _ = Guard(Main, async () =>
                    await Windows.System.Launcher.LaunchFolderPathAsync(Store.Folder))), Store.Folder);
                Line("第三方组件", Btn("查看许可", () => _ = Guard(Main, async () =>
                    await Windows.System.Launcher.LaunchFileAsync(await Windows.Storage.StorageFile.GetFileFromPathAsync(Path.Combine(AppContext.BaseDirectory, "NOTICE.txt"))))),
                    "XamlToolkit.WinUI.Terminal 0.3.0-alpha · Tmds.Ssh 0.90.1（修订版）");
                break;
        }
        if (page <= 1)
        {
            body.Children.Add(Pair(Heading("终端预览", 15), Text("ANSI  ·  16 色", 12, true)));
            body.Children.Add(sample);
            Preview();
        }
        if (page == 0)
            body.Children.Add(Btn("重置所有偏好设置", async () =>
        {
            if (!await Confirm(Main, "重置所有偏好设置？", "主机、凭据与已信任的密钥将保留。", "重置"))
                return;
            Data.Settings = new();
            Build();
            Changed();
        }));
    }
    void AddUpdateRow()
    {
        var status = Text(OnlineUpdate.Current.Contains("-preview.") ? "接收预览版和正式版" : "仅接收正式版", 12, true);
        var progress = new ProgressBar { Visibility = Visibility.Collapsed, Margin = new(0, 6, 0, 0) };
        var action = new Button { Content = "检查更新", MinWidth = 96 };
        var details = Stack(Text("在线更新"), status, progress);
        details.Spacing = 4;
        var row = Pair(details, action);
        row.Style = ThemeStyle("SettingRow");
        row.Padding = new(16, 13, 16, 13);
        row.CornerRadius = new(8);
        body.Children.Add(row);
        CancellationTokenSource? running = null;
        row.Unloaded += (_, _) => running?.Cancel();
        action.Click += async (_, _) =>
        {
            if (running != null) { running.Cancel(); return; }
            using var cancel = new CancellationTokenSource();
            running = cancel;
            action.Content = "取消";
            status.Text = "正在检查 GitHub Releases…";
            progress.IsIndeterminate = true;
            progress.Visibility = Visibility.Visible;
            try
            {
                var release = await OnlineUpdate.CheckAsync(cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                progress.Visibility = Visibility.Collapsed;
                if (release == null) { status.Text = "当前已是最新版本"; return; }
                status.Text = $"发现新版本 {release.Tag}";
                var info = Stack(Text($"Windows 11 x64   ·   EXE   ·   {release.Size / 1048576.0:F1} MB"));
                var changes = Stack();
                changes.Spacing = 6;
                foreach (var line in OnlineUpdate.NoteLines(release.Notes))
                    changes.Children.Add(line.Heading ? Heading(line.Text, 15) : Text(line.Text, 14));
                if (changes.Children.Count == 0)
                    changes.Children.Add(Text("此版本暂未提供更新说明。", 14, true));
                info.Children.Add(new ScrollViewer { Content = changes, MaxHeight = 240 });
                info.Children.Add(Text("下载并验证后再确认安装。免安装版会转为使用安装向导，原解压目录保留。", 12, true));
                if (!await Ask(Main, $"更新到 {release.Tag}？", info, "下载更新", "稍后", cancel.Token)) return;
                progress.IsIndeterminate = false;
                progress.Value = 0;
                progress.Visibility = Visibility.Visible;
                status.Text = "正在验证更新签名…";
                var report = new Progress<int>(percent =>
                {
                    if (running != cancel || !action.IsEnabled) return;
                    progress.Value = percent;
                    status.Text = percent == 100 ? "正在校验安装包…" : $"正在下载更新   {percent}%";
                });
                var file = await OnlineUpdate.DownloadAsync(release, report, cancel.Token);
                bool launched = false;
                try
                {
                    cancel.Token.ThrowIfCancellationRequested();
                    action.IsEnabled = false;
                    progress.Visibility = Visibility.Collapsed;
                    status.Text = "更新校验已通过";
                    launched = await Main.RequestExitAsync(file);
                    if (!launched) status.Text = "未安装更新";
                }
                finally
                {
                    file.Dispose();
                    if (!launched) OnlineUpdate.TryDelete(file.Name);
                }
            }
            catch (OperationCanceledException) { status.Text = cancel.IsCancellationRequested ? "已取消" : "请求超时，请稍后重试"; }
            catch (InvalidDataException ex) { status.Text = ex.Message; }
            catch (HttpRequestException ex) { status.Text = ex.Message.StartsWith("GitHub") ? ex.Message : "无法访问 GitHub，请检查网络后重试"; }
            catch (Exception) { status.Text = "更新失败，请检查磁盘空间或前往项目主页查看发布版本"; }
            finally
            {
                running = null;
                progress.Visibility = Visibility.Collapsed;
                progress.IsIndeterminate = false;
                action.IsEnabled = true;
                action.Content = "检查更新";
            }
        };
    }

    async Task Restore()
    {
        static void CheckWindows()
        {
            if (App.Windows.OfType<ConnectionManager>().Any() || App.Windows.OfType<TunnelsWindow>().Any())
                throw new InvalidOperationException("请先关闭连接管理和 SSH 隧道窗口，再恢复备份。");
        }
        CheckWindows();
        if (await Pick(Main, null, ".json") is not { } path)
            return;
        var data = await ProfileStore.ReadBackupAsync(path);
        if (!await Confirm(Main, "恢复备份？", $"将使用 {data.Hosts.Count} 台主机覆盖当前主机列表。原有凭据会被清除，备份中的工作区将追加为标签，首次切换到该标签时连接。请核对备份来源。", "恢复"))
            return;
        CheckWindows();
        var old = Data;
        data.Snippets = old.Snippets;
        data.ActiveTab = -1;
        Store.Data = data;
        try
        {
            await Store.SaveAsync();
        }
        catch { Store.Data = old; throw; }
        foreach (var h in old.Hosts)
            Store.Forget(h.CredentialId);
        Main.RestoreLayout(activateLast: false);
        Build();
        Changed();
    }
    async Task ClearCredentials()
    {
        if (App.Windows.OfType<ConnectionManager>().Any())
        {
            await Alert(Main, "请先关闭连接管理", "关闭编辑窗口后再清除。");
            return;
        }
        if (!await Confirm(Main, "清除已保存的密码与口令？", "下次连接时需重新输入。", "清除"))
            return;
        var old = Data.Hosts;
        await Store.SaveHostsAsync(old.Select(h => h with { CredentialId = null }).ToList());
        foreach (var h in old)
            Store.Forget(h.CredentialId);
    }
    async Task Trust()
    {
        var keys = await Main.Ssh.TrustedAsync();
        if (keys.Count == 0)
        {
            await Alert(Main, "主机密钥", "尚无已信任的主机。");
            return;
        }
        var list = Choice("主机", keys.Keys.ToArray());
        var fp = Text(keys.Values.First(), 13);
        fp.IsTextSelectionEnabled = true;
        list.SelectionChanged += (_, _) => fp.Text = keys[(string)list.SelectedItem];
        if (await Ask(Main, "已信任的密钥", Stack(list, fp, Text("移除后，下次连接需要重新核对指纹。", 12, true)), "移除信任", "关闭") &&
            await Confirm(Main, "确认移除？", (string)list.SelectedItem, "移除"))
            await Main.Ssh.RemoveTrustAsync((string)list.SelectedItem);
    }
}
