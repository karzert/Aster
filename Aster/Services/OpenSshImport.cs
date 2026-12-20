using System.IO.Enumeration;
using System.Text;
using System.Text.RegularExpressions;

namespace Aster;

internal static class OpenSshImport
{
    // Include is limited to ordinary files underneath the selected config directory.
    public static string Read(string file)
    {
        var root = Path.GetDirectoryName(Path.GetFullPath(file))!;
        var text = new StringBuilder();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Expand(string path, int depth)
        {
            if (depth > 8 || visited.Count >= 128 || new FileInfo(path).Length > 2097152)
                throw new InvalidDataException("配置文件过大或引用层级过深。");
            if (!visited.Add(path)) return;
            foreach (var raw in File.ReadLines(path))
            {
                var match = Regex.Match(raw, @"^\s*Include[\s=]+(.+)$", RegexOptions.IgnoreCase);
                if (!match.Success)
                {
                    if (text.Length > 4194304) throw new InvalidDataException("配置文件过大。");
                    text.AppendLine(raw);
                    continue;
                }
                foreach (Match part in Regex.Matches(match.Groups[1].Value.Split('#')[0], "\"[^\"]+\"|\\S+"))
                {
                    var mask = part.Value.Trim('"');
                    if (mask.StartsWith("~/.ssh/")) mask = mask[7..];
                    if (Path.IsPathRooted(mask) || mask.Contains(':') || mask.Split('/', '\\').Contains(".."))
                        throw new InvalidDataException("Include 仅支持配置目录内的相对路径。");
                    var dir = root;
                    foreach (var segment in (Path.GetDirectoryName(mask) ?? "").Split('/', '\\'))
                    {
                        dir = Path.Combine(dir, segment);
                        if (!Directory.Exists(dir)) break;
                        if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
                            throw new InvalidDataException("无法导入链接目录。");
                    }
                    if (!Directory.Exists(dir)) continue;
                    foreach (var child in Directory.EnumerateFiles(dir, Path.GetFileName(mask)).Order())
                        if (!File.GetAttributes(child).HasFlag(FileAttributes.ReparsePoint))
                            Expand(child, depth + 1);
                }
            }
        }
        Expand(Path.GetFullPath(file), 0);
        return text.ToString();
    }

    public static (List<HostProfile> Hosts, string Notes) Parse(string text)
    {
        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ignored = new HashSet<string>();
        var blocks = new List<(string[] Patterns, Dictionary<string, string> Fields)>();
        Dictionary<string, string> Start(string[] patterns)
        {
            var fields = new Dictionary<string, string>();
            blocks.Add((patterns, fields));
            return fields;
        }
        var current = Start(["*"]);
        foreach (var raw in text.Split('\n'))
        {
            bool quoted = false;
            int end = 0;
            for (; end < raw.Length; end++)
            {
                if (raw[end] == '"') quoted = !quoted;
                if (raw[end] == '#' && !quoted) break;
            }
            var line = raw[..end].Trim();
            var pos = line.IndexOfAny([' ', '\t', '=']);
            if (pos < 1) continue;
            var field = line[..pos].ToLowerInvariant();
            var value = line[pos..].TrimStart(' ', '\t', '=').Trim('"');
            if (field == "host")
            {
                var names = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                current = Start(names);
                foreach (var name in names)
                    if (name.IndexOfAny(['*', '?', '!', '%']) < 0) aliases.Add(name);
            }
            else if (field == "match") { ignored.Add("Match"); current = Start([]); }
            else if (field is "hostname" or "user" or "port" or "identityfile" or "proxyjump" or "connecttimeout" or "serveraliveinterval")
                current.TryAdd(field, value);
            else if (field == "proxycommand")
            {
                if (!value.Equals("none", StringComparison.OrdinalIgnoreCase)) current.TryAdd("proxycommand", value);
            }
            else ignored.Add(field);
        }

        bool Matches(string[] patterns, string host)
        {
            bool positive = false;
            foreach (var pattern in patterns)
            {
                bool exclude = pattern.StartsWith('!');
                if (!FileSystemName.MatchesSimpleExpression(exclude ? pattern[1..] : pattern, host)) continue;
                if (exclude) return false;
                positive = true;
            }
            return positive;
        }

        var hosts = new Dictionary<string, HostProfile>(StringComparer.OrdinalIgnoreCase);
        var jumps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var alias in aliases)
        {
            var values = new Dictionary<string, string>();
            foreach (var block in blocks)
                if (Matches(block.Patterns, alias))
                    foreach (var pair in block.Fields)
                        values.TryAdd(pair.Key, pair.Value);
            string Get(string field, string fallback = "") => values.GetValueOrDefault(field, fallback);
            int Number(string field, int fallback) => int.TryParse(Get(field, fallback.ToString()), out var n) ? n : -1;
            var key = Get("identityfile");
            if (key.StartsWith("~/")) key = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), key[2..]);
            var host = new HostProfile
            {
                Name = alias, Host = Get("hostname", alias).Replace("%h", alias),
                Username = Get("user", Environment.UserName), Port = Number("port", 22),
                Timeout = Number("connecttimeout", 30), KeepAlive = Number("serveraliveinterval", 30),
                PrivateKeyPath = key, AuthType = key.Length == 0 ? Auth.Password : Auth.PrivateKey, Group = "OpenSSH"
            };
            var jump = Get("proxyjump");
            if (values.ContainsKey("proxycommand"))
            {
                var match = Regex.Match(values["proxycommand"], @"^ssh\s+-W\s+\[?%h\]?:%p\s+([\w.-]+)$");
                if (!match.Success) { ignored.Add(alias + "（外部代理命令）"); continue; }
                jump = match.Groups[1].Value;
            }
            try { host.Validate(); }
            catch (InvalidDataException) { ignored.Add(alias); continue; }
            hosts.Add(alias, host);
            if (jump.Length > 0 && !jump.Equals("none", StringComparison.OrdinalIgnoreCase))
                jumps.Add(alias, jump);
        }
        foreach (var (alias, jump) in jumps)
        {
            if (!hosts.TryGetValue(jump, out var gateway))
                throw new InvalidDataException($"请将 {alias} 的跳板设置为同一配置内的 Host 别名。");
            hosts[alias] = hosts[alias] with { JumpId = gateway.Id };
        }
        var result = hosts.Values.ToList();
        new Profiles { Hosts = result }.Validate();
        return (result, string.Join("、", ignored));
    }
}
