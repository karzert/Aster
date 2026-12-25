using System.Text.Json;

namespace Aster;

// Compiled only with -p:DesktopChecks=true. All profiles stay next to the test executable.
public sealed partial class MainWindow
{
    internal static void Log(string message)=>File.AppendAllText(Path.Combine(AppContext.BaseDirectory,"check.log"),DateTime.Now+" "+message+"\n");

    async Task Benchmark()
    {
        var start=System.Diagnostics.Process.GetCurrentProcess().StartTime;
        await Task.Yield();
        var path=Path.Combine(AppContext.BaseDirectory,"bench.txt");
        File.WriteAllText(path,$"start {(DateTime.Now-start).TotalMilliseconds:F0} ms\n");
        async Task Measure(string label)
        {
            await Task.Delay(3000);
            var begin=Sample();
            var watch=System.Diagnostics.Stopwatch.StartNew();
            await Task.Delay(3000);
            var end=Sample();
            double cpu=(end.cpu-begin.cpu)*100/watch.Elapsed.TotalSeconds/Environment.ProcessorCount;
            File.AppendAllText(path,$"{label}: processes={end.count} WS={end.ws/1048576d:F1} MiB private={end.mem/1048576d:F1} MiB CPU={cpu:F3}%\n");
        }
        await Measure("idle");
        for(int n=1;n<=10;n++)
        {
            Open(Local.Single(x=>x.Shell==Shell.Cmd));
            await Task.Delay(380);
            if(n is 1 or 5 or 10)await Measure(n.ToString());
        }
        var terminals = tabs.SelectMany(t => t.Panes).Select(p => new WeakReference(p.Terminal)).ToArray();
        foreach(var t in tabs.ToArray())
        {
            foreach(var p in t.Panes)p.Release();
            Body.Children.Remove(t.Page);
            Tabs.Children.Remove(t.Header);
        }
        active=null;tabs.Clear();HomeSearch();ReclaimRenderers();
        await Measure("released");
        await Measure("settled");
        File.AppendAllText(path, $"retained terminal wrappers: {terminals.Count(w => w.IsAlive)} of {terminals.Length}\n");
        approved=true;
        Close();
    }
    [System.Runtime.InteropServices.DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(nint handle,int info,nint[] buffer,int size,out int len);

    static (int count,long ws,long mem,double cpu) Sample()
    {
        var processes=new List<(int id,int parent,long ws,long mem,double cpu)>();
        foreach(var p in System.Diagnostics.Process.GetProcesses())
        using(p)
        {
            if(!new[]{"Aster","OpenConsole","cmd","conhost"}.Contains(p.ProcessName,StringComparer.OrdinalIgnoreCase))continue;
            try
            {
                var data=new nint[6];
                if(NtQueryInformationProcess(p.Handle,0,data,6*IntPtr.Size,out _)==0)
                    processes.Add((p.Id,(int)data[5],p.WorkingSet64,p.PrivateMemorySize64,p.TotalProcessorTime.TotalSeconds));
            }
            catch(System.ComponentModel.Win32Exception){}
        }
        var ids=new HashSet<int>{Environment.ProcessId};
        while(processes.Where(p=>ids.Contains(p.parent)).Any(p=>ids.Add(p.id))){}
        var tree=processes.Where(p=>ids.Contains(p.id)).ToArray();
        return(tree.Length,tree.Sum(p=>p.ws),tree.Sum(p=>p.mem),tree.Sum(p=>p.cpu));
    }
    void DragHeader(int from, double distance, bool commit = true)
    {
        var button = (TabButton)tabs[from].Header.Children[0];
        tabDrag = button;
        button.StartX = from * (button.ActualWidth + Tabs.Spacing) + 30;
        MoveTabDrag(button.StartX + distance - Strip.HorizontalOffset);
        EndTabDrag(commit);
    }

    async Task CheckTabs()
    {
        static void Verify(bool ok, string description)
        {
            if (!ok) throw new Exception(description);
            Log("PASS " + description);
        }
        static async Task WaitForCapture(string stage)
        {
            await Task.Delay(500);
            Log("capture " + stage);
            for (var i = 0; i < 600 && !File.Exists(Path.Combine(AppContext.BaseDirectory, stage + ".done")); i++)
                await Task.Delay(200);
        }

        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "home.flag")))
        {
            Grid HomeSurface() => (Grid)((ScrollViewer)Home.Children[0]).Content;
            StackPanel HomePanel() => (StackPanel)HomeSurface().Children[0];
            ListView HomeResults() => HomePanel().Children.OfType<ListView>().Single();
            await WaitForCapture("empty");
            var homePanel = HomePanel();
            Log($"home width={HomeSurface().ActualWidth}, content={homePanel.ActualWidth}, height={HomeSurface().ActualHeight}");
            // Layout rounding can shift a border by one physical pixel at fractional DPI.
            double pixel = 1 / Root.XamlRoot.RasterizationScale;
            Verify(Math.Abs(HomeSurface().ActualWidth - 482) <= pixel &&
                   Math.Abs(homePanel.ActualWidth - 440) <= pixel, "compact home dimensions");
            Verify(HomeSurface().Background != null && HomeSurface().BorderThickness.Left == 1, "single native home surface");
            var footer = (Grid)homePanel.Children.Last();
            Verify(footer.Children.OfType<Button>().Count() == 1, "one connection manager action on home");
            var query = ((Grid)homePanel.Children[1]).Children.OfType<TextBox>().Single();
            query.Text = "dev@192.0.2.8:2222";
            await Task.Delay(100);
            Verify(HomeResults().SelectedItem is ListViewItem { Tag: HostProfile { Username: "dev", Port: 2222 } }, "quick SSH address selected");
            query.Text = "";
            await Task.Delay(100);
            Verify(HomeResults().Background is SolidColorBrush emptyBrush && emptyBrush.Color.A == 0, "dark home list blends with session surface without saved hosts");
            Data.Hosts = [new HostProfile { Name = "dev-01", Host = "192.0.2.10", Username = "admin", Favorite = true }];
            Refresh();
            await WaitForCapture("home");
            Verify(HomeResults().Background is SolidColorBrush darkBrush && darkBrush.Color.A == 0, "dark home list blends with session surface with saved host");
            Options.Theme = 2;
            App.Refresh();
            await WaitForCapture("day");
            Verify(HomeResults().Background is SolidColorBrush lightBrush && lightBrush.Color.A == 0, "light home list blends with session surface with saved host");
            Options.Theme = 1;
            Data.Hosts.Clear();
            App.Refresh();
        }
        Command("设置");
        Command("设置");
        await Task.Delay(250);
        Verify(tabs.Count == 1 && App.Windows.Count == 1 && active?.Settings != null, "single settings tab from home");
        Command("关闭标签");
        Verify(tabs.Count == 0 && Home.Visibility == Visibility.Visible, "closing settings restores home");

        Open(Local.First(h => h.Shell == Shell.Cmd));
        var session = active!;
        var terminal = current!.Terminal;
        await Task.Delay(800);
        Command("设置");
        var settings = active!;
        await Task.Delay(500);
        Verify(settings.Header.ActualWidth == 200 && session.Header.ActualWidth == 200, "two 200 DIP tabs");
        DragHeader(0, 4);
        Verify(tabs[0] == session && active == settings, "small pointer motion keeps order");
        double HeaderX(Tab t) => t.Header.TransformToVisual(Tabs).TransformPoint(new(0, 0)).X;
        var before = tabs.Select(HeaderX).ToArray();
        DragHeader(0, 201, false);
        Verify(tabs[0] == session && before.SequenceEqual(tabs.Select(HeaderX)), "cancel restores both header positions");
        DragHeader(0, 202);
        Verify(tabs[1] == session && Tabs.Children[1] == session.Header && active == settings, "background drag keeps settings active");
        DragHeader(0, 202);
        Verify(tabs[0] == session && active == settings && session.Selected!.Terminal == terminal, "moving settings retains local terminal");
        Log($"title {CaptionArea.ActualHeight} DIP, native buttons {AppWindow.TitleBar.Height}px, DPI scale {Root.XamlRoot.RasterizationScale}");
        Verify(Math.Abs(CaptionArea.ActualHeight * Root.XamlRoot.RasterizationScale - AppWindow.TitleBar.Height) <= 1, "native caption matches content height");
        Remember();
        Verify(Data.Workspace.Count == 1 && Data.ActiveTab == 0, "settings excluded from workspace");
        for (int index = 0; index < TerminalScheme.All.Length; index++)
        {
            Select(settings);
            Options.Scheme = index;
            App.Refresh();
            await Task.Delay(120);
            Select(session);
            await Task.Delay(200);
            var expected = Ink(TerminalSettings.Background).Color;
            // Hold focus on the target header before switching, as on pointer press before click.
            var target = (Button)settings.Header.Children[0];
            var control = terminal ?? throw new Exception("No terminal");
            var focused = (control.BackgroundBrush as SolidColorBrush)?.Color;
            int samples = 0;
            Windows.UI.Color? mismatch = null;
            void SampleBackground(object? sender, object args)
            {
                if (control.BackgroundBrush is not SolidColorBrush brush) return;
                samples++;
                if (brush.Color != expected) mismatch ??= brush.Color;
            }
            CompositionTarget.Rendering += SampleBackground;
            try
            {
                SampleBackground(null, EventArgs.Empty);
                if (!target.Focus(FocusState.Programmatic)) throw new Exception("Cannot focus settings header");
                await Task.Delay(200);
                SampleBackground(null, EventArgs.Empty);
            }
            finally { CompositionTarget.Rendering -= SampleBackground; }
            Log($"scheme {index} expected={expected} before={focused} after={(control.BackgroundBrush as SolidColorBrush)?.Color} samples={samples} mismatch={mismatch?.ToString() ?? "none"}");
            Verify(focused == expected && samples >= 2 && mismatch == null && control.FocusState == FocusState.Unfocused, $"scheme {index} native background on focus loss");
            Verify(session.Header.RequestedTheme == TerminalSettings.Theme && session.Selected!.View.RequestedTheme == TerminalSettings.Theme && session.Selected.Terminal == terminal, $"scheme {index} matches tab and pane, retains terminal");
        }
        Options.Scheme = 0;
        App.Refresh();
        Select(settings);
        await WaitForCapture("settings");
        var appearance = (StackPanel)((Grid)((ScrollViewer)settings.Page.Children[1]).Content).Children[0];
        var materialBox = (ComboBox)((Grid)appearance.Children[2]).Children[1];
        var opacityRow = (Grid)appearance.Children[3];
        var controls = (StackPanel)opacityRow.Children[1];
        var slider = (Slider)controls.Children[0];
        var percent = (TextBlock)controls.Children[1];
        Verify(slider.Value == 50 && percent.Text == "50%" && opacityRow.Visibility == Visibility.Visible, "default acrylic transparency");
        var originalBackdrop = acrylic;
        foreach (int value in new[] { 0, 100, 73 })
        {
            slider.Value = value;
            await Task.Delay(100);
            Verify(Options.TabBarTransparency == value && percent.Text == $"{value}%" && originalBackdrop == acrylic &&
                   (acrylic == null || Math.Abs(acrylic.TintOpacity - (100 - value) / 100f) < .001) &&
                   session.Selected!.Terminal == terminal, $"live tab transparency {value}% without replacing backdrop or session");
        }
        await Task.Delay(700);
        Verify((await ProfileStore.ReadAsync(Store.FileName)).Settings.TabBarTransparency == 73, "slider saves last value to disk");
        foreach (int index in new[] { 1, 2, 3, 0 })
        {
            materialBox.SelectedIndex = index;
            await Task.Delay(150);
            Verify(opacityRow.Visibility == Visible(index == 0) && slider.Value == 73, $"material {index} slider visibility and retention");
        }
        slider.Value = 50;

        var navigation = (ListView)((StackPanel)((ScrollViewer)settings.Page.Children[0]).Content).Children[1];
        navigation.SelectedIndex = 1;
        await WaitForCapture("options");
        for (int page = 2; page < navigation.Items.Count; page++)
        {
            navigation.SelectedIndex = page;
            await Task.Delay(100);
            if (page == 2) await WaitForCapture("connection");
        }
        Verify(navigation.SelectedIndex == 5, "all six settings categories opened");
        Select(session);
        Command("设置");
        Verify(active == settings && tabs.Count == 2 && navigation.SelectedIndex == 5, "settings reused with navigation state");
        await WaitForCapture("about");
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "update.flag")))
        {
            var body = (StackPanel)((Grid)((ScrollViewer)settings.Page.Children[1]).Content).Children[0];
            var update = body.Children.OfType<Grid>().SelectMany(g => g.Children.OfType<Button>())
                .Single(b => b.Content as string == "检查更新");
            var detail = (StackPanel)((Grid)update.Parent).Children[0];
            var status = (TextBlock)detail.Children[1];
            var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(update);
            ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer).Invoke();
            for (int i = 0; i < 350 && status.Text != "当前已是最新版本"; i++)
            {
                await Task.Delay(100);
                if (i > 5 && update.Content as string == "检查更新") break;
            }
            Log("Online update: " + status.Text);
            await Task.Delay(300);
            await CaptureSurface(Root, "update.jpg");
            Verify(status.Text == "当前已是最新版本", "online update button queries public releases");
        }
        Select(session);
        await WaitForCapture("terminal");
        for (int i = 0; i < 10; i++)
        {
            var tab = CreateTab();
            AddPane(tab, Local[0], false);
            LayoutPanes(tab);
            UpdateTab(tab);
            if (i == 3)
                Verify(tabs.All(t => t.Header.Width is > 100 and < 200), "intermediate tab widths");
        }
        await Task.Delay(300);
        Verify(tabs.All(t => t.Header.Width == 100) && Strip.ScrollableWidth > 0, "overflow scrolls at 100 DIP");
        DragHeader(0, 2000);
        Verify(tabs[^1] == session && Tabs.Children.Last() == session.Header && current?.Terminal == terminal, "move active tab to overflow end");
        DragHeader(tabs.Count - 1, -2000);
        Verify(tabs[0] == session && tabs.Select(t => t.Header).SequenceEqual(Tabs.Children.OfType<Grid>()), "restore first position and visual order");
        await CloseTabs(tabs.Skip(2).ToArray());
        Verify(tabs.All(t => t.Header.Width == 200), "width returns to 200 DIP after closing tabs");
        Select(settings);
        foreach (var material in new[] { 0, 1, 2, 3, 0 })
        {
            Options.Material = material;
            foreach (var theme in new[] { 1, 2 })
            {
                Options.Theme = theme;
                App.Refresh();
                await Task.Delay(250);
                Verify(Root.ActualTheme == (theme == 1 ? ElementTheme.Dark : ElementTheme.Light), $"material {material}, theme {theme}");
                if (material == 0 && Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported())
                    Verify(acrylic != null && acrylicState.Theme == (theme == 1 ? Microsoft.UI.Composition.SystemBackdrops.SystemBackdropTheme.Dark : Microsoft.UI.Composition.SystemBackdrops.SystemBackdropTheme.Light), $"tab strip acrylic attached, theme {theme}");
                Verify(CaptionArea.Background is SolidColorBrush caption && caption.Color.A == 0 &&
                       Body.Background is SolidColorBrush surface && surface.Color.A == 255,
                       $"transparent caption and opaque content, material {material}, theme {theme}");
            }
        }
        navigation.SelectedIndex = 0;
        await WaitForCapture("light");
        Command("关闭标签");
        Verify(active == session && current?.Terminal == terminal && terminal != null, "close returns to live session");
        session.Selected!.Release();
        approved = true;
        Close();
    }

    async Task CheckHistory()
    {
        static void Verify(bool ok, string name)
        {
            if (!ok) throw new Exception(name);
            Log("PASS " + name);
        }
        Options.History = 1_000_000;
        var tab = CreateTab("历史记录测试");
        var host = Local.First(h => h.Shell == Shell.Cmd);
        AddPane(tab, host, false);
        var pane = tab.Selected!;
        pane.View.Children.Clear();
        LayoutPanes(tab);
        var conn = new HistoryReplay();
        var settings = new TerminalSettings();
        var terminal = new Microsoft.Terminal.Control.TermControl(settings, settings, conn)
        {
            OwningHwnd = (ulong)WinRT.Interop.WindowNative.GetWindowHandle(this)
        };
        pane.Terminal = terminal;
        pane.Connection = conn;
        pane.Capacity = Options.History;
        var history = pane.History = new HistoryViewport(terminal, conn, pane.Capacity);
        pane.View.Children.Add(history.Root);
        Select(tab);
        await Task.Delay(800);
        Verify(terminal.ViewHeight > 0, "native viewport initialized");
        var baseline = Sample();
        const int count = 1000500;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await Task.Run(() =>
        {
            var output = new System.Text.StringBuilder();
            for(int n = 0; n < count; n++)
            {
                output.Append("row-").Append(n.ToString("D7")).Append("   \e[92mINFO\e[39m   Aster history test  中文\r\n");
                if (output.Length >= 16000)
                {
                    conn.Feed(output.ToString().ToCharArray());
                    output.Clear();
                }
            }
            conn.Feed(output.ToString().ToCharArray());
        });
        Log($"feed {count} in {clock.ElapsedMilliseconds} ms");
        await Task.Delay(1000);
        history.Sync();
        var after = Sample();
        var (first, end) = history.Log.Range;
        long edge = end - first + 1 - terminal.BufferHeight;
        Log($"rows {first}..{end}, buffer={terminal.BufferHeight}, height={terminal.ViewHeight}, offset={terminal.ScrollOffset}, edge={edge}, cell={terminal.CharacterDimensions.Width}, width={terminal.ActualWidth}");
        Log($"process tree WS before {baseline.ws/1048576d:F1} MiB after {after.ws/1048576d:F1} MiB, private before {baseline.mem/1048576d:F1} MiB after {after.mem/1048576d:F1} MiB");
        Verify(end == count && edge == 968000, "million rows including native 32000 boundary");
        foreach(long top in new[] {edge + 1, edge, edge - 1, edge - 4, edge - 255, edge - 257, 0L, 1L, 500000L, edge - 1, edge, edge + 1})
        {
            history.Jump(top);
            await Task.Delay(180);
            var control = history.Display;
            var lines = control.ReadEntireBuffer().Split('\n');
            var actual = control.ScrollOffset < lines.Length ? lines[control.ScrollOffset].TrimEnd() : "";
            Log($"top={top}, nativeOffset={control.ScrollOffset}, rows={lines.Length}, view={control.ViewHeight}, first={actual}");
            Verify(actual.StartsWith($"row-{first+top:D7} "), "visible row " + top);
            for (int i=1; i<control.ViewHeight; i++)
                if (!lines[control.ScrollOffset+i].StartsWith($"row-{first+top+i:D7} "))
                    throw new Exception($"Unexpected row at {top} + {i}");
            if (top == 500000 && File.Exists(Path.Combine(AppContext.BaseDirectory,"capture-history.flag")))
            {
                Log("capture archive");
                for(int i=0;i<400 && !File.Exists(Path.Combine(AppContext.BaseDirectory,"archive.done"));i++)
                    await Task.Delay(200);
            }
        }
        history.Jump(edge);
        for (int i = 0; i < 12; i++)
        {
            var up = i < 6;
            history.ScrollWheel(up ? 120 : -120);
            await Task.Delay(40);
            var display = history.Display;
            var expected = first + edge - 3 * (up ? i + 1 : 11 - i);
            if (!display.ReadEntireBuffer().Split('\n')[display.ScrollOffset].StartsWith($"row-{expected:D7} "))
                throw new Exception($"Unexpected wheel row at step {i}");
        }
        Verify(!history.Reviewing, "12 wheel deltas across native boundary and back");
        history.Jump(1000);
        await Task.Delay(150);
        conn.Feed("additional output\r\n".ToCharArray());
        await Task.Delay(150);
        Verify(history.Display.ReadEntireBuffer().StartsWith($"row-{first+1000:D7} "), "stable while output continues");
        history.Jump(0);
        await Task.Delay(120);
        Verify(history.Reviewing, "reviewing disk history");
        history.Jump(long.MaxValue);
        Verify(!history.Reviewing && history.Display == terminal, "return to live");
        history.Clear();
        Verify(history.Log.Range.First == history.Log.Range.End, "clear archived rows");
        pane.Release();
        Log("history finished");
        approved = true;
        Close();
    }

    // Run twice against the same temporary Tests/loopback.py fixture. The second
    // launch exercises profile loading and startup before CheckDesktop is called.
    async Task CheckWorkspace()
    {
        static void Check(bool ok, string text)
        {
            if (!ok) throw new Exception(text);
            Log("PASS " + text);
        }
        static bool Offline(Tab t) => t.StartOnSelect && t.Page.Children.Count == 0 &&
            t.Panes.All(p => p.Terminal == null && p.Connection == null && p.History == null);

        static async Task WaitForSsh(Pane pane)
        {
            for (int i = 0; i < 120; i++)
            {
                if (pane.Connection is SshConnection { Client: not null } &&
                    pane.Terminal!.ReadEntireBuffer().Contains("本机隔离测试")) return;
                await Task.Delay(100);
            }
            throw new Exception("SSH output missing " + (pane.Connection as SshConnection)?.Error);
        }
        async Task Capture(string stage)
        {
            if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "capture.flag")) ||
                File.Exists(Path.Combine(AppContext.BaseDirectory, stage + ".done"))) return;
            Activate();
            await Task.Delay(550);
            Log("capture " + stage);
            for (int i = 0; i < 300 && !File.Exists(Path.Combine(AppContext.BaseDirectory, stage + ".done")); i++)
                await Task.Delay(200);
        }

        if (Data.Hosts.Count == 0)
        {
            var config = Path.Combine(AppContext.BaseDirectory, "..", "ui-server.json");
            using var file = JsonDocument.Parse(await File.ReadAllTextAsync(config));
            var server = file.RootElement;
            var host = new HostProfile
            {
                Name = "开发环境", Username = "tester", Host = "127.0.0.1", Port = server.GetProperty("port").GetInt32(),
                AuthType = Auth.PrivateKey, CredentialId = Guid.NewGuid(),
                PrivateKeyPath = Path.Combine(server.GetProperty("root").GetString()!, "localkey")
            };
            var trust = new Dictionary<string, string>
            {
                [$"[127.0.0.1]:{host.Port}"] = "ssh-ed25519  " + server.GetProperty("fingerprint").GetString()
            };
            await File.WriteAllTextAsync(Path.Combine(Store.Folder, "trusted-hosts.json"), JsonSerializer.Serialize(trust));
            await Store.SaveSecretAsync(host, "");
            Data.Hosts = [host];
            var local = Local.Single(h => h.Shell == Shell.Cmd);
            Data.Workspace = [new([Guid.NewGuid()], null, true, 0), new([host.Id], null, true, 0)];
            Data.ActiveTab = 0;
            Options.Restore = false;
            RestoreLayout();
            Check(tabs.Count == 0, "restore disabled");
            Options.Restore = true;
            RestoreLayout();
            Check(active == null && tabs.Count == 1 && Offline(tabs[0]), "missing selected tab does not connect another host");
            Command("设置");
            Command("关闭标签");
            Check(active == null && Offline(tabs[0]), "closing settings from home does not start a fallback connection");
            await CloseTabs([tabs[0]]);
            Data.Workspace = [new([host.Id], null, true, 0), new([local.Id], null, true, 0),
                new([host.Id, local.Id], "联合调试", true, 0, new(-1, true, .6, new(0), new(1)))];
            Data.ActiveTab = 0;
            RestoreLayout(activateLast: false);
            Check(active == null && tabs.All(Offline), "import does not start sessions");
            Select(tabs[0]);
            await WaitForSsh(current!);
            var connected = current!.Connection;
            var dormant = tabs[2];
            DragHeader(2, -1000);
            Check(tabs[0] == dormant && Offline(dormant) && current.Connection == connected, "dragging dormant split does not connect");
            DragHeader(0, 1000);
            DragHeader(0, tabs[0].Header.ActualWidth + Tabs.Spacing);
            Check(active == tabs[1] && current.Connection == connected && Data.ActiveTab == 1, "dragged SSH retains connection and updates restore index");
            Command("设置");
            Remember();
            Check(Data.ActiveTab == 1 && Data.Workspace.Count == 3, "last session remembered behind settings");
            await Store.SaveAsync();
            return;
        }

        Check(tabs.Count == 3 && active == tabs[1], "selected tab restored on process restart");
        var original = current!;
        await WaitForSsh(original);
        var ssh = original.Connection;
        Check(Offline(tabs[0]) && Offline(tabs[2]), "only active SSH connected and rendered");
        Refresh();
        Check(Offline(tabs[2]), "refresh leaves background split dormant");
        await Capture("resume");
        Shortcut(Windows.System.VirtualKey.Tab, Windows.System.VirtualKeyModifiers.Control);
        var split = tabs[2];
        await WaitForSsh(split.Panes[0]);
        Check(active == split && split.Selected == split.Panes[0] && split.Tree.Ratio == .6, "Ctrl+Tab restores split and focused pane");
        Check(split.Panes[1].Live && split.Panes[1].Terminal != null && Offline(tabs[0]), "split starts together, other tab remains dormant");
        await Capture("resume-split");
        var splitSession = split.Panes[0].Connection;
        Select(tabs[1]);
        Select(split);
        Check(original.Connection == ssh && split.Panes[0].Connection == splitSession, "switching reuses both sessions");
        var remote = split.Panes[0];
        var link = (SshConnection)remote.Connection!;
        var beforeDrop = link.Client;
        var localSession = split.Panes[1].Connection;
        var terminal = remote.Terminal!;
        var history = remote.History;
        static async Task WaitUntil(Func<bool> ready, string stage)
        {
            for (int i = 0; i < 200; i++)
            {
                if (ready()) return;
                await Task.Delay(50);
            }
            throw new Exception("Timeout: " + stage);
        }

        terminal.SendInput("marker-before-drop\r");
        await WaitUntil(() => terminal.ReadEntireBuffer().Contains("marker-before-drop"), "pre-drop output");
        terminal.SendInput("aster-test-drop\r");
        await WaitUntil(() => !remote.Live, "forced disconnect");
        Log($"disconnected state={link.State}, error={link.Error}, retry={link.CanReconnect}");
        Check(link.CanReconnect && link.Client == null, "network loss eligible for reconnect");
        Select(split);
        await Task.Delay(350);
        Check(link.Client == null && link.CanReconnect, "no retry on same tab");
        Select(tabs[1]);
        link.WriteInput("must-not-replay\r".ToCharArray());
        await Task.Delay(300);
        Check(link.Client == null, "no background retry");
        Select(split);
        Select(tabs[1]);
        Select(split);
        await WaitForSsh(remote);
        await WaitUntil(() => terminal.ReadEntireBuffer().Contains("SSH 已重新连接"), "reconnect marker");
        Check(link.Client != beforeDrop && link.Client != null && split.Panes[1].Connection == localSession,
            "switch reconnects only disconnected SSH");
        terminal.SendInput("marker-after-drop\r");
        await WaitUntil(() => terminal.ReadEntireBuffer().Contains("marker-after-drop"), "input after reconnect");
        var output = terminal.ReadEntireBuffer();
        Check(output.Contains("marker-before-drop") && history == remote.History, "retains terminal output and history");
        Check(!output.Contains("must-not-replay") && output.Split("SSH 已重新连接").Length == 2,
            "no queued input replay or duplicate reconnect");
        Check(!remote.View.Children.OfType<InfoBar>().Any(), "connection notice cleared");
        await Capture("reconnect");

        terminal.SendInput("exit\r");
        await WaitUntil(() => !remote.Live, "normal shell exit");
        Select(tabs[1]);
        Select(split);
        Check(!remote.Live && !link.CanReconnect, "normal exit stays closed");
        original.Terminal!.SendInput("aster-test-drop\r");
        await WaitUntil(() => !original.Live, "inactive SSH dropped");
        var savedHost = Data.Hosts[0];
        Data.Hosts[0] = savedHost with { Port = 1 };
        Check(!CanResume(original), "edited host excluded");
        Data.Hosts.Clear();
        Check(!CanResume(original), "deleted host excluded");
        Data.Hosts.Add(savedHost);
        var deny = Path.Combine(Path.GetDirectoryName(savedHost.PrivateKeyPath)!, "reject");
        await File.WriteAllTextAsync(deny, "");
        Select(tabs[1]);
        await WaitUntil(() => !original.Live, "failed authentication");
        File.Delete(deny);
        Select(split);
        Select(tabs[1]);
        Check(!original.Live && !CanResume(original) && ((SshConnection)original.Connection!).Error != null,
            "failed authentication not retried");
        Select(split);
        await CloseTabs([tabs[0]]);
        Check(active == split && tabs.Count == 2, "closing a dormant tab keeps active session");
        Command("设置");
        Remember();
        Check(Data.ActiveTab == 1 && Data.Workspace[1].Focus == 0, "new active tab and focus saved after reindexing");

        // The isolated SSH fixture and desktop test share a random, single-run password.
        var initial = Environment.GetEnvironmentVariable("ASTER_UI_FIXTURE_SECRET");
        if (string.IsNullOrEmpty(initial)) return;
        var passwordHost = savedHost with
        {
            Id = Guid.NewGuid(), CredentialId = Guid.NewGuid(), Name = "改密测试",
            AuthType = Auth.Password, PrivateKeyPath = ""
        };
        await Store.SaveSecretAsync(passwordHost, initial);
        await Store.SaveHostsAsync([savedHost, passwordHost]);
        Open(passwordHost);
        var passwordTab = active!;
        var pane = current!;
        await WaitForSsh(pane);
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(deny)!, "rotate"), "");
        async Task DropAndReturn()
        {
            pane.Terminal!.SendInput("aster-test-drop\r");
            await WaitUntil(() => CanResume(pane), "password session disconnected");
            Select(split);
            Select(passwordTab);
        }
        await DropAndReturn();
        await WaitUntil(() => FocusManager.GetFocusedElement(Root.XamlRoot) is PasswordBox, "password retry dialog");
        var box = (PasswordBox)FocusManager.GetFocusedElement(Root.XamlRoot);
        var panel = (StackPanel)box.Parent;
        Check(box.Password.Length == 0 && panel.Children.OfType<CheckBox>().Single().IsChecked == true,
            "tab reconnect prompts with blank password and update checked");
        static Button? FindPrimary(DependencyObject node)
        {
            if (node is Button { Name: "PrimaryButton" } primary) return primary;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                if (FindPrimary(VisualTreeHelper.GetChild(node, i)) is Button found) return found;
            return null;
        }
        DependencyObject surface = panel;
        while (VisualTreeHelper.GetParent(surface) is FrameworkElement parent && parent.ActualWidth < Root.ActualWidth)
            surface = parent;
        var button = FindPrimary(surface) ?? throw new Exception("Missing primary button");
        box.Password = initial + "-changed";
        var peer = new Microsoft.UI.Xaml.Automation.Peers.ButtonAutomationPeer(button);
        ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer).Invoke();
        await WaitForSsh(pane);
        Check(box.Password.Length == 0 && pane.Host != passwordHost &&
            await Store.ReadSecretAsync(pane.Host) == initial + "-changed", "dialog submission updates live pane and vault");
        await DropAndReturn();
        await WaitForSsh(pane);
        Check(FocusManager.GetFocusedElement(Root.XamlRoot) is not PasswordBox, "next tab reconnect uses new password");
    }

    async Task CheckPasswordDialog()
    {
        var host = new HostProfile { Name = "开发环境", Host = "192.0.2.121", Username = "root" };
        Data.Hosts = [host];
        var tab = CreateTab();
        AddPane(tab, host, false);
        LayoutPanes(tab);
        Select(tab);
        await Task.Delay(300);
        async Task CheckPrompt(HostProfile target, bool expected, bool retry = false)
        {
            using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var prompt = PromptSecret(target, retry, cancel.Token);
            await Task.Delay(650);
            if (FocusManager.GetFocusedElement(Root.XamlRoot) is not PasswordBox box ||
                box.Parent is not StackPanel panel) throw new Exception("Input focus");
            var option = panel.Children.OfType<CheckBox>().SingleOrDefault();
            if ((option != null) != expected || (option != null && option.IsChecked != retry))
                throw new Exception("Unexpected remember option");
            if (expected)
            {
                if (panel.Children.Last() != option || option!.Content.ToString() != (retry ? "更新已保存的密码" : "保存密码"))
                    throw new Exception("Remember placement");
                if (retry && !panel.Children.OfType<TextBlock>().Any(t => t.Text.Contains("未通过验证")))
                    throw new Exception("Missing rejection message");
                Log(retry ? "PASS rejected password prompts for replacement with update checked" :
                    "PASS saved host has unchecked option below focused password");
                // Capture the native dialog surface only. This offline fixture has no login input.
                FrameworkElement surface = panel;
                while (VisualTreeHelper.GetParent(surface) is FrameworkElement parent &&
                       parent.ActualWidth < Root.ActualWidth)
                    surface = parent;
                if (box.Password.Length != 0 || surface.ActualWidth <= panel.ActualWidth)
                    throw new Exception("Unexpected dialog surface");
                await CaptureSurface(surface, retry ? "password-update.jpg" : "password.jpg");
            }
            else Log("PASS no save option for " + (target.AuthType == Auth.Password ? "temporary login" : "key passphrase"));
            cancel.Cancel();
            try { await prompt; throw new Exception("Cancellation ignored"); }
            catch (OperationCanceledException) { Log("PASS dismissed without saving"); }
        }
        await CheckPrompt(host, true);
        var saved = host with { CredentialId = Guid.NewGuid() };
        Data.Hosts = [saved];
        await CheckPrompt(saved, true, true);
        await CheckPrompt(host with { Id = Guid.NewGuid() }, false);
        var key = host with { AuthType = Auth.PrivateKey };
        Data.Hosts = [key];
        await CheckPrompt(key, false);
    }

    static async Task CaptureSurface(FrameworkElement surface, string name)
    {
        var image = new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();
        await image.RenderAsync(surface);
        var pixels = await image.GetPixelsAsync();
        var bytes = new byte[pixels.Length];
        using var reader = global::Windows.Storage.Streams.DataReader.FromBuffer(pixels);
        reader.ReadBytes(bytes);
        using var file = File.Create(Path.Combine(AppContext.BaseDirectory, name));
        using var stream = file.AsRandomAccessStream();
        var encoder = await global::Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(
            global::Windows.Graphics.Imaging.BitmapEncoder.JpegEncoderId, stream);
        encoder.SetPixelData(global::Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
            global::Windows.Graphics.Imaging.BitmapAlphaMode.Ignore, (uint)image.PixelWidth,
            (uint)image.PixelHeight, 96, 96, bytes);
        await encoder.FlushAsync();
    }

    internal async void CheckDesktop()
    {
        Log("ready "+Store.Folder);
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "password.flag")))
        {
            try { await CheckPasswordDialog(); }
            catch (Exception ex) { Log("FAILED " + ex); Environment.ExitCode = 1; }
            approved = true;
            Close();
            return;
        }
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "workspace.flag")))
        {
            try { await CheckWorkspace(); }
            catch (Exception ex) { Log("FAILED " + ex); Environment.ExitCode = 1; }
            approved = true;
            foreach (var pane in tabs.SelectMany(t => t.Panes)) pane.Release();
            Close();
            return;
        }
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "history.flag")))
        {
            try { await CheckHistory(); }
            catch (Exception ex) { Log("FAILED " + ex); Environment.ExitCode = 1; approved = true; Close(); }
            return;
        }
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "tabs.flag")))
        {
            try { await CheckTabs(); }
            catch (Exception ex) { Log("FAILED " + ex); Environment.ExitCode = 1; approved = true; Close(); }
            return;
        }
        if(File.Exists(Path.Combine(AppContext.BaseDirectory,"bench.flag")))
        {
            await Benchmark();
            return;
        }
        await Task.Delay(500);
        var colors = File.Exists(Path.Combine(AppContext.BaseDirectory, "colors.flag"));
        var cfg=Path.Combine(AppContext.BaseDirectory,"..",colors ? "aster-server.json" : "ui-server.json");
        if (colors) Options.Scheme = 2;
        if(!File.Exists(cfg)||File.Exists(Path.ChangeExtension(cfg,"stop")))return;
        var server=JsonDocument.Parse(File.ReadAllText(cfg)).RootElement;
        var profile=new HostProfile
        {
            Name="本机测试",Username="tester",Host="127.0.0.1",Port=server.GetProperty("port").GetInt32(),
            AuthType=Auth.PrivateKey,PrivateKeyPath=Path.Combine(server.GetProperty("root").GetString()!,"localkey"),
            Favorite=true,Group="开发/本机"
        };
        Data.Hosts = [profile];
        var fingerprint = server.GetProperty("fingerprint").GetString();
        var trust = new Dictionary<string, string> { [$"[127.0.0.1]:{profile.Port}"] = "ssh-ed25519  " + fingerprint };
        await File.WriteAllTextAsync(Path.Combine(Store.Folder, "trusted-hosts.json"), JsonSerializer.Serialize(trust));
        Data.Tunnels = [new(profile.Id,ForwardKind.Socks,"127.0.0.1",1080,"",0)];
        Open(profile,"");
        Log("SSH requested");
        for(int i=0;i<120 && current?.Connection?.State is Microsoft.Terminal.TerminalConnection.ConnectionState.Connecting or Microsoft.Terminal.TerminalConnection.ConnectionState.NotConnected;i++)
            await Task.Delay(500);
        Log("SSH "+current?.Connection?.State+" "+(current?.Connection as SshConnection)?.Error);
        if (current?.Connection is not SshConnection { Client: not null }) return;
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "zmodem.flag")))
        {
            try
            {
                var ssh = (SshConnection)current.Connection;
                var local = Path.Combine(Store.Folder, "sample.bin");
                byte[] data = new byte[256 * 1024];
                new Random(42).NextBytes(data);
                File.WriteAllBytes(local, data);
                if (File.Exists(Path.Combine(AppContext.BaseDirectory, "picker.flag")))
                {
                    foreach (var name in new string?[] { null, "sample.bin", "sample.bin" })
                    {
                        bool batch = name != null && !File.Exists(local);
                        Log("picker " + (name == null ? "upload" : batch ? "folder" : "save"));
                        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        try
                        {
                            if ((await ChooseTransfer(name, batch, cancellation.Token)).Length != 0)
                                throw new Exception("unexpected selection");
                        }
                        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                        Log("PASS picker canceled");
                        if (name != null) File.Delete(local);
                    }
                    return;
                }
                var modem = ssh.TestModem;
                modem.Choose = (_, _, _) => Task.FromResult(new[] { local });
                async Task WaitOutput(string text)
                {
                    for (int i = 0; i < 150; i++)
                    {
                        if (current.Terminal!.ReadEntireBuffer().Contains(text)) return;
                        await Task.Delay(100);
                    }
                    throw new Exception("Missing output " + text);
                }
                var report = modem.Progress!;
                modem.Progress = (name, done, total) =>
                {
                    if (done < 0) Log("transfer " + name);
                    report(name, done, total);
                };
                await WaitOutput("测试就绪");
                var pane = current!;
                var viewport = (FrameworkElement?)pane.History?.Root ?? pane.Terminal!;
                var height = viewport.ActualHeight;
                modem.Progress!("sample.bin", 1024 * 1024, 100 * 1024 * 1024);
                await Task.Delay(500);
                modem.Progress!("sample.bin", 50 * 1024 * 1024, 100 * 1024 * 1024);
                await Task.Delay(250);
                var progress = pane.View.Children.OfType<Grid>().Single(g => Grid.GetRow(g) == 1);
                var top = progress.TransformToVisual(pane.View).TransformPoint(new(0, 0)).Y;
                if (top < viewport.ActualHeight - 1 || viewport.ActualHeight >= height || progress.ActualHeight == 0)
                    throw new Exception("transfer overlaps terminal");
                Log("PASS transfer panel below terminal");
                foreach (var index in new[] { 0, 6, 0 })
                {
                    Options.Scheme = index;
                    App.Refresh();
                    await Task.Delay(250);
                    var color = ((SolidColorBrush)progress.Background).Color;
                    if ((color.R > 128) != TerminalSettings.Scheme.Light)
                        throw new Exception("transfer background mismatch");
                    await CaptureSurface(progress, $"progress-{index}.jpg");
                }
                Log("PASS transfer follows terminal theme");
                modem.Progress!("传输完成", -1, 0);
                await Task.Delay(250);
                await CaptureSurface(progress, "completed.jpg");
                await Task.Delay(2550);
                if (Math.Abs(viewport.ActualHeight - height) > 1 || pane.View.Children.Contains(progress))
                    throw new Exception("terminal height not restored");
                Log("PASS terminal height restored");
                foreach (var command in new[] { "rz", "sz" })
                {
                    if (command == "sz") File.Delete(local);
                    ssh.WriteInput((command + "\n").ToCharArray());
                    var remote = Path.Combine(server.GetProperty("root").GetString()!, "sample.bin");
                    for (int i = 0; i < 150 && !File.Exists(remote); i++) await Task.Delay(100);
                    for (int i = 0; i < 150 && (modem.Busy || !File.Exists(local)); i++) await Task.Delay(100);
                    if (!File.ReadAllBytes(local).SequenceEqual(data) || !File.ReadAllBytes(remote).SequenceEqual(data))
                        throw new Exception("file mismatch");
                    ssh.WriteInput(("prompt-" + command + "\n").ToCharArray());
                    await WaitOutput("prompt-" + command);
                    Log("PASS SSH " + command + " and terminal recovery");
                }
            }
            catch (Exception ex) { Log("FAILED " + ex); Environment.ExitCode = 1; }
            finally
            {
                approved = true;
                current?.Release();
                Close();
            }
            return;
        }
        async Task WaitFor(string checkpoint)
        {
            var flag = Path.Combine(AppContext.BaseDirectory, checkpoint + ".flag");
            for (int i = 0; i < 1200 && !File.Exists(flag); i++)
                await Task.Delay(250);
        }
        if (colors)
        {
            if (File.Exists(Path.Combine(AppContext.BaseDirectory, "history-ssh.flag")))
            {
                try
                {
                    var history = current.History!;
                    for(int i=0;i<300 && history.Log.Range.End < 40009;i++) await Task.Delay(100);
                    await Task.Delay(300);
                    history.Sync();
                    var (first,end) = history.Log.Range;
                    long edge = end + 1 - first - current.Terminal!.BufferHeight;
                    Log($"SSH range {first}..{end}, edge {edge}");
                    if (first != 0 || end != 40009) throw new Exception("SSH row count");
                    foreach(long top in new[]{ edge, edge-1, 9L, edge-2, edge+2 })
                    {
                        history.Jump(top);
                        await Task.Delay(220);
                        var display = history.Display;
                        var rows = display.ReadEntireBuffer().Split('\n');
                        for (int n=0;n<display.ViewHeight;n++)
                            if (!rows[n+display.ScrollOffset].StartsWith($"ssh-row-{top+n-9:D5} "))
                                throw new Exception($"Wrong SSH row at {top}+{n}: {rows[n+display.ScrollOffset]}");
                        Log($"PASS SSH screen at {top}");
                    }
                    history.Jump(0);
                    await Task.Delay(250);
                    if (!history.Display.ReadEntireBuffer().StartsWith("SSH")) throw new Exception("SSH first line");
                    Log("PASS SSH oldest row");
                }
                catch (Exception ex) { Log("FAILED " + ex); Environment.ExitCode = 1; }
            }
            else await WaitFor("stop");
            foreach (var pane in tabs.SelectMany(t => t.Panes)) pane.Release();
            approved = true;
            Close();
            return;
        }
        await WaitFor("windows");
        Command("文件传输");
        Command("SSH 隧道");
        Manage();
        Command("设置");
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "accept.flag")))
        {
            try
            {
                var files = App.Windows.OfType<FilesWindow>().Single();
                var tunnels = App.Windows.OfType<TunnelsWindow>().Single();
                var hosts = App.Windows.OfType<ConnectionManager>().Single();
                await hosts.CheckEditor();
                await files.CheckTransfers();
                await tunnels.CheckRules();
                Select(tabs.First(t => t.Settings == null));
                Command("文件传输");
                Command("SSH 隧道");
                if (App.Windows.Count != 4) throw new Exception("Duplicate tool windows");
                Log("PASS one tool window per live SSH connection");
                Command("设置");
                var settingPage = active!.Page;
                var nav = (ListView)((StackPanel)((ScrollViewer)settingPage.Children[0]).Content).Children[1];
                nav.SelectedIndex = 1;
                await Task.Delay(100);
                nav.SelectedIndex = 0;
                var dimensions = (Grid)hosts.Content;
                Log("PASS host editor width " + dimensions.ColumnDefinitions[2].ActualWidth);
            }
            catch (Exception ex)
            {
                Log("FAILED " + ex);
                Environment.ExitCode = 1;
            }
        }
        Log("tools ready");
        await WaitFor("panes");
        foreach (var child in App.Windows.Where(w => w != this).ToArray()) child.Close();
        Activate();
        Open(Local.First(h => h.Shell != Shell.Cmd));
        Log("terminal ready");
        await WaitFor("split");
        Split(active!, Local.First(h => h.Shell == Shell.Cmd), true);
        await Task.Delay(500);
        Split(active!, Local.First(h => h.Shell == Shell.Cmd), false);
        Log("nested split ready");
        await WaitFor("light");
        Command("设置");
        var right = (Grid)((ScrollViewer)active!.Page.Children[1]).Content;
        var body = (StackPanel)right.Children[0];
        var theme = (ComboBox)((Grid)body.Children[1]).Children[1];
        theme.SelectedIndex = 2;
        await Task.Delay(300);
        if (Options.Theme != 2 || Root.ActualTheme != ElementTheme.Light) throw new Exception("Theme not applied");
        Log("PASS light theme selected through settings");
        await WaitFor("stop");
        foreach (var child in App.Windows.Where(w => w != this).ToArray()) child.Close();
        foreach (var pane in tabs.SelectMany(t => t.Panes)) pane.Release();
        Log("desktop checks finished");
        approved = true;
        Close();
    }
}

internal sealed partial class ConnectionManager
{
    internal async Task CheckEditor()
    {
        var profile = Data.Hosts.Single();
        var extra = profile with { Id = Guid.NewGuid(), Name = "归档节点 · 这是一条用于核对超长名称截断和窄窗口布局的测试记录", Favorite = false, Group = "归档" };
        Data.Hosts.Add(extra);
        Rebuild();
        hosts.SelectedIndex = 1;
        await Task.Delay(120);
        if (original != extra || heading.Text != extra.Name || Changed) throw new Exception("Host selection");
        MainWindow.Log("PASS single host editor and long name");
        SetBatch(true);
        hosts.SelectAll();
        if (!move.IsEnabled || hosts.SelectedItems.Count != 2) throw new Exception("Batch selection");
        SetBatch(false);
        if (hosts.SelectedIndex != 1 || original != extra) throw new Exception("Selection after batch");
        search.Text = "no-matching-host";
        await Task.Delay(150);
        if (hosts.Items.Count != 0 || empty.Visibility != Visibility.Visible) throw new Exception("Host search");
        search.Text = "";
        await Task.Delay(150);
        hosts.SelectedIndex = 0;
        await Task.Delay(100);
        if (original != profile || Changed) throw new Exception("Return to host");
        MainWindow.Log("PASS batch selection, filter, empty state and restore editor");
        var size = AppWindow.Size;
        AppWindow.Resize(new((int)(952 * root.XamlRoot.RasterizationScale), size.Height));
        await Task.Delay(280);
        if (root.ColumnDefinitions[2].ActualWidth < 389) throw new Exception("Editor clipped");
        MainWindow.Log($"PASS narrow editor {root.ColumnDefinitions[2].ActualWidth} DIP");
        AppWindow.Resize(size);
        await Task.Delay(200);
    }
}

internal sealed partial class FilesWindow
{
    internal async Task CheckTransfers()
    {
        async Task WaitIdle()
        {
            for (int n=0; n<120 && (pumping || operation != null); n++) await Task.Delay(80);
            if (pumping || operation != null) throw new TimeoutException("SFTP busy");
        }
        await WaitIdle();
        if (directory != "/" || items.Items.Count != 2 || up.IsEnabled) throw new Exception("SFTP root " + status.Text);
        Browse("/Documents");
        await WaitIdle();
        if (empty.Visibility != Visibility.Visible || !up.IsEnabled || directory != "/Documents") throw new Exception("Empty directory");
        MainWindow.Log("PASS SFTP root, folder and empty state");
        var source = Path.Combine(Store.Folder, "传输检查.txt");
        var copy = Path.Combine(Store.Folder, "roundtrip.txt");
        await File.WriteAllTextAsync(source, "WinUI • 文件传输");
        QueueUpload(source);
        await WaitIdle();
        if (listing.Single().Name != Path.GetFileName(source)) throw new Exception("Upload");
        Enqueue(new(sftp!, false, copy, Full(listing.Single().Name), false));
        await WaitIdle();
        if (await File.ReadAllTextAsync(copy) != await File.ReadAllTextAsync(source)) throw new Exception("Download");
        MainWindow.Log("PASS SFTP desktop queue round trip with Chinese filename");
        Browse("/does-not-exist");
        await WaitIdle();
        if (directory != "/Documents" || path.Text != directory || listing.Count != 1) throw new Exception("Browse error lost location");
        Browse("/");
        await WaitIdle();
        if (items.Items.Count != 2) throw new Exception("Return to root");
        MainWindow.Log("PASS failed path recovery and return to root");
    }
}

internal sealed partial class TunnelsWindow
{
    internal async Task CheckRules()
    {
        if (editor.Visibility == Visibility.Visible) throw new Exception("Expected rule list");
        Edit(null);
        kind.SelectedIndex = (int)ForwardKind.Socks;
        using var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        var number = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        port.Value = number;
        await Create();
        var rule = Data.Tunnels.Single(t => t.Port == number);
        if (rule.Target != "" || rule.TargetPort != 0 || editor.Visibility == Visibility.Visible) throw new Exception("SOCKS validation");
        Edit(rule);
        kind.SelectedIndex = (int)ForwardKind.Local;
        dest.Value = host.Port;
        await Create();
        rule = Data.Tunnels.Single(t => t.Port == number);
        if (rule.Kind != ForwardKind.Local) throw new Exception("Rule edit");
        MainWindow.Log("PASS create SOCKS, edit to local forwarding, collapse editor");
        await Toggle(rule);
        if (!running.ContainsKey(rule)) throw new Exception("Start tunnel");
        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(System.Net.IPAddress.Loopback, number);
        var buffer = new byte[4];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await tcp.GetStream().ReadExactlyAsync(buffer, timeout.Token);
        if (System.Text.Encoding.ASCII.GetString(buffer) != "SSH-") throw new Exception("Forward target");
        tcp.Close();
        await Toggle(rule);
        if (running.Count != 0) throw new Exception("Stop tunnel");
        using var rebind = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, number);
        rebind.Start();
        rebind.Stop();
        MainWindow.Log("PASS start tunnel, read local test server banner, stop and rebind port");
    }
}
