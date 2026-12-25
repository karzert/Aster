using Aster;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

static class UpdateChecks
{
    sealed class Server(Func<Uri, HttpResponseMessage> get) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(get(request.RequestUri!));
        }
    }

    static void Pass(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    public static async Task RunAsync()
    {
        var lines = OnlineUpdate.NoteLines("## 新增功能\r\n- **上传**\n\n## 问题修复\n* 修复下载").ToArray();
        Pass(lines.SequenceEqual(new[] { ("新增功能", true), ("• 上传", false), ("问题修复", true), ("• 修复下载", false) }),
            "release notes show headings and bullets without markup");
        Pass(!OnlineUpdate.NoteLines(" \r\n").Any(), "empty release notes");
        byte[] data = RandomNumberGenerator.GetBytes(180000);
        var hash = Convert.ToHexStringLower(SHA256.HashData(data));
        object Item(string tag, bool prerelease = false, bool draft = false) => new
        {
            tag_name = tag, prerelease, draft, body = "更新记录",
            assets = new object[] { new { name = "Aster-Setup-x64.exe", size = data.Length, digest = "sha256:" + hash },
                new { name = "Aster-Setup-x64.exe.sig", size = 64 } }
        };
        var json = JsonSerializer.SerializeToUtf8Bytes(new[] {
            Item("v1.9.1"), Item("v2.0.0-preview.1", true), Item("v3.0.0", draft:true),
            Item("v1.10.0"), Item("v2.1.0-preview.1"), Item("v9.0.0/evil")
        });
        Pass(OnlineUpdate.Select(json,"1.9.0")?.Tag == "v1.10.0", "stable uses highest stable numeric version");
        Pass(OnlineUpdate.Select(json,"1.10.0") == null, "stable ignores preview, draft and malformed tags");
        Pass(OnlineUpdate.Select(json,"2.0.0-preview.1") == null, "no downgrade or same version");
        var update = OnlineUpdate.Select(json,"1.9.0-preview.1")!;
        Pass(update.Tag == "v2.0.0-preview.1", "preview receives newer previews");
        Pass(OnlineUpdate.Select(JsonSerializer.SerializeToUtf8Bytes(new[] { Item("v2.0.1") }), "2.0.0-preview.1")?.Tag == "v2.0.1",
            "preview can move to stable");
        try
        {
            OnlineUpdate.Select(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(json).Replace(".exe.sig", ".other")), "1.8.0");
            throw new Exception("Unsigned release accepted");
        }
        catch (InvalidDataException) { Pass(true, "unsigned release blocked"); }

        try
        {
            var legacy = Encoding.UTF8.GetString(json).Replace("Aster-Setup-x64.exe", "Aster-x64.msi");
            OnlineUpdate.Select(Encoding.UTF8.GetBytes(legacy), "1.8.0");
            throw new Exception("Legacy installer accepted");
        }
        catch (InvalidDataException) { Pass(true, "legacy MSI cannot replace the EXE"); }

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] signature = key.SignData(Encoding.UTF8.GetBytes($"karzert/Aster {update.Tag} Aster-Setup-x64.exe {hash}"), HashAlgorithmName.SHA256);
        string folder = Directory.CreateTempSubdirectory("AsterUpdate-").FullName;
        var progress = new Progress<int>();
        try
        {
            byte[] content = data;
            string? redirect = null;
            using var client = new HttpClient(new Server(uri =>
            {
                if (uri.AbsolutePath.EndsWith(".sig"))
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(signature) };
                if (redirect != null && uri.Host == "github.com")
                    return new(HttpStatusCode.Found) { Headers = { Location = new Uri(redirect) } };
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(content) };
            }));
            async Task Reject(string test, CancellationToken ct = default)
            {
                try
                {
                    using var unexpected = await OnlineUpdate.DownloadAsync(client, key, folder, update, progress, ct);
                    throw new Exception("Accepted invalid file");
                }
                catch (Exception e) when (e is InvalidDataException || e is OperationCanceledException && ct.IsCancellationRequested)
                { Pass(!Directory.EnumerateFiles(folder).Any(), test); }
            }
            await Reject("cancel leaves no file", new CancellationToken(true));
            signature[0] ^= 1;
            await Reject("wrong publisher signature blocked");
            signature[0] ^= 1;
            redirect = "https://untrusted.invalid/file";
            await Reject("untrusted download redirect blocked");
            redirect = "http://release-assets.githubusercontent.com/file";
            await Reject("HTTP downgrade blocked");
            redirect = "https://release-assets.githubusercontent.com/file";
            content = data[..^1];
            await Reject("truncated file removed");
            content = [..data, 0];
            await Reject("oversized file removed");
            content = data.ToArray();
            content[0] ^= 1;
            await Reject("corrupt file removed");
            content = data;
            using var file = await OnlineUpdate.DownloadAsync(client, key, folder, update, progress, default);
            Pass(Path.GetExtension(file.Name) == ".exe", "download is an executable");
            Pass(File.ReadAllBytes(file.Name).SequenceEqual(data), "signed download verified");
            try { using var write = File.OpenWrite(file.Name); throw new Exception("File not locked"); }
            catch (IOException) { Pass(true, "installer remains write-locked during confirmation"); }
        }
        finally { Directory.Delete(folder, true); }
    }
}
