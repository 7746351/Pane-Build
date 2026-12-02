using System.Runtime.InteropServices;
using Pane.Contracts;

namespace Pane.Services;

// 已确认的前缀按条带保存，末帧单独保留。这样固定底栏始终只在输出的末尾出现一次。
internal sealed class ScreenshotLongShotDocument : IDisposable
{
    const int Budget = 64 << 20;
    readonly List<byte[]> blocks = [];
    readonly List<int> seams = [];
    readonly int rowsPerBlock, stride, previewWidth, previewHeight;
    FileStream? spill;
    int spilled, prefixRows, tailStart, fixedTop, fixedBottom, acceptedScrollbar;
    bool hasMatch, recovering;
    ScreenshotImage last;
    internal ScreenshotImage Tail => last;
    internal string? BackingFile => spill?.Name;
    public LongShotProgress Progress { get; private set; }

    internal ScreenshotLongShotDocument(ScreenshotImage first, int pw, int ph)
    {
        last = first;
        stride = checked(first.Width * 4);
        rowsPerBlock = Math.Min(1024, Math.Max(1, (1 << 22) / stride));
        previewWidth = Math.Clamp(pw, 1, first.Width);
        previewHeight = Math.Max(ph, 1);
        Progress = new(LongShotStatus.Ready, first.Width, first.Height, null, [], 0);
        Refresh(0, AtLimit ? LongShotStatus.Limit : LongShotStatus.Ready);
    }

    int Height => prefixRows + last.Height - tailStart;
    int MaxRows => (int)Math.Min(LongShotLimits.MaxHeight, LongShotLimits.MaxPixels / last.Width);
    bool AtLimit => Height >= MaxRows;

    internal void Status(LongShotStatus status) => Progress = Progress with { Status = status, Appended = 0 };

    internal int Accept(ScreenshotImage frame, bool automatic)
    {
        if (AtLimit) return 0;
        if (frame.Width != last.Width || frame.Height != last.Height) throw new ArgumentException(nameof(frame));
        var normal = automatic ? LongShotStatus.AutoScrolling : LongShotStatus.Stitching;
        if (frame.Pixels.AsSpan().SequenceEqual(last.Pixels))
        {
            if (recovering) { recovering = false; Status(normal); }
            return 0;
        }

        int width = frame.Width, height = frame.Height;
        int bar = Math.Min(Scrollbar(last), Scrollbar(frame));
        int compared = width - bar;
        var oldHashes = Signatures(last, compared);
        var newHashes = Signatures(frame, compared);
        bool Equal(int a, int b) => oldHashes[a] == newHashes[b] &&
            last.Pixels.AsSpan(a * stride, compared * 4).SequenceEqual(frame.Pixels.AsSpan(b * stride, compared * 4));
        int top = 0, bottom = 0;
        while (top < height && Equal(top, top)) top++;
        while (bottom < height - top && Equal(height - bottom - 1, height - bottom - 1)) bottom++;
        if (hasMatch)
        {
            if (top < fixedTop || bottom < fixedBottom) return Fail(LongShotStatus.Mismatch);
            top = fixedTop;
            bottom = fixedBottom;
        }
        int end = height - bottom, body = end - top;
        int minOverlap = Math.Clamp(height / 8, 4, 48);
        int? found = null;
        for (int shift = minOverlap - body; shift <= body - minOverlap; shift++)
        {
            if (shift == 0) continue;
            int start = Math.Max(top, top - shift), stop = Math.Min(end, end - shift);
            // 先比较稀疏行签名，再逐行逐像素复核整段重叠。纯色和周期性内容不能作为唯一锚点。
            if (oldHashes[start + shift] != newHashes[start] || oldHashes[stop - 1 + shift] != newHashes[stop - 1]) continue;
            var band = newHashes.AsSpan(start, stop - start);
            if (!band.SequenceEqual(oldHashes.AsSpan(start + shift, band.Length)) ||
                !band.ContainsAnyExcept(band[0])) continue;
            bool exact = true;
            for (int y = start; y < stop && exact; y++) exact = Equal(y + shift, y);
            if (!exact) continue;
            if (found.HasValue) return Fail(LongShotStatus.Mismatch);
            found = shift;
        }
        if (!found.HasValue) return Fail(LongShotStatus.Mismatch);
        int dy = found.Value;
        if (dy < 0) { recovering = false; Status(normal); return 0; }
        if (dy > height * 2 / 3) return Fail(LongShotStatus.TooFast);
        if (recovering) return 0;

        // 边缘偶然相同的空行仍属于正文。向外验证位移，把固定区缩到维持像素一致所需的最小值。
        if (!hasMatch)
        {
            while (top > 0 && Equal(top - 1 + dy, top - 1)) top--;
            while (bottom > 0 && Equal(height - bottom, height - bottom - dy)) bottom--;
        }
        int take = Math.Min(dy, MaxRows - Height);
        // 距离上限不足一整步时保留旧帧正文，再接新帧能容纳的正文和最后的底栏。
        int savedPrefix = prefixRows, savedTail = tailStart;
        try
        {
            if (take < dy)
            {
                Append(last.Pixels, tailStart, height - bottom - tailStart);
                Append(frame.Pixels, height - bottom - dy, take);
                tailStart = height - bottom;
            }
            else
            {
                Append(last.Pixels, tailStart, top + dy - tailStart);
                tailStart = top;
            }
        }
        catch
        {
            // 写临时文件失败后会停止采集，仍可读取此前已确认的全部行。
            prefixRows = savedPrefix;
            tailStart = savedTail;
            throw;
        }
        seams.Add(Height - take - bottom);
        last = frame;
        fixedTop = top;
        fixedBottom = bottom;
        acceptedScrollbar = hasMatch ? Math.Min(acceptedScrollbar, bar) : bar;
        hasMatch = true;
        Refresh(take, AtLimit ? LongShotStatus.Limit : normal);
        return take;
    }

    int Fail(LongShotStatus status) { recovering = true; Status(status); return 0; }

    static uint[] Signatures(ScreenshotImage image, int width)
    {
        var pixels = MemoryMarshal.Cast<byte, uint>(image.Pixels);
        var result = new uint[image.Height];
        int step = Math.Max(1, width / 64);
        for (int y = 0; y < result.Length; y++)
        {
            uint hash = 2166136261;
            for (int x = 0; x < width; x += step) hash = unchecked((hash ^ pixels[y * image.Width + x]) * 16777619);
            result[y] = hash;
        }
        return result;
    }

    // 滚动条须在窄边缘，具有贯穿多列的同色轨道和滑块，且各次采集位置一致。
    static int Scrollbar(ScreenshotImage image)
    {
        int w = image.Width, h = image.Height;
        var p = MemoryMarshal.Cast<byte, uint>(image.Pixels);
        int limit = Math.Min(w / 8, 32);
        for (int x = w - 1; x >= w - limit + 2; x--)
        {
            int runs = 1;
            uint track = p[x], thumb = track;
            bool fits = true;
            for (int y = 1; y < h && fits; y++)
            {
                uint c = p[y * w + x];
                if (c != p[(y - 1) * w + x]) runs++;
                if (c != track && thumb == track) thumb = c;
                fits = runs <= 3 && (c == track || c == thumb);
            }
            if (runs == 1) continue;
            if (!fits) return 0;
            int left = x;
            while (left > w - limit)
            {
                bool same = true;
                for (int y = 0; y < h && same; y++) same = p[y*w+left-1] == p[y*w+x];
                if (!same) break;
                left--;
            }
            return x - left >= 2 ? w - left : 0;
        }
        return 0;
    }

    void Append(byte[] source, int first, int count)
    {
        while (count > 0)
        {
            int offset = prefixRows % rowsPerBlock;
            if (offset == 0)
            {
                int size = rowsPerBlock * stride;
                if ((long)(blocks.Count + 1) * size > Budget && blocks.Count > 0)
                {
                    spill ??= new FileStream(SpillPath(), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                        4096, FileOptions.DeleteOnClose);
                    spill.Position = spill.Length;
                    spill.Write(blocks[0]);
                    var reuse = blocks[0];
                    blocks.RemoveAt(0);
                    blocks.Add(reuse);
                    spilled++;
                }
                else blocks.Add(GC.AllocateUninitializedArray<byte>(size));
            }
            int rows = Math.Min(count, rowsPerBlock - offset);
            Buffer.BlockCopy(source, first * stride, blocks[^1], offset * stride, rows * stride);
            prefixRows += rows;
            first += rows;
            count -= rows;
        }
    }

    static string SpillPath()
    {
        string dir = Path.Combine(Path.GetTempPath(), "Pane");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, $"longshot-{Guid.NewGuid():N}.tmp");
    }

    void ReadRow(int row, Span<byte> destination, int x = 0)
    {
        if (row >= prefixRows)
        {
            last.Pixels.AsSpan((tailStart + row - prefixRows) * stride + x * 4, destination.Length).CopyTo(destination);
            return;
        }
        int block = row / rowsPerBlock;
        if (block < spilled)
        {
            spill!.Position = (long)row * stride + x * 4;
            spill.ReadExactly(destination);
        }
        else blocks[block - spilled].AsSpan(row % rowsPerBlock * stride + x * 4, destination.Length).CopyTo(destination);
    }

    void Refresh(int added, LongShotStatus status)
    {
        int w = last.Width, h = Height, pw = previewWidth;
        double scale = (double)pw / w;
        int ScaledHeight(int rows) => (int)(((long)rows*pw+w-1)/w);
        int scaled = ScaledHeight(h), ph = Math.Min(previewHeight, scaled);
        int origin = scaled - ph;
        byte[] pixels = new byte[pw * ph * 4], row = new byte[stride];
        // 每个目标像素累加其覆盖的源像素，保留缩小后的文字和细线。
        int reused = 0;
        if (added > 0 && acceptedScrollbar == 0 && Progress.Preview is { } previous)
        {
            int oldOrigin = ScaledHeight(Progress.Height) - previous.Height;
            int unchanged = (int)((long)seams[^1]*pw/w);
            reused = Math.Clamp(unchanged-origin,0,ph);
            if (reused > 0) previous.Pixels.AsSpan((origin-oldOrigin)*pw*4,reused*pw*4).CopyTo(pixels);
        }
        long[] sums = new long[pw * 3];
        for (int py = reused; py < ph; py++)
        {
            Array.Clear(sums);
            int y0 = (int)((long)(origin+py)*w/pw), y1 = Math.Min(h,(int)((long)(origin+py+1)*w/pw));
            for (int y = y0; y < y1; y++)
            {
                ReadRow(y, row);
                for (int px = 0; px < pw; px++)
                {
                    int x0=(int)((long)px*w/pw), x1=(int)((long)(px+1)*w/pw);
                    for (int x = x0; x < x1; x++)
                    {
                        sums[px*3] += row[x*4];
                        sums[px*3+1] += row[x*4+1];
                        sums[px*3+2] += row[x*4+2];
                    }
                }
            }
            for (int px = 0; px < pw; px++)
            {
                long n = ((long)(px+1)*w/pw - (long)px*w/pw) * (y1-y0);
                for (int c = 0; c < 3; c++) pixels[(py*pw+px)*4+c] = (byte)((sums[px*3+c]+n/2)/n);
                pixels[(py*pw+px)*4+3] = 255;
            }
        }
        var visible = seams.Select(y => (int)Math.Round(y * scale) - origin).Where(y => y >= 0 && y < ph).ToArray();
        Progress = new(status, w, h, new(pw,ph,pixels), visible, Math.Clamp((int)Math.Round(added*scale),0,ph), fixedTop,fixedBottom);
    }

    internal (int Left, int Width) Crop(bool trim, CancellationToken ct)
    {
        int width = last.Width;
        if (!trim) return (0, width);
        byte[] first = new byte[stride], row = new byte[stride];
        ReadRow(0, first);
        int left = width, right = width - acceptedScrollbar;
        int end = right, rightCount = right;
        for (int y = 1; y < Height && (left > 0 || rightCount > 0); y++)
        {
            ct.ThrowIfCancellationRequested();
            ReadRow(y, row);
            int x = 0;
            while (x < left && Near(first, row, x)) x++;
            left = x;
            x = 0;
            while (x < rightCount && Near(first, row, end - x - 1)) x++;
            rightCount = x;
        }
        // 纯色选区没有可靠的内容边界，保留原宽。
        return left >= end - rightCount ? (0, width) : (left, end - rightCount - left);
    }

    static bool Near(byte[] a, byte[] b, int x) => Math.Abs(a[x*4]-b[x*4]) <= 2 &&
        Math.Abs(a[x*4+1]-b[x*4+1]) <= 2 && Math.Abs(a[x*4+2]-b[x*4+2]) <= 2;

    internal ScreenshotImage Compose(bool trim, CancellationToken ct)
    {
        var (x,w) = Crop(trim, ct);
        if ((long)w * Height > LongShotLimits.MaxComposePixels) throw new InvalidOperationException("长截图超过复制像素上限");
        byte[] image = GC.AllocateUninitializedArray<byte>(w * Height * 4);
        for (int y = 0; y < Height; y++)
        {
            ct.ThrowIfCancellationRequested();
            ReadRow(y, image.AsSpan(y*w*4,w*4), x);
        }
        return new(w,Height,image);
    }

    internal void WritePng(string staging, bool trim, CancellationToken ct)
    {
        var (x,w) = Crop(trim, ct);
        Marshal.ThrowExceptionForHR(ScreenshotLongShotNative.PngOpen(staging, w, Height, out var encoder));
        try
        {
            int rows = Math.Min(Height, Math.Max(1, (1<<20) / (w*4)));
            byte[] buffer = new byte[w*4*rows];
            for (int y = 0; y < Height; y += rows)
            {
                ct.ThrowIfCancellationRequested();
                int n = Math.Min(Height-y,rows);
                for (int i = 0; i < n; i++) ReadRow(y+i,buffer.AsSpan(i*w*4,w*4),x);
                Marshal.ThrowExceptionForHR(ScreenshotLongShotNative.PngRows(encoder, buffer, n, w * 4));
            }
            Marshal.ThrowExceptionForHR(ScreenshotLongShotNative.PngCommit(encoder));
        }
        finally { ScreenshotLongShotNative.PngClose(encoder); }
    }

    public void Dispose() { spill?.Dispose(); blocks.Clear(); }
}
