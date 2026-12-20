using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Aster;

// One log per pane. Absolute row IDs remain stable as incoming output advances the ring.
internal sealed partial class HistoryBuffer : IDisposable
{
    const int PageSize = 256;
    const int SegmentRows = 16384;
    const int Nonce = 12, Tag = 16;
    readonly object gate = new();
    readonly string directory;
    readonly int limit;
    readonly List<Page> pages = [];
    readonly List<string> tail = new(PageSize);
    readonly AesGcm cipher = new(RandomNumberGenerator.GetBytes(32), Tag);
    readonly HistoryDecoder decoder;
    FileStream? segment;
    long segmentStart;
    int chars;
    long end;
    long floor;
    Page? cached;
    string[] rows = [];
    bool disposed;

    sealed record Page(long First, int Count, FileStream File, long Offset, int Size, int PlainSize);
    public HistoryBuffer(int capacity, string directory)
    {
        this.directory = directory;
        limit = capacity;
        decoder = new HistoryDecoder(Append, Reset);
    }
    public int Capacity => limit;
    public int VisibleRows { get; set; } = 1;
    public int Columns { set => decoder.Columns = Math.Clamp(value, 2, 8192); }
    public bool Alternate => decoder.Alternate;
    public (long First, long End) Range
    {
        get { lock (gate) return (floor, end); }
    }

    public void Feed(ReadOnlySpan<char> data)
    {
        lock (gate)
        {
            if (!disposed) decoder.Feed(data);
        }
    }

    void Append(string line)
    {
        tail.Add(line);
        chars += line.Length;
        end++;
        if (tail.Count >= PageSize || chars >= 32768) Flush();
        floor = Math.Max(floor, end - limit - Math.Max(0, VisibleRows - 1));
        while (pages.Count != 0 && pages[0].First + pages[0].Count <= floor)
        {
            var old = pages[0];
            pages.RemoveAt(0);
            if (old.File != segment && (pages.Count == 0 || pages[0].File != old.File)) old.File.Dispose();
        }
    }

    void Flush()
    {
        var first = end - tail.Count;
        if (segment == null || first - segmentStart >= SegmentRows || segment.Length >= 8 * 1024 * 1024)
        {
            Directory.CreateDirectory(directory);
            segment = new FileStream(Path.Combine(directory, $"{Guid.NewGuid():N}.cache"), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose | FileOptions.RandomAccess);
            segmentStart = first;
        }
        byte[] plain = Encoding.UTF8.GetBytes(string.Join('\n', tail));
        byte[] compressed = new byte[BrotliEncoder.GetMaxCompressedLength(plain.Length)];
        if (!BrotliEncoder.TryCompress(plain, compressed, out var size, quality: 1, window: 17))
            throw new IOException("无法压缩历史记录。");
        byte[] block = new byte[Nonce + Tag + size];
        RandomNumberGenerator.Fill(block.AsSpan(0, Nonce));
        cipher.Encrypt(block.AsSpan(0, Nonce), compressed.AsSpan(0, size), block.AsSpan(Nonce + Tag), block.AsSpan(Nonce, Tag));
        var offset = segment.Position;
        segment.Write(block);
        pages.Add(new(first, tail.Count, segment, offset, block.Length, plain.Length));
        tail.Clear();
        chars = 0;
    }

    string[] Decode(Page page)
    {
        if (cached == page) return rows;
        var block = new byte[page.Size];
        int read = 0;
        while (read < block.Length)
        {
            int n = RandomAccess.Read(page.File.SafeFileHandle, block.AsSpan(read), page.Offset + read);
            if (n == 0) throw new EndOfStreamException();
            read += n;
        }
        byte[] compressed = new byte[block.Length - Nonce - Tag];
        cipher.Decrypt(block.AsSpan(0, Nonce), block.AsSpan(Nonce + Tag), block.AsSpan(Nonce, Tag), compressed);
        byte[] plain = new byte[page.PlainSize];
        if (!BrotliDecoder.TryDecompress(compressed, plain, out var len) || len != plain.Length)
            throw new InvalidDataException("历史缓存不完整。");
        rows = Encoding.UTF8.GetString(plain).Split('\n');
        cached = page;
        return rows;
    }

    public string[] Read(long first, int count)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (first < floor || first > end) throw new InvalidOperationException("所选历史已滚出缓存。");
            var result = new string[(int)Math.Min(count, end - first)];
            int lo = 0, hi = pages.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (pages[mid].First + pages[mid].Count <= first) lo = mid + 1;
                else hi = mid;
            }
            int written = 0;
            while (written < result.Length && lo < pages.Count)
            {
                var page = pages[lo++];
                int skip = (int)(first + written - page.First);
                int take = Math.Min(page.Count - skip, result.Length - written);
                Array.Copy(Decode(page), skip, result, written, take);
                written += take;
            }
            if (written < result.Length)
                tail.CopyTo((int)(first + written - (end - tail.Count)), result, written, result.Length - written);
            return result;
        }
    }

    [GeneratedRegex(@"\x1b\[[\d;:]*m")]
    private static partial Regex Style();
    public static string Plain(string line) => line.Contains('\e') ? Style().Replace(line, "") : line;
    public long Find(string query, long start, bool backwards, CancellationToken token)
    {
        var (first, stop) = Range;
        var pos = Math.Clamp(start, first, stop);
        while (backwards ? pos > first : pos < stop)
        {
            token.ThrowIfCancellationRequested();
            long at = backwards ? Math.Max(first, pos - PageSize) : pos;
            var batch = Read(at, (int)Math.Min(PageSize, (backwards ? pos : stop) - at));
            for (int n = 0; n < batch.Length; n++)
            {
                int i = backwards ? batch.Length - n - 1 : n;
                if (Plain(batch[i]).Contains(query, StringComparison.OrdinalIgnoreCase)) return at + i;
            }
            if (batch.Length == 0) break;
            pos = backwards ? at : at + batch.Length;
        }
        return -1;
    }

    public void Export(TextWriter writer, CancellationToken token)
    {
        var (first, stop) = Range;
        for (long at = first; at < stop; at += PageSize)
        {
            token.ThrowIfCancellationRequested();
            foreach (var line in Read(at, (int)Math.Min(PageSize, stop - at)))
                writer.WriteLine(Plain(line));
        }
    }

    void Reset()
    {
        foreach (var file in pages.Select(page => page.File).Distinct())
            if (file != segment) file.Dispose();
        segment?.Dispose();
        segment = null;
        pages.Clear();
        tail.Clear();
        rows = [];
        cached = null;
        chars = 0;
        floor = end;
    }

    public void Clear()
    {
        lock (gate) { Reset(); decoder.Clear(); }
    }
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            Reset();
            decoder.Clear();
            cipher.Dispose();
        }
    }
}
