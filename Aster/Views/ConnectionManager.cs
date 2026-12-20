using Microsoft.UI.Windowing;

namespace Aster;

internal sealed partial class ConnectionManager : Window
{
    readonly Grid root = new() { ColumnDefinitions = { new ColumnDefinition { Width = new(216) }, new ColumnDefinition { Width = new(318) }, new ColumnDefinition() } };
    readonly HashSet<string> folded = [];
    readonly ListView groups = new() { SelectionMode = ListViewSelectionMode.Single };
    readonly ListView hosts = new() { SelectionMode = ListViewSelectionMode.Single };
    readonly TextBox search = new() { PlaceholderText = "搜索名称或地址" };
    readonly ComboBox order = Choice("排序", "收藏优先", "名称", "地址", "最近连接");
    readonly TextBox name = new() { Header = "显示名称", MaxLength = 160 };
    readonly TextBox address = new() { Header = "主机地址", PlaceholderText = "主机名或 IP 地址" };
    readonly NumberBox port = Number("端口", 22);
    readonly TextBox user = new() { Header = "用户名" };
    readonly ComboBox auth = Choice("认证方式", "密码", "私钥文件", "SSH Agent", "交互式认证");
    readonly CheckBox second = new() { Content = "允许追加交互认证（验证码等）" };
    readonly TextBox privateKey = new() { Header = "私钥路径" };
    readonly PasswordBox password = new();
    readonly CheckBox remember = new() { Content = "在此 Windows 账户下加密保存" };
    readonly CheckBox favorite = new() { Content = "收藏此连接" };
    readonly ComboBox jump = new() { Header = "跳板主机", HorizontalAlignment = HorizontalAlignment.Stretch };
    readonly TextBox group = new() { Header = "分组", PlaceholderText = "使用 / 分隔层级，例如 开发 / 上海" };
    readonly NumberBox timeout = Number("连接超时（秒）", 30, 1, 600);
    readonly NumberBox keepAlive = Number("保活间隔（秒）", 30, 0, 3600);
    readonly TextBlock heading = Heading("新建连接", 24);
    readonly TextBlock error = Text("");
    readonly TextBlock empty = Text("没有匹配的主机", 14, true);
    readonly Button delete, copy;
    readonly Button move, batch;
    bool selecting;
    bool Batch => hosts.SelectionMode == ListViewSelectionMode.Multiple;
    readonly Grid keyLine;
    readonly ScrollViewer form;
    HostProfile? original;
    string? filter;
    bool favorites, loading, dirty, forceClose;
    string version = "";
    bool busy;

    public ConnectionManager()
    {
        Title = "连接管理";
        Content = root;
        var left = new Grid { RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition() }, Padding = new(10, 20, 8, 12), RowSpacing = 12 };
        var title = Heading("分组", 18);
        title.Margin = new(12, 0, 0, 0);
        left.Children.Add(Pair(title, Tool("新建分组", "\uE8F4", () => EditGroup(null))));
        Grid.SetRow(groups, 1);
        left.Children.Add(groups);
        root.Children.Add(left);

        var mid = new Grid
        {
            Padding = new(16),
            RowSpacing = 12,
            Style = ThemeStyle("Layer"),
            RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition(), new RowDefinition { Height = GridLength.Auto } }
        };
        move = Tool("移动选中的主机", "\uE8DE", Move);
        move.Visibility = Visibility.Collapsed;
        batch = Tool("批量选择", "\uE762", () => SetBatch(!Batch));
        Tip(hosts, "主机列表");
        Tip(groups, "主机分组");
        Tip(search, "搜索主机、用户名或地址");
        var menu = Tool("导入与导出", "\uE712", null);
        var flyout = new MenuFlyout();
        flyout.Items.Add(Item("导入主机 JSON", () => Import(false)));
        flyout.Items.Add(Item("导入 OpenSSH config", () => Import(true)));
        flyout.Items.Add(Item("导出全部主机", () => _ = Guard(this, async () =>
        {
            if (await Pick(this, "hosts", ".json") is { } path)
                await ProfileStore.ExportAsync(path, Data, false);
        })));
        menu.Flyout = flyout;
        order.Header = null;
        Tip(order, "主机排序");
        var tools = Pair(order, Row(move, batch, menu));
        search.PlaceholderText = "搜索主机、用户名或地址";
        mid.Children.Add(Stack(Pair(Heading("主机", 18), Tool("重置筛选", "\uE72C", () =>
        {
            filter = null;
            favorites = false;
            groups.SelectedIndex = 0;
            search.Text = "";
            List();
        })), search, tools));
        Grid.SetRow(hosts, 1);
        mid.Children.Add(hosts);
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        Grid.SetRow(empty, 1);
        mid.Children.Add(empty);
        var add = Btn("新建连接", New, "\uE710");
        add.HorizontalAlignment = HorizontalAlignment.Stretch;
        Grid.SetRow(add, 2);
        mid.Children.Add(add);
        Grid.SetColumn(mid, 1);
        root.Children.Add(mid);

        var right = new Grid
        {
            RowDefinitions = { new RowDefinition(), new RowDefinition { Height = GridLength.Auto } },
            Style = ThemeStyle("Surface")
        };
        delete = Tool("删除主机", "\uE74D", Remove);
        copy = Tool("复制配置", "\uE8C8", Duplicate);
        var browse = Tool("选择私钥", "\uED25", () => _ = Guard(this, async () =>
        {
            if (await Pick(this) is { } path)
                privateKey.Text = path;
        }));
        browse.VerticalAlignment = VerticalAlignment.Bottom;
        keyLine = Pair(privateKey, browse);
        var advanced = new Expander
        {
            Header = Row(Icon("\uE713"), Text("高级选项 · 跳板、超时和保活")),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = Stack(second, jump, Pair(timeout, keepAlive, 164))
        };
        var basic = Stack(Pair(name, group, 162), Pair(address, port, 108));
        var identity = Stack(Pair(user, auth, 162), keyLine, password, remember);
        var fields = Stack(Pair(heading, Row(copy, delete)), Section("基本信息", "\uE968", basic),
            Section("身份认证", "\uE72E", identity), advanced, favorite);
        fields.Spacing = 16;
        fields.Margin = new(24, 20, 24, 16);
        form = new ScrollViewer { Content = fields };
        right.Children.Add(form);
        var footer = Stack(error, Pair(Btn("还原", async () => { await Discard(); }),
            Row(Btn("保存", () => Commit(false)), Btn("保存并连接", () => Commit(true), "\uE768", true))));
        footer.Margin = new(28, 8, 28, 20);
        Grid.SetRow(footer, 1);
        right.Children.Add(footer);
        Grid.SetColumn(right, 2);
        root.Children.Add(right);

        // Keep the editor usable after dragging a divider and then narrowing the window.
        root.SizeChanged += (_, e) =>
        {
            var available = Math.Max(424, e.NewSize.Width - 390);
            var leftWidth = Math.Clamp(Data.GroupColumnWidth, 152, available - 272);
            root.ColumnDefinitions[0].Width = new(leftWidth);
            root.ColumnDefinitions[1].Width = new(Math.Clamp(Data.HostColumnWidth, 272, available - leftWidth));
        };
        for (int i = 0; i < 2; i++)
        {
            var col = i;
            var grip = new ResizeGrip(true, delta =>
            {
                var widths = root.ColumnDefinitions;
                double max = widths[col].ActualWidth + widths[2].ActualWidth - 390;
                var min = col == 0 ? 152 : 272;
                widths[col].Width = new(Math.Clamp(widths[col].ActualWidth + delta, min, Math.Max(min, max)));
                Data.GroupColumnWidth = (int)widths[0].Width.Value;
                Data.HostColumnWidth = (int)widths[1].Width.Value;
            }, () => _ = Save());
            grip.HorizontalAlignment = HorizontalAlignment.Right;
            grip.Opacity = .32;
            Grid.SetColumn(grip, col);
            root.Children.Add(grip);
        }
        auth.SelectionChanged += (_, _) => AuthFields();
        search.TextChanged += (_, _) => List();
        order.SelectionChanged += (_, _) => List();
        groups.SelectionChanged += (_, _) =>
        {
            if (groups.SelectedItem is not ListViewItem item) return;
            filter = item.Tag as string;
            favorites = item.Tag is bool;
            List();
        };
        hosts.SelectionChanged += async (_, _) =>
        {
            move.IsEnabled = hosts.SelectedItems.Count > 0;
            if (selecting || Batch || hosts.SelectedItem is not ListViewItem { Tag: HostProfile h } || h == original) return;
            if (await Discard()) Load(h);
            else SelectOriginal();
        };
        Register(this, "Hosts", 1136, 792, 952, 554);
        AppWindow.Closing += OnClosing;
        Rebuild();
        Load(Data.Hosts.FirstOrDefault());
    }

    async void OnClosing(AppWindow sender, AppWindowClosingEventArgs e)
    {
        if (busy)
        {
            e.Cancel = true;
            return;
        }
        if (forceClose || !Changed)
            return;
        e.Cancel = true;
        if (!await Discard())
            return;
        forceClose = true;
        DispatcherQueue.TryEnqueue(Close);
    }
    string Snapshot() => string.Join('\0', name.Text, address.Text, port.Value, user.Text, auth.SelectedIndex, privateKey.Text,
        group.Text, favorite.IsChecked, second.IsChecked, remember.IsChecked, timeout.Value, keepAlive.Value, jump.SelectedIndex);
    bool Changed => !loading && (dirty || Snapshot() != version || password.Password.Length > 0);
    public async Task<bool> Discard()
    {
        if (busy)
            return false;
        if (!Changed)
            return true;
        if (!await Confirm(this, "放弃未保存的修改？", "当前主机的修改将丢失。", "放弃修改"))
            return false;
        Load(original);
        return true;
    }
    static string PathOf(string value) => string.Join('/', value.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
    async void EditGroup(string? source, bool remove = false)
    {
        if (!await Discard()) return;
        await Guard(this, async () =>
        {
            var target = remove ? "" : await Input(this, source == null ? "新建分组" : "重命名或移动分组",
                source ?? "", "分组路径，以 / 分隔");
            if (target == null) return;
            if (remove && !await Confirm(this, "删除空分组？", source!, "删除")) return;
            var oldGroups = Data.Groups;
            var oldHosts = Data.Hosts;
            try
            {
                Data.ChangeGroup(source, PathOf(target), remove);
                await Store.SaveAsync();
            }
            catch
            {
                Data.Groups = oldGroups;
                Data.Hosts = oldHosts;
                throw;
            }
            filter = null;
            favorites = false;
            Rebuild();
            Load(Data.Hosts.FirstOrDefault(h => h.Id == original?.Id));
            Main.Refresh();
        });
    }

    void Rebuild()
    {
        groups.Items.Clear();
        var paths = new SortedSet<string>(StringComparer.Ordinal);
        var totals = new Dictionary<string, int>(StringComparer.Ordinal);
        var parents = new HashSet<string>();
        void Collect(string path, int count)
        {
            string current = "";
            foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (current != "") parents.Add(current);
                current = current == "" ? part : current + "/" + part;
                paths.Add(current);
                totals[current] = totals.GetValueOrDefault(current) + count;
            }
        }
        foreach (var g in Data.Groups) Collect(g, 0);
        foreach (var h in Data.Hosts) Collect(h.Group, 1);

        void AddGroup(string label, object? key, int count, string glyph)
        {
            var groupPath = key as string;
            var depth = groupPath?.Count(c => c == '/') ?? 0;
            var line = new Grid { ColumnSpacing = 7, Margin = new(Math.Min(44, depth * 13), 0, 0, 0) };
            line.ColumnDefinitions.Add(new() { Width = new(20) });
            line.ColumnDefinitions.Add(new());
            line.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            if (groupPath != null && parents.Contains(groupPath))
            {
                var toggle = Tool("展开或折叠 " + groupPath, folded.Contains(groupPath) ? "\uE76C" : "\uE70D", () =>
                {
                    if (!folded.Add(groupPath)) folded.Remove(groupPath);
                    Rebuild();
                }, 11);
                toggle.Width = 20;
                line.Children.Add(toggle);
            }
            else line.Children.Add(Icon(glyph, 15));
            var title = Text(label);
            title.TextWrapping = TextWrapping.NoWrap;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetColumn(title, 1);
            line.Children.Add(title);
            var total = Text(count.ToString(), 12, true);
            Grid.SetColumn(total, 2);
            line.Children.Add(total);
            var item = new ListViewItem { Content = line, Tag = key, MinHeight = 40, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            Tip(item, string.IsNullOrEmpty(groupPath) ? label : groupPath);
            if (!string.IsNullOrEmpty(groupPath))
            {
                var menu = new MenuFlyout();
                menu.Items.Add(Item("重命名或移动分组", () => EditGroup(groupPath), "\uE8AC"));
                menu.Items.Add(Item("删除空分组", () => EditGroup(groupPath, true), "\uE74D"));
                item.ContextFlyout = menu;
            }
            groups.Items.Add(item);
            if (favorites ? key is true : key is not bool && filter == groupPath)
                groups.SelectedItem = item;
        }
        AddGroup("全部主机", null, Data.Hosts.Count, "\uE8A9");
        AddGroup("收藏", true, Data.Hosts.Count(h => h.Favorite), "\uE734");
        if (Data.Hosts.Any(h => h.Group == ""))
            AddGroup("未分组", "", Data.Hosts.Count(h => h.Group == ""), "\uE8B7");
        foreach (var path in paths)
            if (!folded.Any(g => path.StartsWith(g + "/", StringComparison.Ordinal)))
                AddGroup(path.Split('/')[^1], path, totals[path], "\uE8B7");
        List();
    }
    void SetBatch(bool enabled)
    {
        selecting = true;
        if (Batch) hosts.SelectedItems.Clear(); else hosts.SelectedIndex = -1;
        hosts.SelectionMode = enabled ? ListViewSelectionMode.Multiple : ListViewSelectionMode.Single;
        batch.Content = Icon(enabled ? "\uE711" : "\uE762", 15);
        Tip(batch, enabled ? "退出批量选择" : "批量选择");
        move.Visibility = Visible(enabled);
        move.IsEnabled = false;
        selecting = false;
        SelectOriginal();
    }

    void SelectOriginal()
    {
        if (Batch) return;
        selecting = true;
        hosts.SelectedItem = hosts.Items.OfType<ListViewItem>().FirstOrDefault(item =>
            item.Tag is HostProfile h && h.Id == original?.Id);
        selecting = false;
    }

    void List()
    {
        hosts.Items.Clear();
        var source = Data.Hosts.Where(h => (!favorites || h.Favorite) &&
            (filter == null || h.Group == filter || h.Group.StartsWith(filter + "/", StringComparison.Ordinal)) &&
            (h.Name + " " + h.Address + " " + h.Group).Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase));
        var sorted = order.SelectedIndex switch
        {
            1 => source.OrderBy(h => h.Name),
            2 => source.OrderBy(h => h.Host),
            3 => source.OrderBy(h => Data.Recent.Contains(h.Id) ? Data.Recent.IndexOf(h.Id) : int.MaxValue),
            _ => source.OrderByDescending(h => h.Favorite).ThenBy(h => h.Name)
        };
        foreach (var h in sorted)
        {
            var top = Heading((h.Favorite ? "★  " : "") + h.Name, 14);
            var sub = Text(h.Address, 12, true);
            foreach (var line in new[] { top, sub })
            {
                line.TextWrapping = TextWrapping.NoWrap;
                line.TextTrimming = TextTrimming.CharacterEllipsis;
            }
            var details = Stack(top, sub);
            details.Spacing = 3;
            var launch = Tool("连接 " + h.Name, "\uE768", () => Main.Open(h));
            var item = new ListViewItem { Content = Pair(details, launch), HorizontalContentAlignment = HorizontalAlignment.Stretch, Tag = h, MinHeight = 60 };
            ((Grid)item.Content).Tag = h;
            Tip(item, h.Name + "\n" + h.Address);
            var menu = new MenuFlyout();
            menu.Items.Add(Item("连接", () => Main.Open(h), "\uE768"));
            async void WithHost(Action action)
            {
                if (!await Discard()) return;
                Load(h);
                action();
            }
            menu.Items.Add(Item("编辑", async () => { if (await Discard()) Load(h); }, "\uE8AC"));
            menu.Items.Add(Item("复制配置", () => WithHost(Duplicate), "\uE8C8"));
            menu.Items.Add(Item("删除", () => WithHost(Remove), "\uE74D"));
            item.ContextFlyout = menu;
            hosts.Items.Add(item);
        }
        SelectOriginal();
        empty.Text = Data.Hosts.Count == 0 ? "尚未添加主机" : "没有匹配的主机";
        empty.Visibility = Visible(hosts.Items.Count == 0);
    }

    async void New()
    {
        if (await Discard())
        {
            Load(null);
            name.Focus(FocusState.Programmatic);
        }
    }
    async void Duplicate()
    {
        if (original == null || !await Discard())
            return;
        var h = original;
        Load(h with
        {
            Id = Guid.NewGuid(),
            Name = h.Name + " 副本",
            CredentialId = null
        });
        original = null;
        SelectOriginal();
        heading.Text = "复制连接";
        delete.IsEnabled = copy.IsEnabled = false;
        dirty = true;
    }
    void Load(HostProfile? host)
    {
        loading = true;
        original = host;
        if (Batch) SetBatch(false);
        SelectOriginal();
        var h = host ?? new HostProfile { Group = filter ?? "", Favorite = favorites, Timeout = Options.Timeout, KeepAlive = Options.KeepAlive };
        delete.IsEnabled = copy.IsEnabled = host != null;
        heading.Text = host?.Name ?? "新建连接";
        heading.TextWrapping = TextWrapping.NoWrap;
        heading.TextTrimming = TextTrimming.CharacterEllipsis;
        Tip(heading, heading.Text);
        name.Text = h.Name;
        address.Text = h.Host;
        port.Value = h.Port;
        user.Text = h.Username;
        auth.SelectedIndex = (int)h.AuthType;
        second.IsChecked = h.AdditionalAuth;
        privateKey.Text = h.PrivateKeyPath;
        password.Password = "";
        remember.IsChecked = h.CredentialId != null;
        password.PlaceholderText = h.CredentialId != null ? "已保存，留空保留原凭据" : "留空时连接前询问";
        group.Text = h.Group;
        favorite.IsChecked = h.Favorite;
        timeout.Value = h.Timeout;
        keepAlive.Value = h.KeepAlive;
        jump.Items.Clear();
        jump.Items.Add("直接连接");
        jump.SelectedIndex = 0;
        foreach (var item in Data.Hosts.Where(x => x.Id != h.Id))
        {
            jump.Items.Add(item);
            if (item.Id == h.JumpId)
                jump.SelectedItem = item;
        }
        AuthFields();
        error.Text = "";
        error.Visibility = Visibility.Collapsed;
        version = Snapshot();
        dirty = loading = false;
        form.ChangeView(null, 0, null, true);
    }
    internal void PasswordSaved(HostProfile previous, HostProfile saved)
    {
        if (original == previous)
        {
            bool changed = Changed;
            original = saved;
            if (auth.SelectedIndex == (int)Auth.Password && address.Text.Trim() == saved.Host &&
                port.Value == saved.Port && user.Text.Trim() == saved.Username && password.Password.Length == 0)
            {
                remember.IsChecked = true;
                password.PlaceholderText = "已保存，留空保留原凭据";
                if (!changed) version = Snapshot();
            }
        }
        var selected = hosts.SelectedItems.Cast<ListViewItem>().Select(i => ((HostProfile)i.Tag).Id).ToHashSet();
        List();
        if (Batch)
            foreach (ListViewItem item in hosts.Items)
                if (selected.Contains(((HostProfile)item.Tag).Id)) hosts.SelectedItems.Add(item);
    }

    void AuthFields()
    {
        keyLine.Visibility = Visible(auth.SelectedIndex == 1);
        password.Visibility = remember.Visibility = Visible(auth.SelectedIndex is 0 or 1);
        second.Visibility = Visible(auth.SelectedIndex != 3);
        password.Header = auth.SelectedIndex == 1 ? "私钥口令" : "密码";
        if (!loading)
        {
            password.Password = "";
            password.PlaceholderText = "留空时连接前询问";
            remember.IsChecked = false;
        }
    }
    async void Commit(bool connect)
    {
        if (busy)
            return;
        busy = true;
        root.IsHitTestVisible = false;
        try
        {
            var h = new HostProfile
            {
                Id = original?.Id ?? Guid.NewGuid(),
                Name = name.Text.Trim() == "" ? address.Text.Trim() : name.Text.Trim(),
                Host = address.Text.Trim(),
                Username = user.Text.Trim(),
                Port = Int(port),
                AuthType = (Auth)auth.SelectedIndex,
                AdditionalAuth = auth.SelectedIndex != 3 && second.IsChecked == true,
                Group = PathOf(group.Text),
                PrivateKeyPath = auth.SelectedIndex == 1 ? privateKey.Text.Trim() : "",
                Favorite = favorite.IsChecked == true,
                Timeout = Int(timeout),
                KeepAlive = Int(keepAlive),
                JumpId = (jump.SelectedItem as HostProfile)?.Id
            };
            h.Validate();
            if (h.AuthType == Auth.PrivateKey && (!Path.IsPathFullyQualified(h.PrivateKeyPath) || h.PrivateKeyPath.StartsWith(@"\\") || !File.Exists(h.PrivateKeyPath)))
                throw new InvalidDataException("请指定本机存在的私钥文件。");
            var prev = original?.CredentialId;
            var secret = password.Password;
            if (h.AuthType is Auth.Password or Auth.PrivateKey && remember.IsChecked == true)
            {
                if (secret.Length > 0)
                    h = h with
                    {
                        CredentialId = Guid.NewGuid()
                    };
                else if (original?.Address == h.Address && original.AuthType == h.AuthType && original.PrivateKeyPath == h.PrivateKeyPath && prev != null)
                    h = h with
                    {
                        CredentialId = prev
                    };
                else
                    throw new InvalidDataException("请填写要保存的密码或口令，或取消勾选加密保存。");
            }
            else if (secret.Length > 0 && !connect)
                throw new InvalidDataException("未勾选加密保存。请清空密码后保存，或使用保存并连接。");
            var list = Data.Hosts.Where(x => x.Id != h.Id).Append(h).ToList();
            new Profiles { Hosts = list }.Validate();
            if (h.CredentialId != null && secret.Length > 0)
                await Store.SaveSecretAsync(h, secret);
            try { await Store.SaveHostsAsync(list); }
            catch { Store.Forget(h.CredentialId); throw; }
            Store.Forget(prev);
            Rebuild();
            Load(h);
            Main.Refresh();
            if (connect)
                Main.Open(h, h.CredentialId == null && secret.Length > 0 ? secret : null);
        }
        catch (Exception e) { error.Text = e.Message; error.Visibility = Visibility.Visible; }
        finally { busy = false; root.IsHitTestVisible = true; }
    }
    async void Remove()
    {
        if (original is not { } h)
            return;
        if (Data.Hosts.Any(x => x.JumpId == h.Id))
        {
            await Alert(this, "暂时无法删除", "请先修改引用此主机的跳板设置。");
            return;
        }
        if (!await Confirm(this, "删除 " + h.Name + "？", "相关凭据与转发规则也将删除。已打开的会话不会断开。", "删除"))
            return;
        await Guard(this, async () =>
        {
            await Store.SaveHostsAsync(Data.Hosts.Where(x => x.Id != h.Id).ToList(), removed: h.Id);
            Store.Forget(h.CredentialId);
            Load(null);
            Rebuild();
            Main.Refresh();
        });
    }
    async void Move()
    {
        var ids = hosts.SelectedItems.Cast<ListViewItem>().Select(i => ((HostProfile)i.Tag).Id).ToHashSet();
        if (ids.Count == 0)
        {
            await Alert(this, "批量移动", "请先在列表中勾选主机。");
            return;
        }
        if (!await Discard())
            return;
        if (await Input(this, $"移动 {ids.Count} 台主机", "", "目标分组（输入 / 移至未分组）") is not { } path)
            return;
        await Guard(this, async () =>
        {
            var list = Data.Hosts.Select(h => ids.Contains(h.Id) ? h with { Group = PathOf(path) } : h).ToList();
            new Profiles { Hosts = list }.Validate();
            await Store.SaveHostsAsync(list);
            Rebuild();
            Load(null);
            Main.Refresh();
        });
    }
    async void Import(bool ssh)
    {
        if (!await Discard())
            return;
        await Guard(this, async () =>
        {
            if (await Pick(this, null, ssh ? "*" : ".json") is not { } file)
                return;
            var imported = ssh ? null : await ProfileStore.ReadAsync(file);
            var (list, notes) = ssh ? await Task.Run(() => OpenSshImport.Parse(OpenSshImport.Read(file))) : (imported!.Hosts, "");
            var map = list.ToDictionary(h => h.Id, _ => Guid.NewGuid());
            var incoming = list.Select(h => h with { Id = map[h.Id], CredentialId = null, JumpId = h.JumpId is Guid id ? map[id] : null }).ToList();
            if (incoming.Count == 0 && (imported?.Groups.Count ?? 0) == 0)
            {
                await Alert(this, "没有可导入的主机", notes);
                return;
            }
            if (!await Confirm(this, $"导入 {incoming.Count} 台主机？", "将作为新配置添加，请在连接前核对地址和私钥路径。" +
                (ssh ? "\n支持常用字段、通配、目录内 Include 和跳板别名。\n忽略的配置项 " + notes : ""), "导入"))
                return;
            await Store.SaveHostsAsync([.. Data.Hosts, .. incoming], Data.Groups.Union(imported?.Groups ?? []).ToList());
            Rebuild();
            Load(incoming.FirstOrDefault());
            Main.Refresh();
        });
    }
}
