using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aster;

internal sealed class ProfileStore(string folder)
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };
    readonly SemaphoreSlim writer = new(1);
    public string Folder => folder;
    public string FileName => Path.Combine(folder, "profiles.json");
    public Profiles Data { get; set; } = new();

    public static async Task<Profiles> ReadAsync(string path)
    {
        var data = JsonSerializer.Deserialize<Profiles>(await File.ReadAllTextAsync(path), Json)
            ?? throw new InvalidDataException("配置为空。");
        data.Validate();
        return data;
    }

    public static async Task<Profiles> ReadBackupAsync(string path)
    {
        using var file = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        var root = file.RootElement;
        // Older releases wrote the complete Profiles structure without a file-kind field.
        if (root.ValueKind != JsonValueKind.Object ||
            new[] { "Version", "Hosts", "Settings", "Groups", "Tunnels", "Workspace", "Sizes" }
                .Any(name => !root.TryGetProperty(name, out _)))
            throw new InvalidDataException("请使用从 Aster「备份配置」导出的完整 JSON 文件。");
        var data = root.Deserialize<Profiles>(Json)!;
        if (data.ExportKind is not (null or "Backup"))
            throw new InvalidDataException("该文件只包含主机。请在连接管理中选择「导入主机 JSON」。");
        data.Validate();
        data.ExportKind = null;
        data.Hosts = data.Hosts.Select(h => h with { CredentialId = null }).ToList();
        return data;
    }

    // Publish related changes together. A failed write must leave the editor and
    // the next automatic save looking at the last committed lists.
    public async Task SaveHostsAsync(List<HostProfile> hosts, List<string>? groups = null, Guid? removed = null)
    {
        await writer.WaitAsync();
        try
        {
            var data = Data;
            var previous = (data.Hosts, data.Groups, data.Tunnels, data.Recent);
            try
            {
                data.Hosts = hosts;
                if (groups != null) data.Groups = groups;
                if (removed is Guid id)
                {
                    data.Tunnels = data.Tunnels.Where(t => t.HostId != id).ToList();
                    data.Recent = data.Recent.Where(recent => recent != id).ToList();
                }
                await WriteAsync(data);
            }
            catch
            {
                (data.Hosts, data.Groups, data.Tunnels, data.Recent) = previous;
                throw;
            }
        }
        finally { writer.Release(); }
    }

    Task WriteAsync(Profiles data)
    {
        data.Validate();
        return AtomicWriteAsync(FileName, JsonSerializer.SerializeToUtf8Bytes(data, Json));
    }

    public async Task SaveAsync()
    {
        await writer.WaitAsync();
        try
        {
            await WriteAsync(Data);
        }
        finally { writer.Release(); }
    }

    public static async Task AtomicWriteAsync(string path, byte[] contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, contents);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static async Task ExportAsync(string path, Profiles data, bool backup)
    {
        var clean = new Profiles
        {
            ExportKind = backup ? "Backup" : "Hosts",
            Hosts = data.Hosts.Select(h => h with { CredentialId = null }).ToList(),
            Groups = data.Groups,
            Settings = backup ? data.Settings : new(),
            Tunnels = backup ? data.Tunnels : [],
            Sizes = backup ? data.Sizes : [],
            GroupColumnWidth = backup ? data.GroupColumnWidth : 216,
            HostColumnWidth = backup ? data.HostColumnWidth : 318,
            FileSizeColumnWidth = backup ? data.FileSizeColumnWidth : 112,
            FileDateColumnWidth = backup ? data.FileDateColumnWidth : 160,
            Workspace = backup ? data.Workspace : [],
            ActiveTab = backup ? data.ActiveTab : 0
        };
        await AtomicWriteAsync(path, JsonSerializer.SerializeToUtf8Bytes(clean, Json));
    }

    string SecretFile(Guid id) => Path.Combine(folder, "vault", id.ToString("N"));
    static byte[] Scope(HostProfile host) => Encoding.UTF8.GetBytes(
        $"{host.Id:N}|{host.Address}|{host.AuthType}|{host.PrivateKeyPath}");

    public async Task SaveSecretAsync(HostProfile host, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        try
        {
            var encrypted = ProtectedData.Protect(bytes, Scope(host), DataProtectionScope.CurrentUser);
            await AtomicWriteAsync(SecretFile(host.CredentialId!.Value), encrypted);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public async Task<HostProfile> RememberPasswordAsync(HostProfile host, string password, CancellationToken token)
    {
        if (host.AuthType != Auth.Password || password.Length == 0)
            throw new ArgumentException("无法保存此凭据。");

        await writer.WaitAsync(token);
        try
        {
            var data = Data;
            var saved = host with { CredentialId = Guid.NewGuid() };
            if (!data.Hosts.Contains(host))
                throw new InvalidOperationException("主机配置已更改。");
            try
            {
                await SaveSecretAsync(saved, password);
                token.ThrowIfCancellationRequested();
                int index = data.Hosts.IndexOf(host);
                if (data != Data || index < 0)
                    throw new InvalidOperationException("主机配置已更改。");
                data.Hosts[index] = saved;
                try { await WriteAsync(data); }
                catch { data.Hosts[index] = host; throw; }
            }
            catch
            {
                Forget(saved.CredentialId);
                throw;
            }
            // Only retire the previous credential after the new reference is durable.
            try { Forget(host.CredentialId); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("无法清理已替换的旧凭据。");
            }
            return saved;
        }
        finally { writer.Release(); }
    }

    public async Task<string?> ReadSecretAsync(HostProfile host)
    {
        if (host.CredentialId is not Guid id || !File.Exists(SecretFile(id)))
            return null;
        var bytes = ProtectedData.Unprotect(await File.ReadAllBytesAsync(SecretFile(id)), Scope(host), DataProtectionScope.CurrentUser);
        try
        {
            return Encoding.UTF8.GetString(bytes);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Forget(Guid? id)
    {
        if (id.HasValue && !Data.Hosts.Any(h => h.CredentialId == id))
            File.Delete(SecretFile(id.Value));
    }

}
