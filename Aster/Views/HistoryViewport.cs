using Microsoft.Terminal.Control;
using Microsoft.Terminal.TerminalConnection;
using Microsoft.UI.Xaml.Controls.Primitives;
using System.Text;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.System;

namespace Aster;

// The live terminal always owns the connection. Earlier rows use the same renderer
// with a local, output-only connection. No replayed control input reaches the shell.
internal sealed partial class HistoryReplay : ITerminalConnection
{
    public Guid SessionId { get; } = Guid.NewGuid();
    public ConnectionState State { get; private set; }
    public event TypedEventHandler<ITerminalConnection, object>? StateChanged;
    public event TerminalOutputHandler? TerminalOutput;
    public void Initialize(ValueSet settings) { }
    public void Resize(uint rows, uint columns) { }
    public void WriteInput(char[] data) { }
    public void Start()
    {
        State = ConnectionState.Connected;
        StateChanged?.Invoke(this, null!);
    }
    public void Close() => State = ConnectionState.Closed;

#if DESKTOP_CHECKS
    internal void Feed(char[] data) => TerminalOutput?.Invoke(data);
#endif

    public void Load(string[] lines)
    {
        var output = new StringBuilder("\e[?25l\e[0m\e[2J\e[H\e[3J\e[?7l");
        for (int i = 0; i < lines.Length; i++)
        {
            if (i != 0) output.Append("\r\n");
            output.Append(lines[i]).Append("\e[0m");
        }
        TerminalOutput?.Invoke(output.ToString().ToCharArray());
    }
}

internal sealed class HistoryViewport : IDisposable
{
    readonly TermControl live;
    readonly ITerminalConnection connection;
    readonly ScrollBar bar = new() { Orientation = Orientation.Vertical, Width = 12, Minimum = 0, SmallChange = 1 };
    readonly Grid viewport = new();
    readonly CancellationTokenSource lifetime = new();
    readonly PointerEventHandler wheel;
    readonly HistoryReplay replay = new();
    TermControl? past;
    long position;
    bool repaint;
    int lastOffset;
    long searchBefore;
    string search = "";
    bool reviewing, disposed, failed;
    int refreshPending;
    double wheelRemainder;

    public Grid Root { get; } = new()
    {
        ColumnDefinitions = { new(), new() { Width = GridLength.Auto } }
    };
    public HistoryBuffer Log { get; }
    public TermControl Display => reviewing && past != null ? past : live;
    public bool Reviewing => reviewing;
    public bool Available => !failed && !disposed;
    public int Capacity => Log.Capacity;

    public HistoryViewport(TermControl terminal, ITerminalConnection source, int capacity)
    {
        live = terminal;
        connection = source;
        Log = new(capacity, Path.Combine(App.Store.Folder, "Cache", "History"));
        viewport.Children.Add(live);
        Root.Children.Add(viewport);
        Grid.SetColumn(bar, 1);
        Root.Children.Add(bar);
        Root.Background = Ink(TerminalSettings.Background);
        wheel = Wheel;
        viewport.AddHandler(UIElement.PointerWheelChangedEvent, wheel, true);
        viewport.PreviewKeyDown += KeyDown;
        live.SizeChanged += SizeChanged;
        live.Loaded += Loaded;
        bar.Scroll += OnScroll;
        connection.TerminalOutput += Output;
    }

    void OnScroll(object sender, ScrollEventArgs e)
    {
        if (e.ScrollEventType != ScrollEventType.EndScroll) Jump((long)Math.Round(e.NewValue));
    }

    void Output(char[] data)
    {
        if (failed || disposed) return;
        try { Log.Feed(data); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failed = true;
            Root.DispatcherQueue.TryEnqueue(() => Failure(ex));
        }
        // Coalesce bursts into a single UI refresh, without a timer on idle connections.
        if (Interlocked.Exchange(ref refreshPending, 1) == 0)
            Root.DispatcherQueue.TryEnqueue(RefreshSoon);
    }

    async void RefreshSoon()
    {
        await Task.Delay(50);
        Interlocked.Exchange(ref refreshPending, 0);
        if (!disposed) Sync();
    }

    void Loaded(object sender, RoutedEventArgs e) => Sync();
    void SizeChanged(object sender, SizeChangedEventArgs e)
    {
        repaint = true;
        Sync();
    }

    long Extra()
    {
        if (failed || Log.Alternate) return 0;
        var (first, end) = Log.Range;
        return Math.Max(0, end - first + 1 - live.BufferHeight);
    }

    public void Sync()
    {
        if (disposed || !live.IsLoaded || live.ViewHeight <= 0) return;
        Log.VisibleRows = live.ViewHeight;
        var cell = live.CharacterDimensions;
        if (cell.Width > 0)
            Log.Columns = (int)Math.Floor(Math.Max(1, live.ActualWidth - 20) / cell.Width);
        var (first, _) = Log.Range;
        long extra = Extra();
        bar.ViewportSize = bar.LargeChange = live.ViewHeight;
        bar.Maximum = Math.Max(0, live.BufferHeight - live.ViewHeight + extra);
        if (extra > 0 && live.ScrollOffset <= live.ViewHeight * 2) PrepareReplay();
        if (reviewing && (Log.Alternate || failed)) ReturnToLive();
        if (reviewing && (position < first || repaint)) Jump(Math.Max(0, position - first));
        lastOffset = live.ScrollOffset;
        bar.Value = reviewing ? Math.Max(0, position - first) : extra + live.ScrollOffset;
    }

    // Warm the read-only renderer only as the user approaches older rows.
    void PrepareReplay()
    {
        if (past != null) return;
        var settings = new TerminalSettings(replay: true);
        past = new TermControl(settings, settings, replay)
        {
            OwningHwnd = live.OwningHwnd, IsTabStop = false, AllowFocusOnInteraction = false,
            IsHitTestVisible = false, Opacity = 0
        };
        past.KeyBindings(new AppKeyBindings());
        past.WriteToClipboard += MainWindow.Copy;
        past.Loaded += ReplayLoaded;
        viewport.Children.Add(past);
    }

    void ReplayLoaded(object sender, RoutedEventArgs e)
    {
        Root.DispatcherQueue.TryEnqueue(() =>
        {
            if (reviewing && !disposed) Jump(position - Log.Range.First);
        });
    }

    public void Jump(long top)
    {
        if (disposed || !live.IsLoaded) return;
        var (first, _) = Log.Range;
        long extra = Extra();
        top = Math.Clamp(top, 0, Math.Max(0, extra + live.BufferHeight - live.ViewHeight));
        if (top >= extra)
        {
            live.ScrollViewport((int)(top - extra));
            lastOffset = live.ScrollOffset;
            if (extra > 0 && lastOffset <= live.ViewHeight * 2) PrepareReplay();
            ReturnToLive();
        }
        else
        {
            position = first + top;
            reviewing = true;
            PrepareReplay();
            if (past is { IsLoaded: true, ViewHeight: > 0 })
            {
                try
                {
                    // Render exactly one screen. A native post-layout scroll can otherwise
                    // override ScrollViewport when a new page first arrives.
                    replay.Load(Log.Read(position, past.ViewHeight));
                    repaint = false;
                    past.Opacity = 1;
                    past.IsHitTestVisible = true;
                }
                catch (InvalidOperationException) when (position < Log.Range.First) { repaint = true; }
                catch (Exception ex) when (ex is not OutOfMemoryException) { Failure(ex); }
            }
        }
        bar.Value = top;
    }

    void ReturnToLive()
    {
        if (!reviewing) return;
        reviewing = false;
        if (past != null)
        {
            past.Opacity = 0;
            past.IsHitTestVisible = false;
        }
        live.Focus(FocusState.Programmatic);
    }

    void Wheel(object sender, PointerRoutedEventArgs args)
    {
        if (disposed || failed || Log.Alternate) return;
        if (args.KeyModifiers.HasFlag(VirtualKeyModifiers.Control)) { Sync(); return; }
        var point = args.GetCurrentPoint(viewport).Properties;
        if (point.IsHorizontalMouseWheel) return;
        ScrollWheel(point.MouseWheelDelta);
        args.Handled = true;
    }

    internal void ScrollWheel(int wheelDelta)
    {
        // Native scrolling has already run. Only take over at the start of its buffer.
        if (!reviewing && (lastOffset > 0 || live.ScrollOffset > 0 || wheelDelta <= 0 || Extra() == 0))
        {
            Sync();
            return;
        }
        wheelRemainder += wheelDelta / 120d * 3;
        int delta = (int)wheelRemainder;
        wheelRemainder -= delta;
        if (delta != 0) Jump((reviewing ? position - Log.Range.First : Extra()) - delta);
    }

    void KeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (disposed || failed || Log.Alternate) return;
        bool shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (shift && args.Key is VirtualKey.PageUp or VirtualKey.PageDown or VirtualKey.Home or VirtualKey.End)
        {
            long top = reviewing ? position - Log.Range.First : Extra() + live.ScrollOffset;
            Jump(args.Key switch
            {
                VirtualKey.Home => 0, VirtualKey.End => long.MaxValue,
                VirtualKey.PageUp => top - Math.Max(1, live.ViewHeight - 1),
                _ => top + Math.Max(1, live.ViewHeight - 1)
            });
            args.Handled = true;
        }
        else if (reviewing && args.Key == VirtualKey.Escape)
        {
            Jump(long.MaxValue);
            args.Handled = true;
        }
        else if (reviewing && !shift && args.Key is not (VirtualKey.Control or VirtualKey.Menu or VirtualKey.Shift))
            Jump(long.MaxValue);
    }

    public void Refresh()
    {
        Root.Background = Ink(TerminalSettings.Background);
        if (past != null)
        {
            var settings = new TerminalSettings(replay: true);
            past.UpdateControlSettings(settings, settings);
            repaint = true;
        }
        Sync();
    }

    public void Clear()
    {
        ReturnToLive();
        Log.Clear();
        repaint = true;
        past?.ClearBuffer(ClearBufferType.All);
        searchBefore = 0;
        Sync();
    }

    void Failure(Exception ex)
    {
        if (disposed) return;
        failed = true;
        ReturnToLive();
        Log.Dispose();
        _ = Alert(Main, "历史缓存不可用", "当前会话继续使用原生缓冲区。\n" + ex.Message);
    }

    public async Task Find()
    {
        if (await Input(Main, "查找历史记录", search, "再次查找同一内容可定位到更早的匹配行") is not { Length: > 0 } term || disposed) return;
        var token = lifetime.Token;
        long end = Log.Range.End;
        long start = search == term && searchBefore > 0 ? searchBefore : end;
        search = term;
        var match = await Task.Run(() =>
        {
            var result = Log.Find(term, start, true, token);
            return result < 0 && start < end ? Log.Find(term, end, true, token) : result;
        }, token);
        if (disposed) return;
        if (match < 0) { await Alert(Main, "未找到匹配行", "可在终端查找当前屏幕尚未换行的内容。"); return; }
        searchBefore = match;
        Jump(match - Log.Range.First);
    }

    public async Task Export()
    {
        if (!await Confirm(Main, "导出历史记录？", "将导出已完成的输出行。纯文本可能包含敏感信息，请妥善保管。", "导出")) return;
        if (await Pick(Main, "Aster-history", ".txt") is not { } path || disposed) return;
        var token = lifetime.Token;
        await Task.Run(() =>
        {
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var writer = new StreamWriter(temp, false, Encoding.UTF8)) Log.Export(writer, token);
                File.Move(temp, path, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }, token);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        bar.Scroll -= OnScroll;
        lifetime.Cancel();
        lifetime.Dispose();
        connection.TerminalOutput -= Output;
        live.SizeChanged -= SizeChanged;
        live.Loaded -= Loaded;
        viewport.RemoveHandler(UIElement.PointerWheelChangedEvent, wheel);
        viewport.PreviewKeyDown -= KeyDown;
        if (past != null)
        {
            past.Loaded -= ReplayLoaded;
            past.WriteToClipboard -= MainWindow.Copy;
            past.Close();
        }
        viewport.Children.Clear();
        Root.Children.Clear();
        Log.Dispose();
    }
}
