using Aster;
using System.Diagnostics;

internal static class HistoryChecks
{
    static void Verify(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    public static void Run()
    {
        var directory = Directory.CreateTempSubdirectory("aster-").FullName;
        try
        {
            Verify(new Preferences().History == 100000, "default 100,000");
            new Profiles { Settings = new Preferences { History = 1000000 } }.Validate();
            try { new Profiles { Settings = new Preferences { History = 1000001 } }.Validate(); throw new Exception("limit"); }
            catch (InvalidDataException) { Verify(true, "1,000,000 upper limit"); }
            using (var log = new HistoryBuffer(100000, directory))
            {
                log.Feed("alpha\r\n\e[32m绿");
                log.Feed("色\e[0m\r\n25%\r100%\n\e[?10");
                log.Feed("49hsecret\n\e[?1049l\e]52;c;unsafe");
                log.Feed("\e\\done\n");
                Verify(log.Read(0,4).Select(HistoryBuffer.Plain).SequenceEqual(["alpha","绿色","100%","done"]), "split ANSI, OSC, CR progress and alternate screen");
                log.Columns = 5;
                log.Feed("中abc文\n");
                Verify(log.Read(4,2).SequenceEqual(["中abc","文"]), "wide text wraps");
                log.Clear();
                log.Columns = 160;
                for (int i = 0; i < 100010; i++) log.Feed($"default-{i}\r\n");
                Verify(log.Range == (16,100016) && log.Read(16,1)[0] == "default-10", "default cap exact after clear");
                log.Feed("\e[3J");
                Verify(log.Range.First == log.Range.End && !Directory.EnumerateFiles(directory).Any(), "erase and file removal");
            }
            using (var log = new HistoryBuffer(1000000, directory))
            {
                var before = GC.GetTotalMemory(true);
                var clock = Stopwatch.StartNew();
                const int count = 1100123;
                for (int i = 0; i < count; i++)
                    log.Feed($"row-{i:D7} INFO service processed request 你好 world.\r\n");
                var elapsed = clock.ElapsedMilliseconds;
                long memory = GC.GetTotalMemory(true) - before;
                var files = Directory.GetFiles(directory);
                long bytes = files.Sum(p => new FileInfo(p).Length);
                Console.WriteLine($"loaded={count} elapsedMs={elapsed} retainedManagedBytes={memory} diskBytes={bytes} files={files.Length}");
                Verify(log.Range == (100123,count), "sliding million line cap");
                long worst = 0;
                for (int n = 0; n < 500; n++)
                {
                    long first = n == 0 ? 100123 : n == 1 ? count - 32037 : n == 2 ? count - 60 : 100123 + n * 17011 % 999900;
                    clock.Restart();
                    var rows = log.Read(first,60);
                    worst = Math.Max(worst,clock.Elapsed.Ticks);
                    for(int j = 0; j < 60; j++)
                        if (!rows[j].StartsWith($"row-{first+j:D7} ")) throw new Exception($"Mismatch {first+j}");
                }
                Verify(true, $"500 seeks x 60 rows, slowest {TimeSpan.FromTicks(worst).TotalMilliseconds:F2} ms");
                Verify(log.Find("ROW-0100123", count, true, default) == 100123, "search backwards entire log");
                Verify(log.Find("row-1100122", 100123, false, default) == count - 1, "search forwards entire log");
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                try { log.Export(TextWriter.Null, cts.Token); throw new Exception("cancel"); }
                catch (OperationCanceledException) { Verify(true,"export cancelled"); }
                log.Export(TextWriter.Null,default);
                Verify(true,"stream export");
            }
            Verify(!Directory.EnumerateFiles(directory).Any(), "close deletes temporary history");
        }
        finally { Directory.Delete(directory); }
    }
}
