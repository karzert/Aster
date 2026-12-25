using Microsoft.Terminal.TerminalConnection;
using System.Threading.Channels;
using System.Text;
using Tmds.Ssh;
using Windows.Foundation;
using Windows.Foundation.Collections;

namespace Aster;

// TermControl supplies UTF-16 chunks. RemoteProcess maintains UTF-8 decoder state across reads.
internal sealed partial class SshConnection(SshService service, HostProfile host, string? secret) : ITerminalConnection
{
    readonly CancellationTokenSource stop = new();
    volatile Channel<string>? input;
    volatile Zmodem? transfer;
#if DESKTOP_CHECKS
    internal Zmodem TestModem => transfer!;
#endif
    internal Action<Zmodem>? ConfigureTransfer;
    internal bool Owns(Zmodem modem) => transfer == modem;
    volatile ConnectionState state;
    bool interrupted;
    readonly object sync = new();
    TerminalSize size = new(80, 30);
    RemoteProcess? shell;
    public SshClient? Client { get; private set; }
    public string? Error { get; private set; }
    public Guid SessionId { get; } = Guid.NewGuid();
    public ConnectionState State => state;
    internal bool CanReconnect => State == ConnectionState.Failed && interrupted && !stop.IsCancellationRequested;
    public event TypedEventHandler<ITerminalConnection, object>? StateChanged;
    public event TerminalOutputHandler? TerminalOutput;

    public void Initialize(ValueSet settings)
    {
        if (State != ConnectionState.NotConnected)
            throw new InvalidOperationException("会话已启动。");
        if (settings.TryGetValue("rows", out var rows) && settings.TryGetValue("columns", out var cols))
            Resize(Convert.ToUInt32(rows), Convert.ToUInt32(cols));
    }
    public void Start()
    {
        if (State != ConnectionState.NotConnected)
            return;
        Change(ConnectionState.Connecting);
        _ = RunAsync();
    }

    // Only the UI thread starts a retry, after the previous read and write loops ended.
    internal void Reconnect(HostProfile current)
    {
        if (!CanReconnect) return;
        host = current;
        interrupted = false;
        Error = null;
        Change(ConnectionState.Connecting);
        _ = RunAsync(reconnecting: true);
    }

    void Change(ConnectionState next)
    {
        state = next;
        StateChanged?.Invoke(this, null!);
    }

    public void Resize(uint rows, uint columns)
    {
        lock (sync)
        {
            size = new((int)Math.Max(1, columns), (int)Math.Max(1, rows));
            if (!stop.IsCancellationRequested && shell != null)
                shell.SetTerminalSize(size);
        }
    }

    public void WriteInput(char[] data)
    {
        var queue = input;
        if (transfer?.Busy == true || queue == null || State != ConnectionState.Connected) return;
        if (!queue.Writer.TryWrite(new string(data)) && queue == input)
        {
            Error = "输入队列已满，连接已中断。";
            Close();
        }
    }

    async Task RunAsync(bool reconnecting = false)
    {
        var token = stop.Token;
        try
        {
            var connecting = service.ConnectAsync(host, token, secret);
            secret = null;
            using var client = await connecting.ConfigureAwait(false);
            TerminalSize initial;
            lock (sync)
                initial = size;
            using var process = await client.ExecuteShellAsync(new ExecuteOptions
            {
                AllocateTerminal = true,
                TerminalType = "xterm-256color",
                TerminalSize = initial
            }, token).ConfigureAwait(false);
            lock (sync)
            {
                token.ThrowIfCancellationRequested();
                shell = process;
                if (!size.Equals(initial))
                    shell.SetTerminalSize(size);
            }
            Client = client;
            if (reconnecting)
                TerminalOutput?.Invoke("\r\n[SSH 已重新连接]\r\n".ToCharArray());
            // Each shell owns its queue. Never replay input from an earlier session.
            var queue = Channel.CreateBounded<string>(1024);
            input = queue;
            Change(ConnectionState.Connected);
            using var io = CancellationTokenSource.CreateLinkedTokenSource(token);
            using var gate = new SemaphoreSlim(1);
            var write = WriteAsync(process, queue.Reader, io, gate);
            try
            {
                var highlight = new SshHighlight();
                var buffer = new char[16385];
                var decoder = Encoding.UTF8.GetDecoder();
                var modem = new Zmodem(async (bytes, ct) =>
                    (await process.ReadAsync(bytes, bytes, ct).ConfigureAwait(false)).BytesRead,
                    async (bytes, ct) =>
                    {
                        await gate.WaitAsync(ct).ConfigureAwait(false);
                        try { await process.WriteAsync(bytes, ct).ConfigureAwait(false); }
                        finally { gate.Release(); }
                    });
                ConfigureTransfer?.Invoke(modem);
                transfer = modem;
                await modem.Pump(bytes =>
                {
                    int count = decoder.GetChars(bytes.Span, buffer, false);
                    if (count > 0) TerminalOutput?.Invoke(highlight.Render(buffer.AsSpan(0, count)));
                }, () => App.Options.ZmodemEnabled, io.Token).ConfigureAwait(false);
            }
            finally
            {
                lock (sync)
                    shell = null;
                input = null;
                queue.Writer.TryComplete();
                await write.ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (stop.IsCancellationRequested && ex is not OutOfMemoryException) { }
        catch (Exception ex)
        {
            // A remote shell exit is EOF. Only a lost transport after login is retryable.
            interrupted = Client != null && ex is SshConnectionClosedException;
            Error = ex.GetBaseException().Message;
        }
        finally
        {
            lock (sync)
                shell = null;
            Client = null;
            Change(Error == null ? ConnectionState.Closed : ConnectionState.Failed);
        }
    }

    async Task WriteAsync(RemoteProcess process, ChannelReader<string> reader, CancellationTokenSource io, SemaphoreSlim gate)
    {
        var token = io.Token;
        try
        {
            await foreach (var block in reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                await gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    if (transfer?.Busy != true) await process.WriteAsync(block, token).ConfigureAwait(false);
                }
                finally { gate.Release(); }
            }
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            await io.CancelAsync().ConfigureAwait(false);
            throw;
        }
    }

    public void Close()
    {
        _ = stop.CancelAsync();
    }
}
