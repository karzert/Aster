using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aster;

internal sealed record Release(string Tag, long Size, string Sha256, string Notes);

internal static class OnlineUpdate
{
    const string Repository = "karzert/Aster";
    const string FileName = "Aster-Setup-x64.exe";
    const long MaxSize = 300L * 1024 * 1024;
    static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(30),
        MaxResponseContentBufferSize = 4 * 1024 * 1024,
        DefaultRequestHeaders = { { "User-Agent", "Aster-Windows" } }
    };
    public static string Current => typeof(OnlineUpdate).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    public static async Task<Release?> CheckAsync(CancellationToken token)
    {
        var url = $"https://api.github.com/repos/{Repository}/releases?per_page=100";
        using var response = await Client.GetAsync(url, token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            throw new HttpRequestException("GitHub 暂时限制访问，请稍后重试。");
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"无法读取 GitHub 版本列表（{(int)response.StatusCode}）。");
        var json = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        return Select(json, Current);
    }

    internal static Release? Select(byte[] json, string current)
    {
        // Publish.ps1 requires a higher numeric version for every release.
        var best = Version.Parse(current.Split('-')[0]);
        bool previews = current.Contains("-preview.", StringComparison.Ordinal);
        using var data = JsonDocument.Parse(json);
        JsonElement selected = default;
        foreach (var item in data.RootElement.EnumerateArray())
        {
            if (item.GetProperty("draft").GetBoolean()) continue;
            bool preview = item.GetProperty("prerelease").GetBoolean();
            if (preview && !previews) continue;
            string tag = item.GetProperty("tag_name").GetString() ?? "";
            if (!Regex.IsMatch(tag, @"\Av[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,5}(-preview\.[1-9][0-9]{0,5})?\z") ||
                preview != tag.Contains('-')) continue;
            var version = Version.Parse(tag[1..].Split('-')[0]);
            if (version <= best || version.Major > 255 || version.Minor > 255 || version.Build > 65535) continue;
            selected = item;
            best = version;
        }
        if (selected.ValueKind == JsonValueKind.Undefined) return null;
        var name = selected.GetProperty("tag_name").GetString()!;
        var assets = selected.GetProperty("assets").EnumerateArray();
        var installer = assets.SingleOrDefault(a => a.GetProperty("name").GetString() == FileName);
        if (installer.ValueKind == JsonValueKind.Undefined ||
            !assets.Any(a => a.GetProperty("name").GetString() == FileName + ".sig" && a.GetProperty("size").GetInt64() == 64))
            throw new InvalidDataException("新版尚未提供完整的 x64 安装包和更新签名。");
        var size = installer.GetProperty("size").GetInt64();
        if (size is <= 0 or > MaxSize || !installer.TryGetProperty("digest", out var hash) ||
            hash.GetString() is not string digest || !Regex.IsMatch(digest, @"\Asha256:[a-f0-9]{64}\z"))
            throw new InvalidDataException("安装包大小或 SHA-256 校验信息无效。");
        var notes = selected.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
        return new(name, size, digest[7..], notes.Length > 2000 ? notes[..2000] + "…" : notes);
    }

    internal static IEnumerable<(string Text, bool Heading)> NoteLines(string notes)
    {
        foreach (var raw in notes.Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0) continue;
            bool heading = line.StartsWith("#");
            if (heading) line = line.TrimStart('#').Trim();
            if (line.StartsWith("- ") || line.StartsWith("* ")) line = "• " + line[2..];
            line = line.Replace("**", "").Replace("\u0060", "");
            if (line.Length > 0) yield return (line, heading);
        }
    }

    static async Task<HttpResponseMessage> OpenAsset(HttpClient client, string tag, string file, CancellationToken ct)
    {
        var url = new Uri($"https://github.com/{Repository}/releases/download/{tag}/{file}");
        for (int i = 0; i < 4; i++)
        {
            var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                var next = response.Headers.Location;
                if ((int)response.StatusCode is < 300 or >= 400 || next is not { IsAbsoluteUri: true } ||
                    next.Scheme != "https" || !next.IsDefaultPort || next.UserInfo.Length > 0 ||
                    next.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new InvalidDataException("GitHub 下载失败或返回了不受信任的地址。");
                url = next;
            }
        }
        throw new InvalidDataException("下载重定向次数过多。");
    }

    public static async Task<FileStream> DownloadAsync(Release release, IProgress<int> progress, CancellationToken token)
    {
        using var resource = typeof(OnlineUpdate).Assembly.GetManifestResourceStream("Aster.UpdateKey")!;
        using var reader = new StreamReader(resource);
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(reader.ReadToEnd()), out _);
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aster", "Updates");
        return await DownloadAsync(Client, key, folder, release, progress, token).ConfigureAwait(false);
    }

    internal static async Task<FileStream> DownloadAsync(HttpClient client, ECDsa key, string folder, Release release,
        IProgress<int> progress, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(10));
        var ct = limit.Token;
        using var signature = await OpenAsset(client, release.Tag, FileName + ".sig", ct).ConfigureAwait(false);
        await signature.Content.LoadIntoBufferAsync(64, ct).ConfigureAwait(false);
        var bytes = await signature.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        var payload = Encoding.UTF8.GetBytes($"{Repository} {release.Tag} {FileName} {release.Sha256}");
        if (bytes.Length != 64 || !key.VerifyData(payload, bytes, HashAlgorithmName.SHA256))
            throw new InvalidDataException("更新签名不匹配，已阻止安装。");

        using var response = await OpenAsset(client, release.Tag, FileName, ct).ConfigureAwait(false);
        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, $"Aster-{Guid.NewGuid():N}.exe");
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        try
        {
            int last = -1;
            var buffer = new byte[65536];
            int count;
            while ((count = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                if (output.Position + count > release.Size) throw new InvalidDataException("安装包超出预期大小。");
                await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                int percent = (int)(output.Position * 100 / release.Size);
                if (percent != last) progress.Report(last = percent);
            }
            await output.DisposeAsync().ConfigureAwait(false);
            // Reopen read-only and retain this lock through the installation decision.
            var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
            try
            {
                if (file.Length != release.Size ||
                    Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false)) != release.Sha256)
                    throw new InvalidDataException("安装包不完整或 SHA-256 校验失败，已阻止安装。");
                return file;
            }
            catch { file.Dispose(); throw; }
        }
        catch
        {
            output.Dispose();
            TryDelete(path);
            throw;
        }
    }

    public static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static void Launch(FileStream file)
    {
        var start = new ProcessStartInfo(file.Name)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(file.Name)!,
            ArgumentList = { "/NORESTART" }
        };
        using var process = Process.Start(start) ?? throw new IOException("无法启动 Aster 安装向导。");
    }
}
