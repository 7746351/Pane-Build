using Pane.Contracts;
using Pane.Services.Clipboard;
using Pane.Settings;

static partial class Program
{
    static async Task ImageFileTests()
    {
        int before = checks;
        string root = Directory.CreateDirectory(TestRoot()).FullName;
        string? previousTmp = Environment.GetEnvironmentVariable("TMP");
        try
        {
            Environment.SetEnvironmentVariable("TMP", root);
            Check(Path.TrimEndingDirectorySeparator(Path.GetTempPath()) == root, "临时文件使用独立测试目录");
            var settings = new SettingsStore(Path.Combine(root, "data"), Defaults());
            var source = new FakeSource();
            var writer = new FakeWriter();
            using var history = new ClipboardHistory(settings, source, writer, new WindowsClipboardImages());
            await history.Ready;
            byte[] png = Png(3, 2, 1);
            source.Emit(new(Png: png));
            var entry = history.Snapshot().Single();
            string cache = entry.ContentPath!;
            Check(Path.GetExtension(cache) == ".png", "测试原图存放在 .png 历史路径");

            string directory = Directory.CreateDirectory(Path.Combine(root, "Pane", "ClipboardImages")).FullName;
            string[] oldFiles = [".jpg", ".png", ".gif", ".webp", ".bmp"];
            foreach (var extension in oldFiles.Append(".txt"))
            {
                string path = Path.Combine(directory, "old" + extension);
                File.WriteAllText(path, "fixture");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-61));
            }
            string recent = Path.Combine(directory, "recent.jpg");
            File.WriteAllText(recent, "fixture");
            File.SetLastWriteTimeUtc(recent, DateTime.UtcNow.AddMinutes(-59));

            // JPEG、GIF、WebP、BMP 都是同一块 1×1 纯色的完整编码。
            (string extension, byte[] bytes)[] originals = [
                (".png", png),
                (".jpg", Convert.FromBase64String(
                    "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDAAgGBgcGBQgHBwcJCQgKDBQNDAsLDBkSEw8UHRofHh0aHBwgJC4nICIsIxwcKDcpLDAxNDQ0Hyc5PTgyPC4zNDL/" +
                    "2wBDAQkJCQwLDBgNDRgyIRwhMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjIyMjL/wAARCAABAAEDASIAAhEBAxEB/" +
                    "8QAFQABAQAAAAAAAAAAAAAAAAAAAAb/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/8QAFQEBAQAAAAAAAAAAAAAAAAAABQf/xAAUEQEAAAAAAAAAAAAAAAAAAAAA/9oADAMBAAIRAxEAPwCbAFKW/9k=")),
                (".gif", Convert.FromBase64String("R0lGODdhAQABAIEAANIoMgAAAAAAAAAAACwAAAAAAQABAAAIBAABBAQAOw==")),
                (".webp", Convert.FromBase64String("UklGRh4AAABXRUJQVlA4TBEAAAAvAAAAAAdQlEpXpv+BiOh/AAA=")),
                (".bmp", Convert.FromBase64String("Qk06AAAAAAAAADYAAAAoAAAAAQAAAAEAAAABABgAAAAAAAQAAADEDgAAxA4AAAAAAAAAAAAAMijSAA==")),
                (".png", "RIFF0000WAVE"u8.ToArray()),
                (".png", [0xff, 0xd8])
            ];
            string? saveSource = null, saveName = null;
            var actions = new ClipboardAttachmentActions(new UnusedAttachment(), saveDialog: (path, name) =>
            {
                (saveSource, saveName) = (path, name);
                return 1;
            });
            foreach (var (extension, bytes) in originals)
            {
                File.WriteAllBytes(cache, bytes);
                await history.PasteAsAsync(entry.Id, ClipPasteAs.ImageFile, 1, default);
                string path = writer.Entry!.Files!.Single();
                Check(Path.GetExtension(path) == extension, $"粘贴原图使用 {extension} 后缀");
                Check(File.ReadAllBytes(path).SequenceEqual(bytes), $"粘贴文件保留 {extension} 夹具全部字节");
                await actions.RunAsync("save-image", entry, default);
                Check(saveSource == cache && Path.GetExtension(saveName) == extension, $"另存原图使用原始文件和 {extension} 后缀");
            }
            foreach (var extension in oldFiles)
                Check(!File.Exists(Path.Combine(directory, "old" + extension)), $"清除超过一小时的 {extension}");
            Check(File.Exists(recent) && File.Exists(Path.Combine(directory, "old.txt")), "保留近期图片与无关文件");
        }
        finally { Environment.SetEnvironmentVariable("TMP", previousTmp); }
        Console.WriteLine($"PASS image files assertions={checks-before};systemClipboard=0");
    }
}
