using System.Net;
using Tmds.Ssh;

namespace Aster;

internal sealed partial class TunnelsWindow : Window
{
    readonly SshClient client;
    readonly HostProfile host;
    readonly StackPanel list = Stack();
    readonly ComboBox kind = Choice("转发方式", "本地转发", "远程转发", "动态 SOCKS5");
    readonly TextBox bind = new() { Header = "监听 IP", Text = "127.0.0.1" };
    readonly NumberBox port = Number("监听端口", 1080);
    readonly TextBox target = new() { Header = "目标主机", Text = "127.0.0.1" };
    readonly NumberBox dest = Number("目标端口", 8080);
    Tunnel? editing;
    readonly Button submit;
    readonly Button add;
    readonly StackPanel editor;
    readonly Dictionary<Tunnel, IDisposable> running = [];
    readonly List<Tunnel> temporary = [];
    bool SavedHost => Data.Hosts.Any(h => h.Id == host.Id);
    bool starting;
    readonly CancellationTokenSource lifetime = new();
    readonly TextBlock status = Text("", 13, true);
    internal static TunnelsWindow For(SshClient c, HostProfile h) =>
        App.Windows.OfType<TunnelsWindow>().FirstOrDefault(w => w.client == c) ?? new(c, h);
    TunnelsWindow(SshClient c, HostProfile h)
    {
        client = c;
        host = h;
        Title = "SSH 隧道 · " + h.Name;
        var root = new Grid { Padding = new(24) };
        Content = root;
        var destination = Pair(target, dest, 146);
        kind.SelectionChanged += (_, _) => destination.Visibility = Visible(kind.SelectedIndex != 2);
        submit = Btn("添加规则", () => _ = Guard(this, Create), null, true);
        add = Btn("新建规则", () => Edit(null), "\uE710", true);
        editor = Section("转发配置", "\uE968", Stack(kind, Pair(bind, port, 146), destination,
            Row(submit, Btn("取消", () => ShowEditor(false)))));
        var subtitle = Text(h.Address, 13, true);
        subtitle.TextWrapping = TextWrapping.NoWrap;
        subtitle.TextTrimming = TextTrimming.CharacterEllipsis;
        Tip(subtitle, h.Address);
        var title = Stack(Heading("SSH 隧道", 24), subtitle);
        title.Spacing = 4;
        var panel = Stack(Pair(title, add),
            editor, Pair(Heading("转发规则", 15), status), list,
            Text(SavedHost ? "关闭窗口后转发会停止，下次连接时需手动启动。"
                : "临时规则仅在当前窗口有效，关闭时停止并清除。", 13, true));
        root.Children.Add(new ScrollViewer { Content = panel });
        Register(this, "Tunnels", 680, 578, 540, 420);
        Closed += (_, _) =>
        {
            lifetime.Cancel();
            foreach (var rule in running.Values)
                rule.Dispose();
            running.Clear();
        };
        ShowEditor(!Data.Tunnels.Any(t => t.HostId == host.Id));
    }

    void ShowEditor(bool show)
    {
        if (!show) editing = null;
        editor.Visibility = Visible(show);
        add.Visibility = Visible(!show);
        Render();
    }

    void Edit(Tunnel? rule)
    {
        editing = rule;
        kind.SelectedIndex = (int)(rule?.Kind ?? ForwardKind.Local);
        bind.Text = rule?.Bind ?? "127.0.0.1";
        port.Value = rule?.Port ?? 1080;
        target.Text = rule is { Kind: not ForwardKind.Socks } ? rule.Target : "127.0.0.1";
        dest.Value = rule is { TargetPort: > 0 } ? rule.TargetPort : 8080;
        submit.Content = rule == null ? "添加规则" : "保存修改";
        ShowEditor(true);
        bind.Focus(FocusState.Programmatic);
    }

    async Task Create()
    {
        if (!IPAddress.TryParse(bind.Text.Trim(), out var address))
            throw new InvalidDataException("请输入有效的监听 IP 地址，例如 127.0.0.1。");
        var mode = (ForwardKind)kind.SelectedIndex;
        var rule = new Tunnel(host.Id, mode, address.ToString(), Int(port),
            mode == ForwardKind.Socks ? "" : target.Text.Trim(), mode == ForwardKind.Socks ? 0 : Int(dest));
        if (rule.Kind != ForwardKind.Socks && Uri.CheckHostName(rule.Target) == UriHostNameType.Unknown)
            throw new InvalidDataException("目标主机无效。");
        if (rule == editing) { ShowEditor(false); return; }
        if (Data.Tunnels.Concat(temporary).Concat(running.Keys).Any(t => t.HostId == host.Id && t.Kind == rule.Kind &&
            t.Bind == rule.Bind && t.Port == rule.Port && (rule.Kind == ForwardKind.Socks || t == rule) && t != editing))
            throw new InvalidOperationException("规则已存在。");
        var rules = SavedHost ? Data.Tunnels : temporary;
        var index = editing == null ? rules.Count : rules.IndexOf(editing);
        if (index < 0) throw new InvalidOperationException("原规则已被删除，请取消编辑。");
        var old = editing;
        if (old == null) rules.Add(rule); else rules[index] = rule;
        if (SavedHost)
        {
            try { await Store.SaveAsync(); }
            catch
            {
                if (old == null) rules.Remove(rule); else rules[index] = old;
                throw;
            }
        }
        ShowEditor(false);
    }
    void Render()
    {
        list.Children.Clear();
        var rules = Data.Tunnels.Where(t => t.HostId == host.Id)
            .Concat(temporary).Union(running.Keys).ToArray();
        status.Text = rules.Length == 0 ? "还没有转发规则" : $"已启动 {running.Count} / {rules.Length}";
        foreach (var rule in rules)
        {
            var live = running.ContainsKey(rule);
            var start = Btn(live ? "停止" : "启动", () => _ = Guard(this, () => Toggle(rule)));
            var remove = Tool("删除规则", "\uE74D", () => _ = Guard(this, async () =>
            {
                if (await Confirm(this, "删除转发规则？", $"{rule.Bind}:{rule.Port}", "删除"))
                {
                    temporary.Remove(rule);
                    if (Data.Tunnels.Remove(rule))
                    {
                        try { await Store.SaveAsync(); }
                        catch { Data.Tunnels.Add(rule); throw; }
                    }
                    Render();
                }
            }));
            var edit = Tool("编辑规则", "\uE70F", () => Edit(rule));
            edit.IsEnabled = !live && editor.Visibility != Visibility.Visible;
            remove.IsEnabled = !live && editing == null;
            start.IsEnabled = editing != rule;
            var title = rule.Kind switch
            {
                ForwardKind.Local => "本地",
                ForwardKind.Remote => "远程",
                _ => "SOCKS5"
            };
            var detail = $"{rule.Bind}:{rule.Port}" + (rule.Kind == ForwardKind.Socks ? "" : $"  →  {rule.Target}:{rule.TargetPort}");
            var labels = Stack(Heading(title + (live ? " · 运行中" : " · 已停止"), 14), Text(detail, 13, true));
            labels.Spacing = 4;
            var line = Pair(labels, Row(start, edit, remove));
            line.Padding = new(12);
            line.CornerRadius = new(8);
            line.Style = ThemeStyle("SettingRow");
            list.Children.Add(line);
        }
    }
    async Task Toggle(Tunnel rule)
    {
        if (starting)
            return;
        if (running.Remove(rule, out var old))
        {
            old.Dispose();
            Render();
            return;
        }
        if (!IPAddress.IsLoopback(IPAddress.Parse(rule.Bind)) &&
            !await Confirm(this, "允许其他设备访问？", $"将在 {rule.Bind}:{rule.Port} 监听。请确认网络访问范围。", "允许并启动"))
            return;
        starting = true;
        list.IsHitTestVisible = false;
        try
        {
            var f = await SshService.ForwardAsync(client, rule, lifetime.Token);
            if (lifetime.IsCancellationRequested)
            {
                f.Dispose();
                return;
            }
            running.Add(rule, f);
            var end = f switch
            {
                LocalForward l => l.Stopped,
                RemoteForward r => r.Stopped,
                SocksForward s => s.Stopped,
                _ => default
            };
            end.Register(() => DispatcherQueue.TryEnqueue(() =>
            {
                if (running.GetValueOrDefault(rule) != f)
                    return;
                running.Remove(rule);
                f.Dispose();
                Render();
                status.Text = "转发已中断，请检查 SSH 连接。";
            }));
            Render();
        }
        finally { starting = false; list.IsHitTestVisible = true; }
    }
}
