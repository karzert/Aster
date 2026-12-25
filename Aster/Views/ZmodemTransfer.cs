using Windows.Storage.Pickers;
using System.Diagnostics;

namespace Aster;

public sealed partial class MainWindow
{
    readonly SemaphoreSlim pickerLock = new(1);

    async Task<string[]> ChooseTransfer(string? name, bool batch, CancellationToken token)
    {
        await pickerLock.WaitAsync(token);
        try
        {
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (name == null)
            {
                var picker = new FileOpenPicker { SettingsIdentifier = "AsterUpload" };
                WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
                picker.FileTypeFilter.Add("*");
                var files = await picker.PickMultipleFilesAsync().AsTask(token);
                token.ThrowIfCancellationRequested();
                return files.Select(file => file.Path).ToArray();
            }
            if (!Options.AskDownloadPath)
            {
                var downloads = Windows.Storage.UserDataPaths.GetDefault().Downloads;
                Directory.CreateDirectory(downloads);
                return [batch ? downloads : Path.Combine(downloads, name)];
            }
            if (batch)
            {
                var picker = new FolderPicker();
                WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
                picker.FileTypeFilter.Add("*");
                var folder = await picker.PickSingleFolderAsync().AsTask(token);
                return folder == null ? [] : [folder.Path];
            }
            var save = new Microsoft.Windows.Storage.Pickers.FileSavePicker(AppWindow.Id)
            {
                SuggestedFileName = name
            };
            var target = await save.PickSaveFileAsync().AsTask(token);
            return target == null ? [] : [target.Path];
        }
        finally { pickerLock.Release(); }
    }

    void AttachTransfer(Pane pane, Zmodem modem)
    {
        var clock = new Stopwatch();
        string? currentFile = null;
        long lastUpdate = 0;
        bool upload = false;
        Grid? panel = null;
        Grid? previous = null;
        TextBlock status = null!;
        ProgressBar bar = null!;
        Button action = null!;
        modem.Choose = (name, batch, ct) => OnUi(async () =>
        {
            upload = name == null;
            currentFile = null;
            return await ChooseTransfer(name, batch, ct);
        });
        modem.Progress = (name, done, size) =>
        {
            if (done >= 0 && currentFile != name)
            {
                currentFile = name;
                clock.Restart();
                lastUpdate = -200;
            }
            if (done >= 0 && done != size && clock.ElapsedMilliseconds - lastUpdate < 150) return;
            lastUpdate = clock.ElapsedMilliseconds;
            double rate = Math.Max(1, done) / Math.Max(0.01, clock.Elapsed.TotalSeconds);
            DispatcherQueue.TryEnqueue(async () =>
            {
                if (pane.Connection is not SshConnection ssh || !ssh.Owns(modem)) return;
                if (previous != null)
                {
                    pane.View.Children.Remove(previous);
                    previous = null;
                }
                if (panel == null)
                {
                    status = Text("", 13);
                    status.TextWrapping = TextWrapping.NoWrap;
                    status.TextTrimming = TextTrimming.CharacterEllipsis;
                    bar = new ProgressBar();
                    action = Btn("取消", modem.Stop);
                    panel = Pair(Stack(status, bar), action);
                    // Resolve the background in the pane's theme, including light terminal schemes.
                    panel.Style = ThemeStyle("Surface");
                    panel.Padding = new(12, 6, 12, 6);
                    Grid.SetRow(panel, 1);
                    pane.View.Children.Add(panel);
                }
                if (done >= 0)
                {
                    bar.Value = size == 0 ? 100 : done * 100d / size;
                    status.Text = $"{(upload ? "上传" : "下载")}  {name}  {bar.Value:0}%  {done / 1048576d:0.##} / {size / 1048576d:0.##} MB  {rate / 1048576:0.##} MB/s  剩余 {(size - done) / rate:0} 秒";
                    return;
                }
                status.Text = name;
                bar.Visibility = Visibility.Collapsed;
                action.Content = "关闭";
                if (done == -1)
                {
                    action.Visibility = Visibility.Collapsed;
                    panel.Padding = new(12, 5, 12, 5);
                }
                var finished = panel;
                previous = finished;
                panel = null;
                action.Click += (_, _) => pane.View.Children.Remove(finished);
                if (done == -1)
                {
                    await Task.Delay(2500);
                    pane.View.Children.Remove(finished);
                }
            });
        };
    }
}
