using Pane.Localization;

namespace Pane.Services.Clipboard;

internal static class ClipboardImageFile
{
    // 历史缓存统一使用 .png。对外给出文件名时，按原图字节判断格式。
    internal static string FileName(FileStream source, DateTimeOffset copiedAt)
    {
        Span<byte> buffer = stackalloc byte[12];
        int count = source.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        source.Position = 0;
        string name = string.Format(Strings.Clipboard_ImageFileName, copiedAt.LocalDateTime);
        return Path.ChangeExtension(name, DetectExtension(buffer[..count]) ?? ".png");
    }

    static string? DetectExtension(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a])) return ".png";
        if (header.StartsWith((ReadOnlySpan<byte>)[0xff, 0xd8, 0xff])) return ".jpg";
        if (header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8)) return ".gif";
        if (header.Length >= 12 && header.StartsWith("RIFF"u8) && header[8..12].SequenceEqual("WEBP"u8)) return ".webp";
        if (header.StartsWith("BM"u8)) return ".bmp";
        return null;
    }

    internal static string CopyForPaste(string contentPath, DateTimeOffset copiedAt)
    {
        using var source = File.OpenRead(contentPath);
        string name = FileName(source, copiedAt);
        string directory = Path.Combine(Path.GetTempPath(), "Pane", "ClipboardImages");
        Directory.CreateDirectory(directory);
        var cutoff = DateTime.UtcNow.AddHours(-1);
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles())
        {
            if (file.Extension.ToLowerInvariant() is not (".png" or ".jpg" or ".gif" or ".webp" or ".bmp")) continue;
            try { if (file.LastWriteTimeUtc < cutoff) file.Delete(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        string stem = Path.GetFileNameWithoutExtension(name), extension = Path.GetExtension(name);
        for (int i = 0; ; i++)
        {
            string path = Path.Combine(directory, i == 0 ? name : $"{stem} ({i}){extension}");
            FileStream target;
            try { target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
            catch (IOException e) when ((e.HResult & 0xffff) is 80 or 183) { continue; }
            try { using (target) source.CopyTo(target); }
            catch { File.Delete(path); throw; }
            return path;
        }
    }
}
