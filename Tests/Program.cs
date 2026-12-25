using System.Net;
using System.Net.Sockets;
using System.Text;
using Aster;
using Tmds.Ssh;

static void Check(bool ok, string name)
{
    if (!ok)
        throw new Exception(name);
    Console.WriteLine("PASS " + name);
}
if (args is ["--interop", var tools])
{
    await ZmodemChecks.Interop(tools);
    return;
}
if (args is ["--zmodem"])
{
    await ZmodemChecks.Run();
    return;
}
if (args is ["--updates"])
{
    await UpdateChecks.RunAsync();
    return;
}
if (args is ["--verify-release", var installedVersion])
{
    var release = OnlineUpdate.Select(await new HttpClient { DefaultRequestHeaders = { { "User-Agent", "Aster-Check" } } }
        .GetByteArrayAsync("https://api.github.com/repos/karzert/Aster/releases?per_page=100"), installedVersion)
        ?? throw new Exception("No newer release");
    using var file = await OnlineUpdate.DownloadAsync(release, new Progress<int>(), default);
    Check(true, "public signed release verified " + release.Tag);
    file.Dispose();
    OnlineUpdate.TryDelete(file.Name);
    return;
}
if (args is ["--history"])
{
    HistoryChecks.Run();
    return;
}
var shortcuts = new Preferences();
shortcuts.AssignKey("快速连接", "A");
Check(shortcuts.Keys["快速连接"] == "A" && !shortcuts.Keys.ContainsValue("T"), "unassigned shortcut");
shortcuts.AssignKey("快速连接", "W");
Check(shortcuts.Keys["快速连接"] == "W" && shortcuts.Keys["关闭标签"] == "A", "shortcut swap");
shortcuts.AssignKey("复制","Ctrl+Alt+F9");
new Profiles { Settings = shortcuts }.Validate();
Check(Preferences.Chord(shortcuts.Keys["复制"]) == "Ctrl+Alt+F9" && !Preferences.ValidKey("Ctrl+C"), "modifier and function-key mapping");
var legacy = System.Text.Json.JsonSerializer.Deserialize<Preferences>("""{"TabWidth":320,"FontSize":18}""")!;
Check(legacy.TabBarTransparency == 50, "legacy preferences default to 50% tab transparency");
foreach (var percent in new[] { -1, 101 })
{
    try { new Profiles { Settings = new() { TabBarTransparency = percent } }.Validate(); throw new Exception("invalid transparency"); }
    catch (InvalidDataException) { Check(true, $"reject tab transparency {percent}"); }
}
Check(legacy.FontSize == 18 && !System.Text.Json.JsonSerializer.Serialize(legacy).Contains("TabWidth"), "old tab width ignored, preferences retained");
if (args is ["--shortcuts"])
    return;

Check(TerminalScheme.All.Length == 8 && TerminalScheme.All.All(x => x.Palette.Length == 16), "eight palettes with 16 ANSI colors");
var highlight = new SshHighlight();
string Show(string raw) => new(highlight.Render(raw));
Check(Show("alice@db-01:~$ ") == "\e[92malice\e[39m@\e[96mdb-01\e[39m:~$ ", "user and host use different colors");
Check(Show("echo ERROR\r\n") == "echo ERROR\r\n", "prompt echo left alone");
Check(Show("[root@node.local ~]# \r\n").Contains("\e[96mnode.local\e[39m"), "bracketed root prompt");
Check(Show("DEBUG INFO WARN ERROR FATAL\n") == "\e[94mDEBUG\e[39m \e[92mINFO\e[39m \e[93mWARN\e[39m \e[91mERROR\e[39m \e[95mFATAL\e[39m\n", "distinct log levels");
Check(Show("2026-12-19 [warn] 连接慢\r\n").Contains("\e[93mwarn\e[39m"), "lowercase bracketed warning");
Check(Show("\e[3") == "\e[3" && Show("1mERROR") == "1mERROR" && Show("\e[0m\n") == "\e[0m\n", "server colors across reads");
Check(Show("\e[?10") == "\e[?10" && Show("49hINFO\nroot@host:~# \e[?1049l\n") == "49hINFO\nroot@host:~# \e[?1049l\n", "alternate screen passthrough");
Check(Show("\e]0;ERROR") == "\e]0;ERROR" && Show(" INFO\e\\\n") == " INFO\e\\\n", "split OSC title preserved");
Check(Show("/var/log/ERROR.log xINFO mail@test.org\n") == "/var/log/ERROR.log xINFO mail@test.org\n", "paths and embedded words");

var root = args[0];
var port = int.Parse(args[1]);
var target = int.Parse(args[2]);
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
var ct = timeout.Token;
var secret = Environment.GetEnvironmentVariable("TEST_PASSWORD")!;
var store = new ProfileStore(root);
var h = new HostProfile { Host = "127.0.0.1", Username = "tester", Name = "Loopback", Port = port, CredentialId = Guid.NewGuid(), Favorite = true };
store.Data.Hosts.Add(h);
store.Data.Workspace.Add(new([h.Id, h.Id], "split", true, 1));
store.Data.Settings.FontSize = 16;
store.Data.Settings.TabBarTransparency = 73;
await store.SaveSecretAsync(h, secret);
await store.SaveAsync();
var split = new PaneLayout(0).Split(0, 1, true).Split(0, 2, false);
split.Ratio = .62;
store.Data.Workspace.Add(new([h.Id, h.Id, h.Id], "nested", false, 2, split));
store.Data.ChangeGroup(null, "East", false);
store.Data.ChangeGroup("East", "North", false);
await store.SaveAsync();
var read = await ProfileStore.ReadAsync(store.FileName);
Check(read.Groups.Single() == "North", "empty group rename");
Check(read.Workspace[1].Tree == split, "nested split restore");
var reduced = split.Remove(0)!;
reduced.Validate(2);
Check(reduced.First!.Index == 1 && reduced.Second!.Index == 0, "close pane and remap");
try { new PaneLayout(-1,true,.5,new(0),new(0)).Validate(2); throw new Exception("duplicate pane"); }
catch (InvalidDataException) { Check(true, "invalid layout rejected"); }
Check(read.Hosts.Single() == h && read.Workspace[0].Hosts.Count == 2 && read.Settings.FontSize == 16, "workspace / favorite / settings");
Check(!File.ReadAllText(store.FileName).Contains(secret) && await store.ReadSecretAsync(h) == secret, "DPAPI");
await ProfileStore.ExportAsync(root + "/backup.json", read, true);
Check((await ProfileStore.ReadAsync(root + "/backup.json")).Hosts.Single().CredentialId == null, "sanitized backup");
var restored = await ProfileStore.ReadBackupAsync(root + "/backup.json");
Check(read.Settings.TabBarTransparency == 73 && restored.Settings.TabBarTransparency == 73, "tab transparency persists and survives backup");
Check(restored.ExportKind == null && restored.Hosts.Single().CredentialId == null &&
      restored.Workspace.Count == 2 && restored.Settings.FontSize == 16, "backup round trip with workspace");
await ProfileStore.ExportAsync(root + "/hosts.json", read, false);
await File.WriteAllTextAsync(root + "/unrelated.json", "{}");
foreach (var name in new[] { "hosts", "unrelated" })
{
    try { await ProfileStore.ReadBackupAsync(root + "/" + name + ".json"); throw new Exception("Invalid backup accepted"); }
    catch (InvalidDataException) { Check(true, "backup rejects " + name); }
}
var legacyFile = root + "/previous.json";
await File.WriteAllTextAsync(legacyFile, System.Text.Json.JsonSerializer.Serialize(restored, ProfileStore.Json));
Check((await ProfileStore.ReadBackupAsync(legacyFile)).Workspace.Count == 2, "previous full backup compatibility");
var blocked = new ProfileStore(root + "/hosts.json") { Data = read };
blocked.Data.Recent.Add(h.Id);
blocked.Data.Tunnels.Add(new(h.Id, ForwardKind.Socks, "127.0.0.1", 1080, "", 0));
try { await blocked.SaveHostsAsync([], ["lost"], h.Id); throw new Exception("Expected I/O error"); }
catch (IOException)
{
    Check(read.Hosts.Single() == h && read.Groups.Single() == "North" && read.Recent.Contains(h.Id)
        && read.Tunnels.Single().HostId == h.Id && await store.ReadSecretAsync(h) == secret, "failed save rolls back hosts, groups, recent, rules and preserves secret");
}
Check(OpenSshImport.Parse("Host app\n HostName 127.0.0.1\n Port 8022\nHost *").Hosts.Single().Port == 8022, "OpenSSH");
var config = Path.Combine(root, "config");
Directory.CreateDirectory(Path.Combine(root, "conf.d"));
File.WriteAllText(Path.Combine(root, "conf.d", "jump.conf"), "Host edge\n HostName 127.0.0.1\n");
File.WriteAllText(config, "Include conf.d/*.conf\nHost app\n ProxyJump edge\nHost bad\n ProxyCommand ignored\nHost * !edge\n User guest\n Port 2345");
var parsed = OpenSshImport.Parse(OpenSshImport.Read(config)).Hosts;
var appHost = parsed.Single(a => a.Name == "app");
Check(parsed.Count == 2 && parsed.Single(a => a.Name == "edge").Id == appHost.JumpId && appHost.Port == 2345 && appHost.Username == "guest", "Include wildcard exclusion ProxyJump and skip unsafe proxy");
try
{
    new Profiles { Hosts = [h with { JumpId = h.Id }] }.Validate();
    throw new Exception("Unexpected circular proxy");
}
catch (InvalidDataException) { Check(true, "circular proxy blocked"); }
var damaged = Path.Combine(root, "damaged.json");
await File.WriteAllTextAsync(damaged, "{");
try
{
    await ProfileStore.ReadAsync(damaged);
    throw new Exception("Corrupt profile accepted");
}
catch (System.Text.Json.JsonException) { Check(File.ReadAllText(damaged) == "{", "corrupt config preserved"); }
try
{
    using var first = await new SshService(store, (_, _, _) => Task.FromResult(false), (_, _, _) => Task.FromResult((secret, false))).ConnectAsync(h,ct);
    throw new Exception("First connection wasn't declined");
}
catch (Exception ex) when (ex.Message.Contains("trust", StringComparison.OrdinalIgnoreCase))
{
    Check(!File.Exists(Path.Combine(root,"trusted-hosts.json")), "first key declined");
}
int prompts = 0;
var ssh = new SshService(store, (_, _, _) => Task.FromResult(++prompts > 0), (_, _, _) => Task.FromResult((secret, false)));
using var client = await ssh.ConnectAsync(h, ct);
var known = Path.Combine(root, "known_hosts");
var expected = KnownHostResult.Trusted;
var settings = new SshClientSettings
{
    HostName = h.Host, Port = h.Port, UserName = h.Username, Credentials = [new PasswordCredential(secret)],
    UserKnownHostsFilePaths = [], GlobalKnownHostsFilePaths = [], UpdateKnownHostsFileAfterAuthentication = false,
    HostAuthentication = (ctx, _) =>
    {
        var result = KnownHostCheck.Check(known, ctx.ConnectionInfo);
        Check(result == expected, "known_hosts " + expected);
        return ValueTask.FromResult(result == KnownHostResult.Trusted);
    }
};
using (var knownClient = new SshClient(settings)) await knownClient.ConnectAsync(ct);
expected = KnownHostResult.Revoked;
File.WriteAllText(known, "@revoked " + File.ReadAllText(known));
try
{
    using var revoked = new SshClient(settings);
    await revoked.ConnectAsync(ct);
    throw new Exception("revocation ignored");
}
catch (Exception ex) when (ex.Message.Contains("trust",StringComparison.OrdinalIgnoreCase)) { Check(true, "revoked host refused"); }
using var process = await client.ExecuteShellAsync(new ExecuteOptions { AllocateTerminal = true, TerminalSize = new(89, 27) }, ct);
async Task Until(string expected)
{
    var b = new char[512];
    var text = "";
    while (!text.Contains(expected))
    {
        var (_, n) = await process.ReadAsync(b.AsMemory(), b.AsMemory(), ct);
        if (n == 0)
            throw new Exception("EOF");
        text += new string(b, 0, n);
    }
    Check(true, expected);
}
await Until("89x27");
process.SetTerminalSize(new(120, 35));
await process.WriteAsync("验证中文\r", ct);
await Until("120x35");
await process.WriteAsync("中文交互\r", ct);
await Until("中文交互");
using var sftp = await client.OpenSftpClientAsync(ct);
await sftp.CreateNewDirectoryAsync("/unit");
await using (var file = await sftp.CreateNewFileAsync("/unit/one", FileAccess.Write, null, ct))
    await file.WriteAsync("transfer"u8.ToArray(), ct);
await sftp.RenameAsync("/unit/one", "/unit/two", ct);
await using (var file = await sftp.OpenFileAsync("/unit/two", FileAccess.Read, null, ct))
{
    var b = new byte[8];
    await file!.ReadExactlyAsync(b, ct);
    Check(Encoding.UTF8.GetString(b) == "transfer", "SFTP roundtrip");
}
await sftp.DeleteFileAsync("/unit/two");
var data = new byte[1024 * 1024];
Random.Shared.NextBytes(data);
long progress = 0;
await using (var uploaded = await sftp.CreateNewFileAsync("/unit/test", FileAccess.Write, null, ct))
{
    await FileTransfer.CopyAsync(new MemoryStream(data), uploaded, data.Length, n => progress = n, ct);
    await uploaded.CloseAsync(ct);
}
await using (var remote = await sftp.OpenFileAsync("/unit/test", FileAccess.Read, null, ct))
{
    using var sink = new MemoryStream();
    await FileTransfer.CopyAsync(remote!, sink, data.Length, _ => { }, ct);
    Check(progress == data.Length && data.SequenceEqual(sink.ToArray()), "1 MiB SFTP / progress");
}
using (var cancel = new CancellationTokenSource())
{
    await using var remote = await sftp.OpenFileAsync("/unit/test", FileAccess.Read, null, ct);
    try
    {
        await FileTransfer.CopyAsync(remote!, Stream.Null, data.Length, _ => cancel.Cancel(), cancel.Token);
        throw new Exception("Cancellation ignored");
    }
    catch (OperationCanceledException) { Check(true, "transfer cancelled"); }
}
var sourceFolder = Directory.CreateDirectory(Path.Combine(root, "roundtrip"));
var subfolder = sourceFolder.CreateSubdirectory("docs");
var payload = Path.Combine(subfolder.FullName, "data.bin");
await File.WriteAllBytesAsync(payload, data, ct);
var uploadJob = new SftpTransfer(sftp, true, sourceFolder.FullName, "/unit/tree", true);
await uploadJob.RunAsync((_, _, _) => { }, ct);
var destination = Path.Combine(root, "returned");
await new SftpTransfer(sftp, false, destination, "/unit/tree", true).RunAsync((_, _, _) => { }, ct);
Check(File.ReadAllBytes(Path.Combine(destination,"docs","data.bin")).SequenceEqual(data), "nested folder transfer");
foreach (var up in new[] { true, false })
{
    var local = up ? payload : Path.Combine(root,"resumed.bin");
    var job = new SftpTransfer(sftp, up, local, up ? "/unit/resumed" : "/unit/test", false);
    using var pause = CancellationTokenSource.CreateLinkedTokenSource(ct);
    try { await job.RunAsync((_, pos, _) => { if(pos > 0) pause.Cancel(); }, pause.Token); }
    catch (OperationCanceledException) { }
    Check(job.CanResume, up ? "pause upload" : "pause download");
    long offset = -1;
    await job.RunAsync((_, pos, _) => { if (offset == -1) offset = pos; }, ct);
    if (up)
    {
        local = Path.Combine(root, "check.bin");
        await new SftpTransfer(sftp,false,local,"/unit/resumed",false).RunAsync((_,_,_)=>{},ct);
    }
    Check(offset > 0 && File.ReadAllBytes(local).SequenceEqual(data), up ? "resume upload" : "resume download");
}
try { SftpTransfer.CheckLocalName(@"..\escape"); throw new Exception("unsafe path"); }
catch (IOException) { Check(true,"invalid local filename blocked"); }
await sftp.DeleteDirectoryAsync("/unit/tree",recursive:true,cancellationToken:ct);
await sftp.DeleteFileAsync("/unit/resumed",ct);
await sftp.DeleteFileAsync("/unit/test");
await sftp.DeleteDirectoryAsync("/unit");
using var key = await ssh.ConnectAsync(h with { AuthType = Auth.PrivateKey, PrivateKeyPath = root + "/key", CredentialId = null }, ct);
Check(prompts == 1, "encrypted key / trust reuse");
int rounds = 0;
var keyboard = new SshService(store, (_, _, _) => Task.FromResult(false), (_, _, _) => throw new Exception("unexpected password"),
    (profile, challenge, _) =>
    {
        rounds++;
        var field = challenge.Prompts.Single();
        return Task.FromResult(new[] { field.Echo ? profile.Username : secret });
    });
using var interactive = await keyboard.ConnectAsync(h with { AuthType = Auth.Interactive, CredentialId = null }, ct);
Check(rounds == 2, "two-round keyboard-interactive");
var pipeName = "Aster-" + Guid.NewGuid().ToString("N");
var serving = LoopbackAgent.ServeAsync(root, pipeName, ct);
Environment.SetEnvironmentVariable("SSH_AUTH_SOCK", @"\\.\pipe\" + pipeName);
using var agent = await ssh.ConnectAsync(h with { AuthType = Auth.Agent, CredentialId = null }, ct);
await serving;
Check(prompts == 1, "SSH Agent named pipe");
using var jump = await ssh.ConnectAsync(h with { Id = Guid.NewGuid(), JumpId = h.Id, Port = target, CredentialId = null }, ct);
Check(prompts == 2, "jump");
foreach (var kind in Enum.GetValues<ForwardKind>())
{
    using var pick = new TcpListener(IPAddress.Loopback, 0);
    pick.Start();
    var listen = ((IPEndPoint)pick.LocalEndpoint).Port;
    pick.Stop();
    using var forward = await SshService.ForwardAsync(client, new(h.Id, kind, h.Host, listen, h.Host, target), ct);
    using var tcp = new TcpClient();
    await tcp.ConnectAsync(h.Host, listen, ct);
    var stream = tcp.GetStream();
    if (kind == ForwardKind.Socks)
    {
        await stream.WriteAsync(new byte[] { 5, 1, 0 }, ct);
        await stream.ReadExactlyAsync(new byte[2], ct);
        await stream.WriteAsync(new byte[] { 5, 1, 0, 1, 127, 0, 0, 1, (byte)(target >> 8), (byte)target }, ct);
        await stream.ReadExactlyAsync(new byte[10], ct);
    }
    var header = new byte[4];
    await stream.ReadExactlyAsync(header, ct);
    Check(Encoding.ASCII.GetString(header) == "SSH-", kind.ToString());
}
try
{
    using var bad = await new SshService(store, (_, _, _) => Task.FromResult(false), (_, _, _) => Task.FromResult(("invalid", false))).ConnectAsync(h with
    {
        CredentialId = null
    }, ct);
    throw new Exception("Unexpected success");
}
catch (Exception e) when (e.Message.Contains("auth", StringComparison.OrdinalIgnoreCase)) { Check(true, "wrong password"); }
// Password prompts use separate data so none of these checks can reuse the original credential.
var loginStore = new ProfileStore(Path.Combine(root, "password-login"));
var login = h with { Id = Guid.NewGuid(), CredentialId = null };
loginStore.Data.Hosts.Add(login);
await loginStore.SaveAsync();
SshService Login(string value, bool remember, bool trust = true) =>
    new(loginStore, (_, _, _) => Task.FromResult(trust), (_, _, _) => Task.FromResult((value, remember)));
bool NoLoginPassword() => loginStore.Data.Hosts.Single().CredentialId == null &&
    !Directory.Exists(Path.Combine(loginStore.Folder, "vault"));
try
{
    using var rejected = await Login(secret, true, false).ConnectAsync(login, ct);
    throw new Exception("Unexpected trust");
}
catch (Exception ex) when (ex.Message.Contains("trust", StringComparison.OrdinalIgnoreCase))
{ Check(NoLoginPassword(), "declined trust saves nothing"); }
try
{
    using var failed = await Login("incorrect", true).ConnectAsync(login, ct);
    throw new Exception("Unexpected login");
}
catch (Exception ex) when (ex.Message.Contains("auth", StringComparison.OrdinalIgnoreCase))
{ Check(NoLoginPassword(), "wrong password saves nothing"); }
using (var canceled = new CancellationTokenSource())
{
    canceled.Cancel();
    try
    {
        using var interrupted = await Login(secret, true).ConnectAsync(login, canceled.Token);
        throw new Exception("Cancellation ignored");
    }
    catch (OperationCanceledException) { Check(NoLoginPassword(), "canceled login saves nothing"); }
}
using (await Login(secret, false).ConnectAsync(login, ct))
    Check(NoLoginPassword(), "unchecked password remains temporary");
using (await Login(secret, true).ConnectAsync(login with { Id = Guid.NewGuid() }, ct))
    Check(NoLoginPassword(), "temporary host is not persisted");
var oldFile = loginStore.FileName + ".original";
File.Move(loginStore.FileName, oldFile);
Directory.CreateDirectory(loginStore.FileName);
bool warned = false;
var failingSave = new SshService(loginStore, (_, _, _) => Task.FromResult(false),
    (_, _, _) => Task.FromResult((secret, true)), passwordSaved: (_, result) => warned = result == null);
using (var connected = await failingSave.ConnectAsync(login, ct))
    Check(warned && !connected.Disconnected.IsCancellationRequested &&
        loginStore.Data.Hosts.Single().CredentialId == null &&
        !Directory.EnumerateFiles(Path.Combine(loginStore.Folder, "vault")).Any(),
        "failed save rolls back secret and keeps session");
Directory.Delete(loginStore.FileName);
File.Move(oldFile, loginStore.FileName);
using (await Login(secret, true).ConnectAsync(login, ct)) { }
loginStore.Data = await ProfileStore.ReadAsync(loginStore.FileName);
var remembered = loginStore.Data.Hosts.Single();
Check(remembered.CredentialId != null && await loginStore.ReadSecretAsync(remembered) == secret &&
    !File.ReadAllText(loginStore.FileName).Contains(secret), "opt-in persists encrypted password after login");
var nextLogin = new SshService(loginStore, (_, _, _) => Task.FromResult(false),
    (_, _, _) => throw new Exception("Unexpected password prompt"));
using (await nextLogin.ConnectAsync(remembered, ct))
    Check(true, "next login reuses credential after reload");
await ProfileStore.ExportAsync(Path.Combine(root, "saved-backup.json"), loginStore.Data, true);
var sanitized = await ProfileStore.ReadBackupAsync(Path.Combine(root, "saved-backup.json"));
Check(sanitized.Hosts.Single().CredentialId == null &&
    !File.ReadAllText(Path.Combine(root, "saved-backup.json")).Contains(secret), "saved login excluded from backup");
try
{
    await loginStore.RememberPasswordAsync(login, secret, ct);
    throw new Exception("Stale profile accepted");
}
catch (InvalidOperationException) { Check(loginStore.Data.Hosts.Single() == remembered, "stale save cannot overwrite new credentials"); }

// Rotate only the loopback fixture's password, leaving the saved profile untouched.
File.WriteAllText(Path.Combine(root, "rotate"), "");
var replacement = secret + "-changed";
int retries = 0;
SshService Retry(string? answer, bool update = true) =>
    new(loginStore, (_, _, _) => Task.FromResult(false), (profile, retry, _) =>
    {
        if (!retry || profile.Id != remembered.Id) throw new Exception("Unexpected password prompt");
        retries++;
        if (answer == null) throw new OperationCanceledException("Canceled replacement");
        return Task.FromResult((answer, update));
    });
async Task<bool> OriginalIntact() =>
    loginStore.Data.Hosts.Single() == remembered &&
    (await ProfileStore.ReadAsync(loginStore.FileName)).Hosts.Single() == remembered &&
    await loginStore.ReadSecretAsync(remembered) == secret;
async Task ExpectFailure(SshService service, string message, string? supplied = null)
{
    try { using var unexpected = await service.ConnectAsync(remembered, ct, supplied); }
    catch (Exception ex) when (!ct.IsCancellationRequested &&
        ex.GetBaseException().Message.Contains(message, StringComparison.OrdinalIgnoreCase)) { return; }
    throw new Exception("Expected login failure");
}
var noPassword = Path.Combine(root, "no-password");
File.WriteAllText(noPassword, "");
await ExpectFailure(Retry(replacement), "auth");
File.Delete(noPassword);
Check(retries == 0 && await OriginalIntact(), "disabled password method does not prompt for replacement");
await ExpectFailure(Retry(replacement), "auth", "one-time");
Check(retries == 0 && await OriginalIntact(), "one-time override does not trigger replacement");
await ExpectFailure(Retry(null), "Canceled replacement");
Check(retries == 1 && await OriginalIntact(), "canceled replacement retains original");
await ExpectFailure(Retry("incorrect"), "auth");
Check(retries == 2 && await OriginalIntact(), "incorrect replacement prompts only once and retains original");
using (await Retry(replacement, false).ConnectAsync(remembered, ct))
    Check(retries == 3 && await OriginalIntact(), "unchecked replacement works once without updating");

var fallback = new SshService(loginStore, (_, _, _) => Task.FromResult(false),
    (_, retry, _) => Task.FromResult((retry ? "rejected" : throw new Exception("Expected retry"), true)),
    (profile, challenge, _) => Task.FromResult(new[] { challenge.Prompts.Single().Echo ? profile.Username : secret }));
var withKeyboard = remembered with { AdditionalAuth = true };
await loginStore.SaveHostsAsync([withKeyboard]);
using (await fallback.ConnectAsync(withKeyboard, ct))
    Check(loginStore.Data.Hosts.Single() == withKeyboard && await loginStore.ReadSecretAsync(withKeyboard) == secret,
        "keyboard fallback cannot save rejected replacement");
await loginStore.SaveHostsAsync([remembered]);
File.Move(loginStore.FileName, oldFile);
Directory.CreateDirectory(loginStore.FileName);
using (var connected = await Retry(replacement).ConnectAsync(remembered, ct))
    Check(!connected.Disconnected.IsCancellationRequested && await loginStore.ReadSecretAsync(remembered) == secret &&
        Directory.EnumerateFiles(Path.Combine(loginStore.Folder, "vault")).Count() == 1,
        "failed replacement write preserves previous vault entry and live session");
Directory.Delete(loginStore.FileName);
File.Move(oldFile, loginStore.FileName);
using (await Retry(replacement).ConnectAsync(remembered, ct)) { }
loginStore.Data = await ProfileStore.ReadAsync(loginStore.FileName);
var updated = loginStore.Data.Hosts.Single();
Check(retries == 5 && updated.CredentialId != remembered.CredentialId &&
    await loginStore.ReadSecretAsync(updated) == replacement && await loginStore.ReadSecretAsync(remembered) == null &&
    !File.ReadAllText(loginStore.FileName).Contains(replacement), "successful rotation replaces encrypted credential and removes old file");
using (await nextLogin.ConnectAsync(updated, ct))
    Check(true, "reloaded replacement works without another prompt");
File.Delete(Path.Combine(root, "rotate"));

var path = root + "/trusted-hosts.json";
File.WriteAllText(path, File.ReadAllText(path).Replace("SHA256", "CHANGED"));
try
{
    using var bad = await ssh.ConnectAsync(h, ct);
    throw new Exception("Unexpected trust");
}
catch (Exception ex) when (ex.GetBaseException().Message.Contains("密钥已变化")) { Check(prompts == 2, "changed key blocked"); }
