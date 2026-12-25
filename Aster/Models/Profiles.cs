using System.Text.Json.Serialization;

namespace Aster;

internal enum Auth
{
    Password, PrivateKey, Agent, Interactive
}
internal enum Shell
{
    Ssh, PowerShell, WindowsPowerShell, Cmd
}
internal enum ForwardKind
{
    Local, Remote, Socks
}

internal sealed record HostProfile
{
    static readonly Guid[] LocalIds = Enum.GetValues<Shell>().Select(s => new Guid((int)s, 0, 0, new byte[8])).ToArray();
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "";
    public string Host { get; init; } = "";
    public int Port { get; init; } = 22;
    public string Username { get; init; } = "";
    public string Group { get; init; } = "";
    public Auth AuthType { get; init; }
    public string PrivateKeyPath { get; init; } = "";
    public Guid? CredentialId { get; init; }
    public Guid? JumpId { get; init; }
    public int Timeout { get; init; } = 30;
    public int KeepAlive { get; init; } = 30;
    public bool AdditionalAuth { get; init; }
    public bool Favorite { get; init; }
    [JsonIgnore]
    public Shell Shell { get; init; }
    [JsonIgnore] public string Address => $"{Username}@{Host}:{Port}";
    [JsonIgnore] public bool Local => Shell != Shell.Ssh;
    public override string ToString() => Name;

    public void Validate()
    {
        if (Id == Guid.Empty || LocalIds.Contains(Id) || string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(Username)
            || Uri.CheckHostName(Host) == UriHostNameType.Unknown || Host.Contains('[')
            || new[] { Name, Username, Group, PrivateKeyPath }.Any(s => s is null || s.Any(char.IsControl)))
            throw new InvalidDataException("请检查名称、主机地址和用户名。IPv6 地址无需方括号。");
        if (Username.Contains(':'))
            throw new InvalidDataException("用户名中不能包含冒号。");
        if (Port is < 1 or > 65535)
            throw new InvalidDataException("端口必须在 1 到 65535 之间。");
        if (Timeout is < 1 or > 600 || KeepAlive is < 0 or > 3600)
            throw new InvalidDataException("超时范围为 1–600 秒，保活范围为 0–3600 秒。");
        if (!Enum.IsDefined(AuthType) || (AuthType == Auth.PrivateKey && string.IsNullOrWhiteSpace(PrivateKeyPath)))
            throw new InvalidDataException("请检查认证方式和私钥路径。");
        if (Group.Split('/').Length > 16 || Group.Length > 256 || Name.Length > 160)
            throw new InvalidDataException("名称或分组路径过长。");
    }
}

internal sealed record Tunnel(Guid HostId, ForwardKind Kind, string Bind, int Port, string Target, int TargetPort);
internal sealed record Layout(List<Guid> Hosts, string? Title, bool Vertical, int Focus, PaneLayout? Tree = null);
internal sealed record WindowSize(int Width, int Height);
internal sealed record Snippet(string Name, string Command)
{
    public override string ToString() => Name;
}

internal sealed class Preferences
{
    public int Theme { get; set; } = 1;
    public int Material { get; set; }
    public int TabBarTransparency { get; set; } = 50;
    public int Scheme { get; set; }
    public string Font { get; set; } = "Cascadia Mono";
    public int FontSize { get; set; } = 15;
    public int History { get; set; } = 100_000;
    public int Timeout { get; set; } = 30;
    public int KeepAlive { get; set; } = 30;
    public bool CheckKnownHosts { get; set; }
    public bool ConfirmPaste { get; set; } = true;
    public bool ZmodemEnabled { get; set; } = true;
    public bool AskDownloadPath { get; set; } = true;
    public bool Restore { get; set; } = true;
    public Dictionary<string, string> Keys { get; set; } = new()
    {
        ["快速连接"] = "T",
        ["关闭标签"] = "W",
        ["复制"] = "C",
        ["粘贴"] = "V",
        ["查找"] = "F",
        ["拆分窗格"] = "D",
        ["切换窗格"] = "P",
        ["重新连接"] = "R",
        ["连接管理"] = "M",
        ["设置"] = "S",
        ["命令片段"] = "B",
        ["清屏"] = "K"
    };

    public static readonly string[] Modifiers = ["Ctrl+Shift", "Ctrl+Alt", "Alt+Shift", "Ctrl+Alt+Shift"];
    public static readonly string[] KeyNames = Enumerable.Range(65, 26).Select(i => ((char)i).ToString())
        .Concat(Enumerable.Range(1, 12).Select(i => "F" + i)).ToArray();
    public static string Chord(string key) => key.Contains('+') ? key : "Ctrl+Shift+" + key;
    public static string Binding(string modifiers, string key) => modifiers == "Ctrl+Shift" ? key : modifiers + "+" + key;
    public static bool ValidKey(string binding)
    {
        var chord = Chord(binding);
        int split = chord.LastIndexOf('+');
        return Modifiers.Contains(chord[..split]) && KeyNames.Contains(chord[(split + 1)..]);
    }

    public void AssignKey(string action, string letter)
    {
        var previous = Keys[action];
        if (previous == letter)
            return;

        var other = Keys.FirstOrDefault(pair => pair.Value == letter).Key;
        if (other != null)
            Keys[other] = previous;
        Keys[action] = letter;
    }
}

internal sealed class Profiles
{
    public int Version { get; init; } = 1;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExportKind { get; set; }
    public List<HostProfile> Hosts { get; set; } = [];
    public Preferences Settings { get; set; } = new();
    public List<string> Groups { get; set; } = [];
    public List<Guid> Recent { get; set; } = [];
    public List<Layout> Workspace { get; set; } = [];
    public int ActiveTab { get; set; }
    public Dictionary<string, WindowSize> Sizes { get; set; } = [];
    public int GroupColumnWidth { get; set; } = 216;
    public int HostColumnWidth { get; set; } = 318;
    public int FileSizeColumnWidth { get; set; } = 112;
    public int FileDateColumnWidth { get; set; } = 160;
    public List<Snippet> Snippets { get; set; } = [];
    public List<Tunnel> Tunnels { get; set; } = [];

    public void ChangeGroup(string? source, string target, bool remove)
    {
        bool Inside(string path) => source != null && (path == source || path.StartsWith(source + "/", StringComparison.Ordinal));
        if (remove)
        {
            if (Hosts.Any(h => Inside(h.Group)) || Groups.Any(g => g != source && Inside(g)))
                throw new InvalidDataException("请先移走组内主机和子分组。");
            Groups = Groups.Where(g => g != source).ToList();
            return;
        }
        if (target == source) return;
        if (Inside(target) || Groups.Concat(Hosts.Select(h => h.Group)).Any(g => g == target || g.StartsWith(target + "/", StringComparison.Ordinal)))
            throw new InvalidDataException("目标分组已存在或位于当前分组内。");
        string Rename(string g) => Inside(g) ? target + g[source!.Length..] : g;
        var updated = Groups.Select(Rename).Append(target).Distinct().ToList();
        var hosts = Hosts.Select(h => h with { Group = Rename(h.Group) }).ToList();
        new Profiles { Hosts = hosts, Groups = updated }.Validate();
        Hosts = hosts;
        Groups = updated;
    }

    public void Validate()
    {
        if (Hosts == null || Groups == null || Workspace == null || Sizes == null || Tunnels == null ||
            Settings?.Keys == null || Snippets == null || Recent == null || Hosts.Any(h => h == null) ||
            Workspace.Any(w => w?.Hosts == null) || Snippets.Any(s => s == null) || Tunnels.Any(t => t == null) ||
            Settings.Keys.Values.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("配置内容不完整。");
        foreach (var h in Hosts)
            h.Validate();
        var map = Hosts.ToDictionary(h => h.Id);
        foreach (var host in Hosts)
        {
            var seen = new HashSet<Guid> { host.Id };
            var current = host;
            while (current.JumpId is Guid id)
            {
                if (!seen.Add(id) || !map.TryGetValue(id, out current) || seen.Count > 8)
                    throw new InvalidDataException("跳板主机不存在、存在循环引用或超过 8 层。");
            }
        }
        foreach (var tab in Workspace)
            tab.Tree?.Validate(tab.Hosts.Count);
        foreach (var group in Groups)
            if (string.IsNullOrWhiteSpace(group) || group.Length > 256 || group.Any(char.IsControl) ||
                group.Split('/').Length > 16 || group.Split('/').Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException("分组路径无效。");
        var s = Settings;
        if (Version != 1 || s.Theme is < 0 or > 2 || s.Material is < 0 or > 3 || (uint)s.Scheme >= TerminalScheme.All.Length
            || s.TabBarTransparency is < 0 or > 100
            || s.FontSize is < 8 or > 40 || s.History is < 100 or > 1_000_000 || string.IsNullOrWhiteSpace(s.Font)
            || s.Timeout is < 1 or > 600 || s.KeepAlive is < 0 or > 3600
            || !new Preferences().Keys.Keys.ToHashSet().SetEquals(s.Keys.Keys)
            || s.Keys.Values.Any(k => !Preferences.ValidKey(k))
            || s.Keys.Values.Select(Preferences.Chord).Distinct().Count() != s.Keys.Count
            || Workspace.Any(w => w.Hosts.Count > 16) || Sizes.Values.Any(v => v == null)
            || Snippets.Any(i => string.IsNullOrWhiteSpace(i.Name) || string.IsNullOrWhiteSpace(i.Command))
            || Tunnels.Any(t => !System.Net.IPAddress.TryParse(t.Bind, out _) || !Enum.IsDefined(t.Kind)
                || t.Port is < 1 or > 65535 || t.Target == null || t.Kind != ForwardKind.Socks &&
                (t.TargetPort is < 1 or > 65535 || Uri.CheckHostName(t.Target) == UriHostNameType.Unknown)))
            throw new InvalidDataException("文件版本或配置值无效。");
    }
}
