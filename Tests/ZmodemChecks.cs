using System.Text;
using Aster;

internal static class ZmodemChecks
{
    public static async Task Interop(string tools)
    {
        using var temp = new TemporaryDirectory();
        string local = Directory.CreateDirectory(Path.Combine(temp.Path, "local")).FullName;
        string remote = Directory.CreateDirectory(Path.Combine(temp.Path, "remote")).FullName;
        string name = "测试.bin";
        var data = new byte[1024 * 1024 + 3];
        new Random(42).NextBytes(data);
        var path = Path.Combine(local, name);
        File.WriteAllBytes(path, data);
        var second = Path.Combine(local, "second.txt");
        File.WriteAllBytes(second, [1]);
        foreach (var command in new[] { "rz", "sz" })
        {
            var start = new System.Diagnostics.ProcessStartInfo(Path.GetFullPath(Path.Combine(tools, command + ".exe")))
            {
                WorkingDirectory = remote, UseShellExecute = false, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            start.ArgumentList.Add("-b");
            if (command == "sz")
            {
                start.ArgumentList.Add(name);
                start.ArgumentList.Add("second.txt");
            }
            using var process = System.Diagnostics.Process.Start(start)!;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var stderr = process.StandardError.ReadToEndAsync();
            var output = new MemoryStream();

            var modem = new Zmodem((b, ct) => process.StandardOutput.BaseStream.ReadAsync(b, ct).AsTask(),
                (b, ct) => process.StandardInput.BaseStream.WriteAsync(b, ct).AsTask())
            {
                Choose = (file, batch, ct) => Task.FromResult(file == null ? new[] { path, second } :
                    batch ? new[] { local } : throw new Exception("batch not detected")),
                Progress = (file, count, size) => { if (count < 0) Console.WriteLine(file); }
            };
            try
            {
                await modem.Pump(b => output.Write(b.Span), () => true, timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                if (process.ExitCode != 0) throw new Exception("lrzsz exit " + process.ExitCode);
                string target = command == "rz" ? Path.Combine(remote, name) : path;
                if (!File.ReadAllBytes(target).SequenceEqual(data)) throw new Exception("mismatch");
                Console.WriteLine("PASS " + command + " binary and Chinese filename");
                if (new FileInfo(Path.Combine(Path.GetDirectoryName(target)!, "second.txt")).Length != 1)
                    throw new Exception("second file");
                if (command == "rz")
                {
                    File.Delete(path);
                    File.Delete(second);
                }
            }
            finally
            {
                if (!process.HasExited) process.Kill();
                Console.WriteLine(await stderr);
                Console.WriteLine(Convert.ToHexString(output.ToArray().Take(60).ToArray()));
            }
        }
    }

    sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory().FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }

    public static async Task Run()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "a.txt");
            const string request = "**\x18" + "B00000000000000\r\n";
            const string ready = "**\x18" + "B0100000000aa51\r\n";
            const string position = "**\x18" + "B0900000000a87c\r\n";
            const string finish = "**\x18" + "B0800000000022d\r\n";
            const string info = "**\x18" + "B04000000008906\r\na.txt\0" + "3 0 0 0 1 3\0\x18k\u0097)";
            const string data = "**\x18" + "B0a0000000046ae\r\nabc\x18hiº";
            const string eof = "**\x18" + "B0b030000007723\r\n";

            async Task<string> RunWire(string wire, bool enabled = true, bool cancel = false)
            {
                var input = new MemoryStream(Encoding.Latin1.GetBytes(wire));
                var sent = new MemoryStream();
                var plain = new MemoryStream();
                var modem = new Zmodem((b, ct) => input.ReadAsync(b[..1], ct).AsTask(),
                    (b, ct) => sent.WriteAsync(b, ct).AsTask())
                {
                    Choose = (name, batch, ct) => Task.FromResult(cancel ? Array.Empty<string>() : new[] { path }),
                    Progress = (name, count, size) => { if (count == -2 && !cancel) throw new Exception(name); }
                };
                await modem.Pump(bytes => plain.Write(bytes.Span), () => enabled, default);
                if (Encoding.Latin1.GetString(plain.ToArray()) != (enabled ? "beforeafter" : wire))
                    throw new Exception("terminal output");
                return Encoding.Latin1.GetString(sent.ToArray());
            }

            var result = await RunWire("before" + request + info + data.Replace("abc", "xbc") + data + eof + finish + "OOafter");
            if (File.ReadAllText(path) != "abc" || result.Split(position).Length != 3) throw new Exception("retry");
            Console.WriteLine("PASS fragmented download, bad CRC retry, terminal recovery");
            result = await RunWire("before" + ready + position + ready + finish + "after");
            if (!result.Contains("abc\x18hiº") || !result.EndsWith("OO")) throw new Exception("upload");
            Console.WriteLine("PASS upload and finish");
            result = await RunWire("before" + ready + "after", cancel: true);
            if (!result.StartsWith("\x18\x18")) throw new Exception("cancel");
            Console.WriteLine("PASS cancel");
            File.Delete(path);
            var emptyInfo = info.Replace("3 0 0 0 1 3\0\x18k\u0097)", "0 0 0 0 1 0\0\x18k\x01Ü");
            var emptyData = data.Replace("abc\x18hiº", "\x18hí®");
            await RunWire("before" + request + emptyInfo + emptyData + eof.Replace("0b030000007723", "0b00000000ecff") + finish + "OOafter");
            if (new FileInfo(path).Length != 0) throw new Exception("empty file");
            Console.WriteLine("PASS zero-length download");
            await RunWire(request, false);
            Console.WriteLine("PASS disabled detection");
        }
        finally { root.Delete(true); }
    }
}
