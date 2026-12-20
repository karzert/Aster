using System.Net;
using System.Text.Json;
using Tmds.Ssh;

namespace Aster;

internal sealed class SshService(ProfileStore store,
    Func<HostProfile, string, CancellationToken, Task<bool>> confirm,
    Func<HostProfile, bool, CancellationToken, Task<(string Secret, bool Remember)>> prompt,
    Func<HostProfile, Challenge, CancellationToken, Task<string[]>>? interactive = null,
    Action<HostProfile, HostProfile?>? passwordSaved = null)
{
    readonly SemaphoreSlim trustLock = new(1, 1);
    readonly string trustPath = Path.Combine(store.Folder, "trusted-hosts.json");

    public async Task<Dictionary<string, string>> TrustedAsync() =>
        File.Exists(trustPath)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(await File.ReadAllBytesAsync(trustPath))
              ?? throw new InvalidDataException("信任记录无效。")
            : [];

    public async Task RemoveTrustAsync(string address)
    {
        await trustLock.WaitAsync();
        try
        {
            var keys = await TrustedAsync();
            keys.Remove(address);
            await ProfileStore.AtomicWriteAsync(trustPath, JsonSerializer.SerializeToUtf8Bytes(keys, ProfileStore.Json));
        }
        finally { trustLock.Release(); }
    }

    async ValueTask<bool> VerifyAsync(HostProfile h, HostAuthenticationContext ctx, CancellationToken token)
    {
        if (store.Data.Settings.CheckKnownHosts)
        {
            var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "known_hosts");
            var result = KnownHostCheck.Check(file, ctx.ConnectionInfo);
            if (result is KnownHostResult.Changed or KnownHostResult.Revoked)
                throw new InvalidDataException("OpenSSH known_hosts 中的密钥不一致或已撤销，已阻止连接。");
        }
        var key = ctx.ConnectionInfo.ServerKey.Key;
        var fingerprint = $"{key.Type}  SHA256:{key.SHA256FingerPrint}";
        var address = $"[{h.Host.ToLowerInvariant()}]:{h.Port}";
        await trustLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var trusted = await TrustedAsync().ConfigureAwait(false);
            if (trusted.TryGetValue(address, out var known))
            {
                if (known != fingerprint)
                    throw new InvalidDataException($"主机密钥已变化，已阻止连接。请向管理员核实。\n原指纹 {known}\n新指纹 {fingerprint}");
                return true;
            }
            if (ctx.IsNonInteractive || ctx.KnownHostResult != KnownHostResult.Unknown)
                return false;
            ctx.SuspendConnectTimeout();
            if (!await confirm(h, fingerprint, token).ConfigureAwait(false))
                return false;
            token.ThrowIfCancellationRequested();
            trusted.Add(address, fingerprint);
            await ProfileStore.AtomicWriteAsync(trustPath, JsonSerializer.SerializeToUtf8Bytes(trusted, ProfileStore.Json)).ConfigureAwait(false);
            return true;
        }
        finally { trustLock.Release(); }
    }

    public async Task<SshClient> ConnectAsync(HostProfile h, CancellationToken token, string? once = null)
    {
        var chain = new List<HostProfile> { h };
        while (chain[^1].JumpId is Guid id)
        {
            if (chain.Count >= 8 || chain.Any(x => x.Id == id))
                throw new InvalidDataException("跳板配置循环。");
            chain.Add(store.Data.Hosts.FirstOrDefault(x => x.Id == id) ?? throw new InvalidDataException("跳板已删除。"));
        }
        var remember = new List<(HostProfile Host, string Password, InteractiveCredential Keyboard)>();
        SshClientSettings? settings = null;
        foreach (var entry in chain.AsEnumerable().Reverse())
        {
            entry.Validate();
            Credential credential;
            var keyboard = new InteractiveCredential((challenge, ct) => interactive == null
                ? throw new InvalidOperationException("当前环境无法显示认证提示。")
                : interactive(entry, challenge, ct));
            if (entry.AuthType == Auth.Interactive)
                credential = keyboard;
            else if (entry.AuthType == Auth.Agent)
                credential = new SshAgentCredentials();
            else
            {
                var supplied = entry == h ? once : null;
                var secret = supplied ?? await store.ReadSecretAsync(entry);
                bool savedPassword = entry.AuthType == Auth.Password && supplied == null && secret != null;
                if (secret == null)
                {
                    bool canSave = entry.AuthType == Auth.Password && store.Data.Hosts.Contains(entry);
                    var response = await prompt(entry, false, token);
                    secret = response.Secret;
                    if (canSave && response.Remember && secret.Length > 0)
                        remember.Add((entry, secret, keyboard));
                }
                if (entry.AuthType == Auth.PrivateKey)
                {
                    if (!Path.IsPathFullyQualified(entry.PrivateKeyPath) || entry.PrivateKeyPath.StartsWith(@"\\")
                        || !File.Exists(entry.PrivateKeyPath))
                        throw new IOException("请选择本机上的私钥文件。");
                    credential = new PrivateKeyCredential(entry.PrivateKeyPath, string.IsNullOrEmpty(secret) ? null : secret);
                }
                else if (savedPassword)
                {
                    credential = new PasswordCredential(async (context, ct) =>
                    {
                        if (context.Attempt == 1)
                            return Interlocked.Exchange(ref secret, null);
                        // Tmds asks again only after rejection while password auth is still allowed.
                        if (context.Attempt != 2 || context.IsNonInteractive)
                            return null;
                        context.SuspendConnectTimeout();
                        try
                        {
                            ct.ThrowIfCancellationRequested();
                            var response = await prompt(entry, true, ct);
                            ct.ThrowIfCancellationRequested();
                            if (response.Secret.Length == 0)
                                return null;
                            if (response.Remember)
                                remember.Add((entry, response.Secret, keyboard));
                            return response.Secret;
                        }
                        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
                        {
                            // Tmds interprets an unrelated cancellation as a connection timeout.
                            throw new InvalidOperationException(ex.Message);
                        }
                        finally { context.ResumeConnectTimeout(); }
                    });
                }
                else
                    credential = new PasswordCredential(secret);
            }
            settings = new SshClientSettings
            {
                HostName = entry.Host,
                Port = entry.Port,
                UserName = entry.Username,
                Credentials = entry.AdditionalAuth && entry.AuthType != Auth.Interactive ? [credential, keyboard] : [credential],
                AutoReconnect = false,
                SetNonInteractiveWhenConsoleIsRedirected = false,
                NonInteractive = false,
                UserKnownHostsFilePaths = [],
                GlobalKnownHostsFilePaths = [],
                UpdateKnownHostsFileAfterAuthentication = false,
                HostAuthentication = (ctx, ct) => VerifyAsync(entry, ctx, ct),
                ConnectTimeout = TimeSpan.FromSeconds(entry.Timeout),
                KeepAliveInterval = TimeSpan.FromSeconds(entry.KeepAlive),
                Proxy = settings == null ? null : new SshProxy(settings)
            };
        }
        var client = new SshClient(settings!);
        try
        {
            await client.ConnectAsync(token);
            // Wait until host verification and authentication for the whole chain have succeeded.
            foreach (var (profile, password, keyboard) in remember)
            {
                // A keyboard-interactive fallback can succeed even when the password failed.
                if (keyboard.UsedAsFallback) continue;
                HostProfile? saved = null;
                try { saved = await store.RememberPasswordAsync(profile, password, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // A local storage error must not tear down an authenticated connection.
                }
                passwordSaved?.Invoke(profile, saved);
            }
            return client;
        }
        catch { client.Dispose(); throw; }
        finally { remember.Clear(); }
    }

    public static async Task<IDisposable> ForwardAsync(SshClient client, Tunnel rule, CancellationToken token)
    {
        var bind = IPAddress.Parse(rule.Bind);
        if (rule.Port is < 1 or > 65535 || rule.Kind != ForwardKind.Socks &&
            (rule.TargetPort is < 1 or > 65535 || Uri.CheckHostName(rule.Target) == UriHostNameType.Unknown))
            throw new InvalidDataException("请检查监听端口、目标地址及端口。");
        var local = new IPEndPoint(bind, rule.Port);
        return rule.Kind switch
        {
            ForwardKind.Local => await client.StartForwardAsync(local, new RemoteHostEndPoint(rule.Target, rule.TargetPort), token),
            ForwardKind.Remote => await client.StartRemoteForwardAsync(new RemoteIPListenEndPoint(rule.Bind, rule.Port),
                new DnsEndPoint(rule.Target, rule.TargetPort), token),
            ForwardKind.Socks => await client.StartSocksForwardAsync(local, token),
            _ => throw new InvalidDataException("未知转发方式。")
        };
    }
}
