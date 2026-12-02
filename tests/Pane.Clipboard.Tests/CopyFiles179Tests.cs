using System.Runtime.InteropServices;
using Pane.Contracts;
using Pane.Localization;
using Pane.Services;
using Pane.Services.Clipboard;
using Pane.Settings;

static partial class Program
{
    static async Task CopyFiles179Tests()
    {
        var folder = Directory.CreateDirectory(TestResults.NewDirectory()).FullName;
        var file = Path.Combine(folder, "空 格.txt");
        File.WriteAllText(file, "");
        var missing = Path.Combine(folder, "缺失.txt");
        int calls = 0;
        ISelectionActions actions = new SelectionActions(writeFiles: (files, mode) =>
        {
            calls++;
            Check(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA, "文件在 STA 写入");
            Check(files == file + "\0" + folder + "\0\0", "文件和文件夹原样按序写入，双零结尾");
            Check(mode == ClipboardWriteMode.UserCopy, "文件使用主动复制模式");
            return true;
        });
        await actions.CopyFilesAsync([file, folder], default);
        try { await actions.CopyFilesAsync([file, missing], default); throw new Exception("应报告缺失路径"); }
        catch (FileNotFoundException e) { Check(e.Message == Strings.Files_CopyMissing, "路径缺失提示"); }
        try { await actions.CopyFilesAsync([], default); throw new Exception("应拒绝空列表"); }
        catch (ArgumentException) { Check(calls == 1, "缺失路径和空列表均未写入"); }

        int attempts = 0;
        actions = new SelectionActions(writeFiles: (_, _) => { attempts++; return false; });
        try { await actions.CopyFilesAsync([file], default); throw new Exception("应报告写入失败"); }
        catch (TimeoutException e) { Check(attempts == 5 && e.Message == Strings.Clipboard_WriteFailed, "重试耗尽后提示写入失败"); }

        using var cancel = new CancellationTokenSource();
        var attempted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        attempts = 0;
        actions = new SelectionActions(writeFiles: (_, _) => { attempts++; attempted.TrySetResult(); return false; });
        var copy = actions.CopyFilesAsync([file], cancel.Token);
        await attempted.Task;
        cancel.Cancel();
        try { await copy; throw new Exception("应取消复制"); }
        catch (OperationCanceledException) { Check(attempts == 1, "取消后不再尝试写入"); }
    }

    static void CopyFiles179Clipboard()
    {
        var folder = Directory.CreateDirectory(TestResults.NewDirectory()).FullName;
        string[] paths = [Path.Combine(folder, "乙.txt"), Path.Combine(folder, "甲.txt")];
        foreach (string path in paths) File.WriteAllText(path, "");
        var settings = new SettingsStore(folder, Defaults());
        using var source = new WindowsClipboardSource(settings, false);
        using var history = new ClipboardHistory(settings, source, new FakeWriter(), new WindowsClipboardImages());
        history.Ready.GetAwaiter().GetResult();
        ISelectionActions actions = new SelectionActions();
        actions.CopyFilesAsync(paths, default).GetAwaiter().GetResult();
        Check(SpinWait.SpinUntil(() => history.Snapshot().Count > 0, 3000), "监听收到主动复制");
        source.Stop();
        var entry = history.Snapshot().Single();
        Check(entry.Kind == ClipKind.Files && entry.Source == "Pane" && paths.SequenceEqual(entry.Files!),
            "历史只有一条文件记录，来源 Pane，路径顺序正确");
        CheckClipboardFiles(ClipboardWriteMode.UserCopy);
        WindowsClipboardWriter.Write(entry, ClipboardWriteMode.HistoryPaste);
        CheckClipboardFiles(ClipboardWriteMode.HistoryPaste);

        void CheckClipboardFiles(ClipboardWriteMode mode)
        {
            var reader = new WindowsClipboardCapture(settings);
            Check(reader.Open(), "打开独立窗口站剪贴板");
            try
            {
                bool Has(string name) => NativeClip.IsClipboardFormatAvailable(NativeClip.RegisterClipboardFormatW(name));
                Check(reader.Kind == "files" && paths.SequenceEqual(reader.Read(reader.Metadata()).Files!), "CF_HDROP 按序返回两个路径");
                Check(!NativeClip.IsClipboardFormatAvailable(13), "未写入 CF_UNICODETEXT");
                Check(Has("Pane.SourceClipboard") == (mode == ClipboardWriteMode.UserCopy)
                    && Has("Pane.OwnClipboard") == (mode == ClipboardWriteMode.HistoryPaste), "来源和自身标记符合写入模式");
                var effect = NativeClip.GetClipboardData(NativeClip.RegisterClipboardFormatW("Preferred DropEffect"));
                Check(NativeClip.GlobalSize(effect) >= sizeof(int), "放置效果含有 DWORD");
                var data = NativeClip.GlobalLock(effect);
                try { Check(data != 0 && Marshal.ReadInt32(data) == 1, "首选放置效果为复制"); }
                finally { if (data != 0) NativeClip.GlobalUnlock(effect); }
            }
            finally { reader.Close(); }
        }
    }
}
