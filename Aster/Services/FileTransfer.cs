namespace Aster;

internal static class FileTransfer
{
    public static async Task VerifyResumeAsync(Stream source, Stream target, long offset, long size, CancellationToken ct)
    {
        if (offset < 0 || offset > size)
            throw new IOException("断点位置无效。");
        // Check the last block before appending to our private, randomly named temporary file.
        int bytes = (int)Math.Min(offset, 65536);
        var original = new byte[bytes];
        var partial = new byte[bytes];
        source.Position = target.Position = offset - bytes;
        await source.ReadExactlyAsync(original, ct);
        await target.ReadExactlyAsync(partial, ct);
        if (!original.AsSpan().SequenceEqual(partial))
            throw new IOException("断点数据与源文件不一致。");
    }

    // Stream the file in fixed-size blocks. Progress updates are capped independently of throughput.
    public static async Task CopyAsync(Stream source, Stream target, long length, Action<long> report, CancellationToken ct)
    {
        long total = 0, updated = 0;
        var buffer = new byte[128 * 1024];
        int count;
        while ((count = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
            total += count;
            if (Environment.TickCount64 - updated < 80 && total != length)
                continue;
            updated = Environment.TickCount64;
            report(total);
        }
        ct.ThrowIfCancellationRequested();
        if (total != length)
            throw new IOException("文件大小已变化，请刷新后重试。");
        await target.FlushAsync(ct).ConfigureAwait(false);
    }
}
