using System.Runtime.InteropServices;

namespace Pane.Services.Clipboard;

internal static partial class NativeClip
{
    internal static readonly int[] OpenRetryDelays = [50, 150, 400, 1000];

    internal static string FileList(IReadOnlyList<string> paths) => string.Join('\0', paths) + "\0\0";

    [DllImport("Pane.Native.dll", CharSet = CharSet.Unicode)]
    internal static extern int PaneClipWriteFormats(string? text, string? image, string? files, int chars,
        ClipboardWriteMode mode, byte[]? html, int htmlSize, byte[]? rtf, int rtfSize);
}
