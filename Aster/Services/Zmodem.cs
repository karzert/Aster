using System.Text;

namespace Aster;

internal sealed class Zmodem(Func<Memory<byte>, CancellationToken, Task<int>> read,
    Func<ReadOnlyMemory<byte>, CancellationToken, Task> write)
{
    const byte Escape = 24;
    const int Request = 0, Ready = 1, Ack = 3, FileInfo = 4, Nak = 6, Finish = 8,
        Position = 9, Data = 10, End = 11, Abort = 7, Cancel = 16;
    readonly byte[] buffer = new byte[16384];
    int start, end, pending;
    CancellationToken token;
    int escapes;
    bool discardBinary;
    public Func<string?, bool, CancellationToken, Task<string[]>>? Choose;
    public Action<string, long, long>? Progress;
    public bool Busy { get; private set; }
    public void Stop()
    {
        try { transfer?.Cancel(); }
        catch (ObjectDisposedException) { }
    }
    CancellationTokenSource? transfer;

    static ushort Crc(ushort crc, byte value)
    {
        crc ^= (ushort)(value << 8);
        for (int i = 0; i < 8; i++)
            crc = (ushort)((crc << 1) ^ ((crc & 32768) != 0 ? 0x1021 : 0));
        return crc;
    }

    static byte[] Header(int type, uint value)
    {
        byte[] bytes = [(byte)type, (byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24), 0, 0];
        ushort crc = 0;
        foreach (var b in bytes.AsSpan(0, 5)) crc = Crc(crc, b);
        bytes[5] = (byte)(crc >> 8);
        bytes[6] = (byte)crc;
        return Encoding.ASCII.GetBytes("**\x18" + "B" + Convert.ToHexStringLower(bytes) + "\r\n" +
            (type is Finish or Ack ? "" : "\x11"));
    }

    static (int Type, uint Value) Decode(ReadOnlySpan<byte> bytes)
    {
        ushort crc = 0;
        foreach (byte b in bytes) crc = Crc(crc, b);
        if (crc != 0) throw new InvalidDataException("ZMODEM 校验失败。");
        return (bytes[0], BitConverter.ToUInt32(bytes[1..]));
    }

    static bool IsHex(ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes)
            if (!char.IsAsciiHexDigit((char)b)) return false;
        return true;
    }

    static (int Type, uint Value) Hex(ReadOnlySpan<byte> bytes) =>
        Decode(Convert.FromHexString(Encoding.ASCII.GetString(bytes)));

    // Keep only a possible split handshake between reads. Ordinary output stays on the fast path.
    public async Task Pump(Action<ReadOnlyMemory<byte>> output, Func<bool> enabled, CancellationToken ct)
    {
        while (true)
        {
            if (start == end || pending != 0)
            {
                if (pending != 0) Buffer.BlockCopy(buffer, start, buffer, 0, pending);
                start = 0;
                var incoming = read(buffer.AsMemory(pending), ct);
                if (pending is 1 or 2 && !incoming.IsCompleted &&
                    await Task.WhenAny(incoming, Task.Delay(80, ct)) != incoming)
                {
                    output(buffer.AsMemory(0, pending));
                    start = pending;
                }
                end = pending + await incoming;
                if (end == pending)
                {
                    if (start < pending) output(buffer.AsMemory(start, pending - start));
                    return;
                }
                pending = 0;
            }
            if (discardBinary)
            {
                // A broken peer may still be sending a binary block after cancellation.
                while (start < end && buffer[start] == 0) start++;
                if (start == end) continue;
                discardBinary = false;
            }
            int index = enabled() ? Array.IndexOf(buffer, (byte)'*', start, end - start) : -1;
            if (index < 0) index = end;
            if (index > start) output(buffer.AsMemory(start, index - start));
            start = index;
            if (start == end) continue;
            int count = end - start;
            if (!"**\x18"u8.StartsWith(buffer.AsSpan(start, Math.Min(count, 3))) ||
                count >= 4 && buffer[start + 3] != 'B')
            {
                output(buffer.AsMemory(start++, 1));
                continue;
            }
            if (count > 4 && !IsHex(buffer.AsSpan(start + 4, Math.Min(count - 4, 14))))
            {
                output(buffer.AsMemory(start++, 1));
                continue;
            }
            if (count < 18)
            {
                pending = count;
                continue;
            }
            (int Type, uint Value) frame;
            try { frame = Hex(buffer.AsSpan(start + 4, 14)); }
            catch (Exception e) when (e is FormatException or InvalidDataException) { frame = (-1, 0); }
            if (frame.Type is not (Request or Ready) || Choose == null)
            {
                output(buffer.AsMemory(start++, 1));
                continue;
            }
            start += 18;
            using var source = CancellationTokenSource.CreateLinkedTokenSource(ct);
            transfer = source;
            token = source.Token;
            Busy = true;
            try
            {
                await Trailer();
                if (frame.Type == Request) await Receive();
                else await Send();
                Progress?.Invoke("传输完成", -1, 0);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is not OutOfMemoryException)
            {
                await write(Enumerable.Repeat(Escape, 10).Concat(Enumerable.Repeat((byte)8, 10)).ToArray(), ct);
                Progress?.Invoke(ex is OperationCanceledException ? "已取消传输" : ex.Message, -2, 0);
            }
            finally { Busy = false; transfer = null; }
        }
    }

    async ValueTask<byte> Byte()
    {
        token.ThrowIfCancellationRequested();
        if (start == end)
        {
            start = 0;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try { end = await read(buffer, timeout.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new IOException("传输超时。"); }
            if (end == 0) throw new EndOfStreamException();
        }
        byte b = buffer[start++];
        escapes = b == Escape ? escapes + 1 : 0;
        if (escapes >= 5) throw new OperationCanceledException();
        return b;
    }

    async Task Trailer()
    {
        if ((await Byte() & 127) != 13 || (await Byte() & 127) != 10)
            throw new InvalidDataException("无效的 ZMODEM 帧。");
        if (start < end && buffer[start] == 17) start++;
    }

    async ValueTask<int> Unescape()
    {
        byte b;
        do b = await Byte(); while (b is 17 or 19 or 145 or 147);
        if (b != Escape) return b;
        b = await Byte();
        return b switch { 108 => 127, 109 => 255, >= 104 and <= 107 => 256 + b, _ => b ^ 64 };
    }

    async Task<(int Type, uint Value)> Next()
    {
        for (int i = 0; i < 65536; i++)
        {
            if (await Byte() != '*') continue;
            byte kind;
            do kind = await Byte(); while (kind == '*');
            if (kind != Escape) continue;
            kind = await Byte();
            var bytes = new byte[7];
            if (kind == 'B')
            {
                var hex = new byte[14];
                for (int j = 0; j < hex.Length; j++) hex[j] = await Byte();
                bytes = Convert.FromHexString(Encoding.ASCII.GetString(hex));
                await Trailer();
            }
            else if (kind == 'A')
                for (int j = 0; j < bytes.Length; j++) bytes[j] = (byte)await Unescape();
            else throw new InvalidDataException("不支持的 ZMODEM 帧格式。");
            var result = Decode(bytes);
            if (result.Type is Abort or Cancel) throw new OperationCanceledException();
            return result;
        }
        throw new InvalidDataException("未收到有效的 ZMODEM 帧。");
    }

    Task Frame(int type, uint value = 0) => write(Header(type, value), token);

    async Task Packet(byte[] bytes, int count, byte marker)
    {
        using var stream = new MemoryStream(count * 2 + 6);
        void Put(byte b)
        {
            if ((b & 96) == 0 || b == 127 || b == 255)
            {
                stream.WriteByte(Escape);
                b = b switch { 127 => 108, 255 => 109, _ => (byte)(b ^ 64) };
            }
            stream.WriteByte(b);
        }
        ushort crc = 0;
        for (int i = 0; i < count; i++) { Put(bytes[i]); crc = Crc(crc, bytes[i]); }
        stream.WriteByte(Escape);
        stream.WriteByte(marker);
        crc = Crc(crc, marker);
        Put((byte)(crc >> 8));
        Put((byte)crc);
        if (marker == 107) stream.WriteByte(17);
        await write(stream.GetBuffer().AsMemory(0, (int)stream.Length), token);
    }

    async Task<(int Length, int Marker, bool Valid)> Block(byte[] bytes)
    {
        int count = 0;
        ushort crc = 0;
        while (true)
        {
            int value = await Unescape();
            if (value > 255)
            {
                crc = Crc(crc, (byte)value);
                crc = Crc(crc, (byte)await Unescape());
                crc = Crc(crc, (byte)await Unescape());
                return (count, value - 256, crc == 0);
            }
            if (count == bytes.Length)
            {
                discardBinary = true;
                throw new InvalidDataException("数据块过大。");
            }
            bytes[count++] = (byte)value;
            crc = Crc(crc, (byte)value);
        }
    }

    async Task Send()
    {
        var paths = await Choose!(null, false, token);
        if (paths.Length == 0) throw new OperationCanceledException();
        var bytes = new byte[8192];
        for (int i = 0; i < paths.Length; i++)
        {
            await using var file = System.IO.File.OpenRead(paths[i]);
            if (file.Length > uint.MaxValue) throw new IOException("单个文件须小于 4 GiB。");
            string name = Path.GetFileName(paths[i]);
            var info = Encoding.UTF8.GetBytes($"{name}\0{file.Length} 0 0 0 {paths.Length-i} {file.Length}\0");
            await Frame(FileInfo, 0x01000000);
            await Packet(info, info.Length, 107);
            var reply = await Next();
            while (reply.Type == Ready) reply = await Next();
            int retries = 0;
            while (reply.Type == Position && reply.Value <= file.Length)
            {
                if (++retries > 10) throw new IOException("已超过重传次数。");
                file.Position = reply.Value;
                await Frame(Data, reply.Value);
                while (true)
                {
                    int count = await file.ReadAsync(bytes, token);
                    bool last = file.Position == file.Length;
                    await Packet(bytes, count, last ? (byte)104 : (byte)106);
                    Progress?.Invoke(name, file.Position, file.Length);
                    if (last) break;
                    reply = await Next();
                    if (reply.Type != Ack || reply.Value != file.Position) break;
                }
                if (file.Position == file.Length)
                {
                    await Frame(End, (uint)file.Length);
                    reply = await Next();
                }
            }
            if (reply.Type != Ready) throw new IOException("服务器未确认接收文件。");
        }
        await Frame(Finish);
        if ((await Next()).Type != Finish) throw new IOException("传输结束确认失败。");
        await write("OO"u8.ToArray(), token);
    }

    async Task Receive()
    {
        var bytes = new byte[65536];
        string? folder = null;
        await Frame(Ready, 0x03000000);
        while (true)
        {
            var frame = await Next();
            if (frame.Type == Finish)
            {
                await Frame(Finish);
                if (await Byte() != 'O' || await Byte() != 'O') throw new IOException("传输结束确认失败。");
                return;
            }
            if (frame.Type == Request) { await Frame(Ready, 0x03000000); continue; }
            if (frame.Type != FileInfo) throw new InvalidDataException("未收到文件信息。");
            var block = await Block(bytes);
            if (!block.Valid) { await Frame(Nak); continue; }
            var fields = new UTF8Encoding(false, true).GetString(bytes, 0, block.Length).Split('\0');
            if (fields.Length < 2) throw new InvalidDataException("文件信息缺失。");
            var name = fields[0];
            SftpTransfer.CheckLocalName(name);
            var metadata = fields[1].Split(' ');
            long size = long.Parse(metadata[0]);
            if (size < 0 || size > uint.MaxValue) throw new IOException("文件大小超出支持范围。");
            bool batch = metadata.Length > 4 && int.TryParse(metadata[4], out int n) && n > 1;
            if (folder == null)
            {
                var paths = await Choose!(name, batch, token);
                if (paths.Length == 0) throw new OperationCanceledException();
                if (batch) folder = paths[0];
                else name = paths[0];
            }
            string path = folder == null ? name : Path.Combine(folder, name);
            if (System.IO.File.Exists(path)) throw new IOException("目标文件已存在，请选择其他名称或目录。");
            var temp = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
            var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, true);
            try
            {
                await using (var file = stream)
                {
                    await Frame(Position);
                    int retries = 0;
                    while (true)
                    {
                        frame = await Next();
                        if (frame.Type == End && frame.Value == file.Position && file.Position == size) break;
                        if (frame.Type != Data || frame.Value != file.Position) throw new InvalidDataException("文件偏移不一致。");
                        while (true)
                        {
                            block = await Block(bytes);
                            if (!block.Valid)
                            {
                                if (++retries > 10) throw new IOException("已超过重传次数。");
                                await Frame(Position, (uint)file.Position);
                                break;
                            }
                            if (file.Position + block.Length > size) throw new InvalidDataException("文件长度不一致。");
                            await file.WriteAsync(bytes.AsMemory(0, block.Length), token);
                            Progress?.Invoke(Path.GetFileName(path), file.Position, size);
                            if (block.Marker is 106 or 107) await Frame(Ack, (uint)file.Position);
                            if (block.Marker is 104 or 107) break;
                        }
                    }
                }
                System.IO.File.Move(temp, path);
            }
            finally { System.IO.File.Delete(temp); }
            await Frame(Ready, 0x03000000);
        }
    }
}
