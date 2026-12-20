using Tmds.Ssh;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;

namespace Aster;

internal sealed partial class FilesWindow : Window
{
    sealed record Entry(string Name, UnixFileType Kind, long Size, DateTimeOffset Modified)
    {
        public bool Directory => Kind == UnixFileType.Directory;
    }
    readonly StackPanel crumbs = Row();
    readonly TextBlock empty = Text("此文件夹为空，可将文件拖到这里上传", 14, true);
    readonly Button up;
    readonly ScrollViewer trail;
    readonly StackPanel jobs = Stack();
    readonly List<(SftpTransfer Job, Grid Row)> pending = [];
    readonly List<SftpTransfer> incomplete = [];
    readonly List<Entry> listing = [];
    readonly List<Grid> columns = [];
    int sort;
    bool descending, pumping, confirmingClose, closeApproved;
    double sizeWidth = Math.Clamp(Data.FileSizeColumnWidth, 84, 160);
    double dateWidth = Math.Clamp(Data.FileDateColumnWidth, 144, 220);
    readonly SshClient client;
    readonly TextBox path = new() { PlaceholderText = "远程路径" };
    readonly ListView items = new() { SelectionMode = ListViewSelectionMode.Single };
    readonly TextBlock status = Text("", 13, true);
    readonly ProgressBar progress = new() { Height = 4 };
    readonly Button cancel, download, rename, delete;
    readonly Grid content;
    readonly CancellationTokenSource lifetime = new();
    CancellationTokenSource? operation;
    SftpClient? sftp;
    string directory = ".";
    Entry? selected => (items.SelectedItem as ListViewItem)?.Tag as Entry;
    string Full(string name) => directory.TrimEnd('/') + "/" + name;

    internal static FilesWindow For(SshClient client, HostProfile host) =>
        App.Windows.OfType<FilesWindow>().FirstOrDefault(w => w.client == client) ?? new(client, host);

    FilesWindow(SshClient client, HostProfile h)
    {
        this.client = client;
        Title = "文件传输 · " + h.Name;
        var root = new Grid
        {
            Padding = new(24),
            RowSpacing = 14,
            RowDefinitions ={
            new RowDefinition{Height=GridLength.Auto},new RowDefinition(),new RowDefinition{Height=GridLength.Auto}}
        };
        Content = root;
        root.Children.Add(Pair(Heading("文件传输", 24), Text(h.Address, 13, true)));
        content = new Grid { RowSpacing = 12, RowDefinitions = { new RowDefinition { Height = GridLength.Auto }, new RowDefinition() } };
        Grid.SetRow(content, 1);
        root.Children.Add(content);
        up = Tool("上一级", "\uE74A", () => Browse(Full("..")));
        var home = Tool("主目录", "\uE80F", () => Browse("."));
        var reload = Tool("刷新", "\uE72C", () => Browse(directory));
        trail = new ScrollViewer
        {
            Content = crumbs, HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var editPath = Tool("编辑路径  Ctrl+L", "\uE70F", null);
        var location = Pair(trail, editPath);
        editPath.Click += (_, _) => EditPath(true);
        path.Visibility = Visibility.Collapsed;
        void EditPath(bool edit)
        {
            path.Text = directory;
            path.Visibility = Visible(edit);
            location.Visibility = Visible(!edit);
            if (edit) { path.Focus(FocusState.Programmatic); path.SelectAll(); }
        }
        path.KeyDown += (_, e) =>
        {
            if (e.Key is not (Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Escape)) return;
            var value = path.Text;
            EditPath(false);
            e.Handled = true;
            if (e.Key == Windows.System.VirtualKey.Enter && value.Length > 0)
                Browse(value.StartsWith('/') ? value : Full(value));
            else editPath.Focus(FocusState.Programmatic);
        };
        path.LostFocus += (_, _) => { if (path.Visibility == Visibility.Visible) EditPath(false); };
        var shortcut = new KeyboardAccelerator { Key = Windows.System.VirtualKey.L, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        shortcut.Invoked += (_, e) => { if (operation == null) EditPath(true); e.Handled = true; };
        root.KeyboardAccelerators.Add(shortcut);
        var line = Pair(new Grid { Children = { location, path } }, Row(up, home, reload));
        line.Style = ThemeStyle("SettingRow");
        line.CornerRadius = new(6);
        line.Padding = new(4, 2, 4, 2);
        Tip(path, "远程路径，Enter 跳转，Esc 取消");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(items, "远程文件列表");
        download = Btn("下载", () => Run(Download), "\uE896");
        rename = Tool("重命名", "\uE8AC", () => Run(ct => Edit(true, ct)));
        delete = Tool("删除", "\uE74D", () => Run(Delete));
        var upload = Btn("上传", () => _ = Guard(this, () => Upload(false)), "\uE898", true);
        var folder = Tool("上传文件夹", "\uE8B7", () => _ = Guard(this, () => Upload(true)));
        var tools = Row(upload, folder, download, Btn("新建文件夹", () => Run(ct => Edit(false, ct)), "\uE8F4"), rename, delete);
        var header = Columns(SortButton("名称", 0), SortButton("大小", 1), SortButton("修改时间", 2));
        for (int i = 1; i < 3; i++)
        {
            int col = i;
            var grip = new ResizeGrip(true, delta =>
            {
                if (col == 1) sizeWidth = Math.Clamp(sizeWidth - delta, 84, 160);
                else dateWidth = Math.Clamp(dateWidth - delta, 144, 220);
                foreach (var grid in columns) Widths(grid);
                Data.FileSizeColumnWidth = (int)sizeWidth;
                Data.FileDateColumnWidth = (int)dateWidth;
            }, () => _ = Save()) { HorizontalAlignment = HorizontalAlignment.Left, Margin = new(-7, 5, 0, 5), Opacity = .38 };
            Grid.SetColumn(grip, col);
            header.Children.Add(grip);
        }
        header.Margin = new(15, 0, 15, 0);
        var toolbar = Stack(line, tools, header);
        toolbar.Spacing = 6;
        content.Children.Add(toolbar);
        items.AllowDrop = true;
        items.DragOver += (_, e) =>
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
                e.AcceptedOperation = DataPackageOperation.Copy;
        };
        items.Drop += async (_, e) =>
        {
            if (sftp == null || operation != null) return;
            var deferral = e.GetDeferral();
            try
            {
                if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
                var files = await e.DataView.GetStorageItemsAsync();
                if (!await Confirm(this, "上传到当前目录？", $"{files.Count} 个项目  →  {h.Address}  {directory}", "上传")) return;
                foreach (var file in files)
                    QueueUpload(file.Path);
            }
            catch (Exception ex) { status.Text = ex.Message; }
            finally { deferral.Complete(); }
        };
        items.CornerRadius = new(6);
        items.SelectionChanged += (_, _) => Buttons();
        items.DoubleTapped += (_, _) => { if (selected is { Directory: true } item) Browse(Full(item.Name)); };
        items.KeyDown += (_, e) => { if (e.Key == Windows.System.VirtualKey.Enter && selected is { Directory: true } item) Browse(Full(item.Name)); };
        empty.IsHitTestVisible = false;
        empty.Visibility = Visibility.Collapsed;
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        var surface = new Grid { Style = ThemeStyle("Layer"), CornerRadius = new(6), Children = { items, empty } };
        Grid.SetRow(surface, 1);
        content.Children.Add(surface);
        cancel = Btn("取消", () => operation?.Cancel());
        jobs.Spacing = 4;
        var bottom = Stack(new ScrollViewer { Content = jobs, MaxHeight = 138 }, progress, Pair(status, cancel));
        bottom.Spacing = 6;
        Grid.SetRow(bottom, 2);
        root.Children.Add(bottom);
        AppWindow.Closing += async (_, e) =>
        {
            if (closeApproved || Main.Exiting || !pumping && pending.Count == 0 && incomplete.Count == 0) return;
            e.Cancel = true;
            if (confirmingClose) return;
            confirmingClose = true;
            try
            {
                if (!await Confirm(this, "停止传输并关闭？", "当前任务和等待中的任务将取消，已暂停的文件将无法继续传输。", "停止并关闭")) return;
                closeApproved = true;
                DispatcherQueue.TryEnqueue(Close);
            }
            finally { confirmingClose = false; }
        };
        Closed += async (_, _) =>
        {
            lifetime.Cancel();
            foreach (var job in incomplete.ToArray())
                try { await job.DiscardAsync(); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex.GetType().Name); }
            if (!pumping) sftp?.Dispose();
        };
        Register(this, "Files", 940, 720, 692, 558);
        Buttons();
        Browse(".");
    }

    Button SortButton(string title, int index)
    {
        var button = Btn(title, () => { descending = sort == index && !descending; sort = index; Render(); });
        button.Style = ThemeStyle("SubtleButtonStyle");
        button.FontSize = 13;
        button.Padding = new(4, 0, 4, 0);
        Tip(button, "按" + title + "排序");
        return button;
    }
    void Widths(Grid grid)
    {
        grid.ColumnDefinitions[1].Width = new(sizeWidth);
        grid.ColumnDefinitions[2].Width = new(dateWidth);
    }
    Grid Columns(FrameworkElement name, FrameworkElement size, FrameworkElement modified)
    {
        var grid = new Grid { ColumnSpacing = 12, MinHeight = 30 };
        foreach (var cell in new[] { name, size, modified })
        {
            Grid.SetColumn(cell, grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new());
            grid.Children.Add(cell);
        }
        Widths(grid);
        columns.Add(grid);
        return grid;
    }
    void Buttons()
    {
        download.IsEnabled = selected?.Kind is UnixFileType.RegularFile or UnixFileType.Directory;
        rename.IsEnabled = delete.IsEnabled = selected != null;
    }
    async void Run(Func<CancellationToken, Task> action)
    {
        if (operation != null || lifetime.IsCancellationRequested)
            return;
        using var token = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        operation = token;
        progress.Visibility = Visibility.Visible;
        progress.IsIndeterminate = true;
        progress.Value = 0;
        content.IsHitTestVisible = false;
        items.IsEnabled = path.IsEnabled = false;
        status.Text = "正在处理…";
        cancel.Visibility = Visibility.Visible;
        try
        {
            sftp ??= await client.OpenSftpClientAsync(token.Token);
            await action(token.Token);
            if (status.Text == "正在处理…")
                status.Text = "已取消";
        }
        catch (OperationCanceledException) { status.Text = "已取消"; }
        catch (Exception e) { path.Text = directory; status.Text = e.Message; }
        finally
        {
            operation = null;
            content.IsHitTestVisible = true;
            items.IsEnabled = path.IsEnabled = true;
            progress.Visibility = cancel.Visibility = Visibility.Collapsed;
        }
    }
    void Browse(string remote) => Run(ct => ListAsync(remote, ct));
    async Task ListAsync(string remote, CancellationToken ct)
    {
        var full = await sftp!.GetRealPathAsync(remote, ct);
        var entries = new List<Entry>();
        var files = sftp.GetDirectoryEntriesAsync(full, static (ref SftpFileEntry e) =>
            new Entry(e.FileName.ToString(), e.FileType, e.Length, e.LastWriteTime), new Tmds.Ssh.EnumerationOptions { FollowFileLinks = false, FollowDirectoryLinks = false });
        await foreach (var f in files.WithCancellation(ct))
            if (f.Name is not "." and not ".." && !f.Name.Contains('/'))
                entries.Add(f);
        directory = path.Text = full;
        up.IsEnabled = full != "/";
        ToolTipService.SetToolTip(trail, full);
        crumbs.Children.Clear();
        crumbs.Spacing = 2;
        void Segment(string label, string target)
        {
            var b = Btn(label, () => Browse(target));
            b.Style = ThemeStyle("SubtleButtonStyle");
            b.Padding = new(8, 2, 8, 2);
            if (crumbs.Children.Count > 0) crumbs.Children.Add(Icon("\uE76C", 10));
            crumbs.Children.Add(b);
        }
        Segment("根目录", "/");
        string origin = "";
        foreach (var part in full.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            origin += "/" + part;
            Segment(part, origin);
        }
        trail.DispatcherQueue.TryEnqueue(() => trail.ChangeView(trail.ScrollableWidth, null, null, true));
        listing.Clear();
        listing.AddRange(entries);
        Render();
    }
    void Render()
    {
        items.Items.Clear();
        columns.RemoveRange(1, columns.Count - 1);
        for (int i = 0; i < 3; i++)
            ((Button)columns[0].Children[i]).Content = new[] { "名称", "大小", "修改时间" }[i] +
                (i == sort ? descending ? "  ↓" : "  ↑" : "");
        var entries = listing.OrderByDescending(f => f.Directory);
        Func<Entry, object> key = sort switch { 1 => e => e.Size, 2 => e => e.Modified, _ => e => e.Name };
        foreach (var f in descending ? entries.ThenByDescending(key) : entries.ThenBy(key))
        {
            var name = Text(f.Name);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.TextWrapping = TextWrapping.NoWrap;
            var icon = Icon(f.Directory ? "\uE8B7" : f.Kind == UnixFileType.SymbolicLink ? "\uE71B" :
                Path.GetExtension(f.Name).ToLowerInvariant() switch
                {
                    ".png" or ".jpg" or ".gif" => "\uEB9F",
                    ".sh" or ".py" or ".js" => "\uE943",
                    ".txt" or ".md" or ".log" => "\uE8A5",
                    _ => "\uE7C3"
                });
            if (f.Directory)
                icon.Foreground = Ink(0xE7B952);
            var label = new Grid { ColumnSpacing = 12, ColumnDefinitions = { new ColumnDefinition { Width = new(22) }, new ColumnDefinition() } };
            label.Children.Add(icon);
            Grid.SetColumn(name, 1);
            label.Children.Add(name);
            var row = Columns(label, Text(f.Directory ? "—" : Size(f.Size), 13, true), Text(f.Modified.LocalDateTime.ToString("yyyy-MM-dd HH:mm"), 13, true));
            var item = new ListViewItem { Content = row, Tag = f, HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 44 };
            Tip(item, f.Name);
            var menu = new MenuFlyout();
            void Do(Action action) { items.SelectedItem = item; action(); }
            if (f.Directory) menu.Items.Add(Item("打开", () => Browse(Full(f.Name)), "\uE8B7"));
            if (f.Directory || f.Kind == UnixFileType.RegularFile)
                menu.Items.Add(Item("下载", () => Do(() => Run(Download)), "\uE896"));
            menu.Items.Add(Item("重命名", () => Do(() => Run(ct => Edit(true, ct))), "\uE8AC"));
            menu.Items.Add(Item("删除", () => Do(() => Run(Delete)), "\uE74D"));
            item.ContextFlyout = menu;
            items.Items.Add(item);
        }
        empty.Visibility = Visible(listing.Count == 0);
        status.Text = $"{listing.Count} 个项目";
        Buttons();
    }
    static string Size(long bytes) => bytes < 1024 ? $"{bytes} B" : bytes < 1048576 ? $"{bytes / 1024d:N1} KB" : $"{bytes / 1048576d:N1} MB";
    static void CheckName(string name)
    {
        if (name is "." or ".." or "" || name.Contains('/') || name.Any(char.IsControl))
            throw new IOException("文件名无效。");
    }
    async Task Edit(bool edit, CancellationToken ct)
    {
        var file = selected;
        if (await Input(this, edit ? "重命名" : "新建文件夹", edit ? file!.Name : "") is not { } name)
            return;
        CheckName(name);
        if (edit)
            await sftp!.RenameAsync(Full(file!.Name), Full(name), ct);
        else
            await sftp!.CreateNewDirectoryAsync(Full(name), cancellationToken: ct);
        await ListAsync(directory, ct);
    }
    async Task Delete(CancellationToken ct)
    {
        if (selected is not { } f || !await Confirm(this, "永久删除？", Full(f.Name) + "\n仅允许删除文件、链接或空目录。", "删除"))
            return;
        if (f.Directory)
            await sftp!.DeleteDirectoryAsync(Full(f.Name), cancellationToken: ct);
        else
            await sftp!.DeleteFileAsync(Full(f.Name), ct);
        await ListAsync(directory, ct);
    }
    async Task<string?> Folder()
    {
        var picker = new FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        picker.FileTypeFilter.Add("*");
        return (await picker.PickSingleFolderAsync())?.Path;
    }
    async Task Upload(bool folder)
    {
        if (folder)
        {
            if (await Folder() is { } dir) QueueUpload(dir);
            return;
        }
        var picker = new FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        picker.FileTypeFilter.Add("*");
        foreach (var file in await picker.PickMultipleFilesAsync())
            QueueUpload(file.Path);
    }
    void QueueUpload(string local)
    {
        if (lifetime.IsCancellationRequested) return;
        if (sftp == null) throw new IOException("请先连接到远端文件服务。");
        var name = Path.GetFileName(local);
        CheckName(name);
        Enqueue(new(sftp!, true, local, Full(name), Directory.Exists(local)));
    }
    async Task Download(CancellationToken ct)
    {
        if (selected is not { } f) return;
        SftpTransfer.CheckLocalName(f.Name);
        var ext = Path.GetExtension(f.Name);
        string? local = f.Directory ? await Folder() : await Pick(this, f.Name, ext.Length < 2 ? ".bin" : ext);
        if (local == null || ct.IsCancellationRequested) return;
        if (f.Directory) local = Path.Combine(local, f.Name);
        if (Path.Exists(local)) throw new IOException("目标已存在，请选用新名称。");
        Enqueue(new(sftp!, false, local, Full(f.Name), f.Directory));
        status.Text = "已加入传输列表";
    }
    void Enqueue(SftpTransfer job)
    {
        var row = new Grid { Style = ThemeStyle("SettingRow"), CornerRadius = new(6), Padding = new(10, 4, 10, 4) };
        var cancelWaiting = Btn("取消", () =>
        {
            if (pending.Remove((job, row))) jobs.Children.Remove(row);
        });
        row.Children.Add(Pair(Text(job.Title, 13), Row(Text("等待中", 12, true), cancelWaiting)));
        jobs.Children.Insert(0, row);
        pending.Add((job, row));
        if (!pumping) Pump();
    }

    async void Pump()
    {
        pumping = true;
        try
        {
            while (!lifetime.IsCancellationRequested && pending.Count > 0)
            {
                var (job, row) = pending[0];
                pending.RemoveAt(0);
                using var token = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                bool paused = false;
                var detail = Text("正在准备…", 12, true);
                var title = Text(job.Title, 13);
                title.TextWrapping = TextWrapping.NoWrap;
                title.TextTrimming = TextTrimming.CharacterEllipsis;
                var controls = Row();
                var track = new ProgressBar { Height = 3 };
                row.Children.Clear();
                var info = Stack(title, track, detail);
                info.Spacing = 3;
                row.Children.Add(Pair(info, controls));
                if (!job.Folder)
                    controls.Children.Add(Btn("暂停", () => { paused = true; token.Cancel(); }));
                controls.Children.Add(Btn("取消", () => token.Cancel()));
                long start = Environment.TickCount64, initial = 0;
                var dispatcher = DispatcherQueue;
                bool done = false;
                try
                {
                    await job.RunAsync((name, bytes, total) => dispatcher.TryEnqueue(() =>
                    {
                        if (done) return;
                        if (bytes == 0 || detail.Text == "正在准备…") { initial = bytes; start = Environment.TickCount64; }
                        var rate = (bytes - initial) * 1000 / Math.Max(1, Environment.TickCount64 - start);
                        var eta = rate > 0 ? $"   剩余约 {(total - bytes) / rate} 秒" : "";
                        detail.Text = $"{name}   {Size(bytes)} / {Size(total)}   {Size(rate)}/s{eta}";
                        track.Value = Math.Min(100, bytes * 100d / Math.Max(1, total));
                    }), token.Token);
                    detail.Text = $"已完成  ·  {job.Completed} 个文件";
                    track.Visibility = Visibility.Collapsed;
                }
                catch (OperationCanceledException) { detail.Text = paused ? "已暂停" : "已取消"; }
                catch (Exception ex) { detail.Text = ex.GetBaseException().Message; paused = job.CanResume; }
                done = true;
                controls.Children.Clear();
                async Task Discard()
                {
                    await job.DiscardAsync();
                    incomplete.Remove(job);
                }
                if (paused && job.CanResume && !lifetime.IsCancellationRequested)
                {
                    incomplete.Add(job);
                    controls.Children.Add(Btn("继续", () =>
                    {
                        incomplete.Remove(job);
                        jobs.Children.Remove(row);
                        Enqueue(job);
                    }));
                }
                else
                {
                    try { await Discard(); } catch (Exception ex) { detail.Text = "清理失败  " + ex.Message; }
                }
                controls.Children.Add(Tool("移除任务并清理临时文件", "\uE711", () => _ = Guard(this, async () =>
                {
                    await Discard();
                    jobs.Children.Remove(row);
                })));
            }
        }
        catch (Exception ex) { status.Text = ex.Message; }
        finally
        {
            pumping = false;
            if (lifetime.IsCancellationRequested) sftp?.Dispose();
            else Browse(directory);
        }
    }
}
