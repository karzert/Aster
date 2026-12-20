using Tmds.Ssh;

namespace Aster;

// A job always belongs to the authenticated client that created it.
internal sealed class SftpTransfer(SftpClient client, bool upload, string local, string remote, bool folder)
{
    public string Title => (upload ? "上传  " : "下载  ") + Path.GetFileName(local);
    public bool Folder => folder;
    string? partial;
    long length;
    DateTimeOffset modified;
    public int Completed { get; private set; }
    public bool CanResume => !folder && partial != null;

    public async Task RunAsync(Action<string, long, long> report, CancellationToken token)
    {
        if (folder)
            await DirectoryAsync(local, remote, report, token, 0);
        else
            await FileAsync(local, remote, report, token);
    }

    async Task DirectoryAsync(string path, string server, Action<string, long, long> report, CancellationToken ct, int depth)
    {
        ct.ThrowIfCancellationRequested();
        if (depth >= 64)
            throw new IOException("目录嵌套过深。");
        if (upload)
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("不跟随目录链接。");
            await client.CreateNewDirectoryAsync(server, cancellationToken: ct);
            foreach (var entry in Directory.EnumerateFileSystemEntries(path))
            {
                ct.ThrowIfCancellationRequested();
                var attrs = File.GetAttributes(entry);
                if (attrs.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("目录中含链接，已停止传输。");
                var target = server + "/" + Path.GetFileName(entry);
                if (attrs.HasFlag(FileAttributes.Directory))
                    await DirectoryAsync(entry, target, report, ct, depth + 1);
                else
                    await FileAsync(entry, target, report, ct);
            }
        }
        else
        {
            if (Path.Exists(path)) throw new IOException("本地目标目录已存在。");
            var created = Directory.CreateDirectory(path);
            if (created.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("不能下载到目录链接。");
            var entries = client.GetDirectoryEntriesAsync(server, static (ref SftpFileEntry e) =>
                (Name: e.FileName.ToString(), Type: e.FileType),
                new Tmds.Ssh.EnumerationOptions { FollowDirectoryLinks = false, FollowFileLinks = false });
            await foreach (var entry in entries.WithCancellation(ct))
            {
                if (entry.Name is "." or "..") continue;
                CheckLocalName(entry.Name);
                var target = Path.Combine(path, entry.Name);
                var origin = server + "/" + entry.Name;
                if (entry.Type == UnixFileType.Directory)
                    await DirectoryAsync(target, origin, report, ct, depth + 1);
                else if (entry.Type == UnixFileType.RegularFile)
                    await FileAsync(target, origin, report, ct);
                else throw new IOException("目录中含链接或特殊文件，已停止传输。");
            }
        }
    }

    internal static void CheckLocalName(string name)
    {
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(name) || name.EndsWith('.') || name.EndsWith(' ') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || stem is "CON" or "NUL" or "AUX" or "PRN" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && "123456789¹²³".Contains(stem[3])))
            throw new IOException("文件名不适用于 Windows。");
    }

    async Task FileAsync(string path, string server, Action<string, long, long> report, CancellationToken ct)
    {
        var localFile = new FileInfo(path);
        var remoteFile = await client.GetAttributesAsync(server, false, null, ct);
        if (upload && remoteFile != null || !upload && localFile.Exists)
            throw new IOException("目标文件已存在，请先重命名。");
        if (upload && localFile.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            !upload && remoteFile?.FileType != UnixFileType.RegularFile)
            throw new IOException("仅传输普通文件。");
        var size = upload ? localFile.Length : remoteFile!.Length;
        var time = upload ? new DateTimeOffset(localFile.LastWriteTimeUtc) : remoteFile!.LastWriteTime;
        bool resume = partial != null;
        if (resume && (size != length || time != modified))
            throw new IOException("源文件已改变，不能继续。");
        length = size;
        modified = time;
        string temp = partial ?? (upload ? server[..(server.LastIndexOf('/') + 1)] + ".aster-" + Guid.NewGuid().ToString("N")
            : path + "." + Guid.NewGuid().ToString("N") + ".part");
        var options = new Tmds.Ssh.FileOpenOptions { Seekable = true };
        if (resume && upload && (await client.GetAttributesAsync(temp, false, null, ct))?.FileType != UnixFileType.RegularFile ||
            resume && !upload && File.GetAttributes(temp).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("临时文件无效。");
        await using (var remoteStream = upload && !resume
            ? await client.CreateNewFileAsync(temp, FileAccess.Write, options, ct)
            : await client.OpenFileAsync(upload ? temp : server, upload ? FileAccess.ReadWrite : FileAccess.Read, options, ct)
                ?? throw new FileNotFoundException())
        {
            if (upload) partial = temp;
            await using var localStream = new FileStream(upload ? path : temp, upload || resume ? FileMode.Open : FileMode.CreateNew,
                upload ? FileAccess.Read : FileAccess.ReadWrite, upload ? FileShare.Read : FileShare.None, 65536, true);
            partial = temp;
            Stream source = upload ? localStream : remoteStream;
            Stream target = upload ? remoteStream : localStream;
            long offset = resume ? upload ? await remoteStream.GetLengthAsync(ct) : localStream.Length : 0;
            if (offset > 0)
                await FileTransfer.VerifyResumeAsync(source, target, offset, size, ct);
            report(localFile.Name, offset, size);
            await FileTransfer.CopyAsync(source, target, size - offset, n => report(localFile.Name, n + offset, size), ct);
            await remoteStream.CloseAsync(ct);
        }
        ct.ThrowIfCancellationRequested();
        if (upload) await client.RenameAsync(temp, server, ct);
        else File.Move(temp, path);
        partial = null;
        Completed++;
    }

    public async Task DiscardAsync()
    {
        if (partial == null) return;
        if (upload) await client.DeleteFileAsync(partial);
        else File.Delete(partial);
        partial = null;
    }
}
