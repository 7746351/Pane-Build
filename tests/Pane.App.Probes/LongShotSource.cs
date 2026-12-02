using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// 隐藏桌面里的独立进程窗口。先生成整页作为金样，再画当前视口和固定栏。
public sealed class LongShotSource : Form
{
    const int W=240, H=120, TopRows=8, BottomRows=6, Travel=192;
    readonly Bitmap page=new Bitmap(W,H+Travel,PixelFormat.Format32bppArgb);
    int offset;
    bool block;
    [DllImport("kernel32")] static extern uint SetErrorMode(uint mode);
    [DllImport("user32")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32")] static extern void NotifyWinEvent(uint ev,IntPtr hwnd,int obj,int child);

    LongShotSource(string golden)
    {
        AutoScaleMode=AutoScaleMode.None;
        FormBorderStyle=FormBorderStyle.None;
        ShowInTaskbar=false;
        StartPosition=FormStartPosition.Manual;
        Bounds=new Rectangle(60,60,W,H);
        using(var g=Graphics.FromImage(page))
        using(var font=new Font("Segoe UI",15,GraphicsUnit.Pixel))
        {
            g.Clear(Color.White);
            for(int y=0;y<page.Height;y++)
                using(var pen=new Pen(Color.FromArgb(y%251,(y*17)%255,(y*71)%255))) g.DrawLine(pen,0,y,9,y);
            for(int y=10;y<page.Height-20;y+=45)
            {
                g.FillRectangle(Brushes.CornflowerBlue,120,y,60,12);
                g.FillEllipse(Brushes.DarkGreen,185,y,33,23);
                g.DrawString("Page "+y,font,Brushes.Black,17,y);
            }
            g.FillRectangle(Brushes.Orange,0,0,W,TopRows);
            g.FillRectangle(Brushes.DarkSlateBlue,0,page.Height-BottomRows,W,BottomRows);
        }
        page.Save(golden,ImageFormat.Png);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.DrawImageUnscaled(page,0,-offset);
        g.FillRectangle(Brushes.Orange,0,0,W,TopRows);
        g.FillRectangle(Brushes.DarkSlateBlue,0,H-BottomRows,W,BottomRows);
    }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg==0x8001) { offset=Math.Max(0,Math.Min(Travel,m.WParam.ToInt32())); Refresh(); NotifyWinEvent(0x800e,Handle,-4,0); return; }
        if (m.Msg==0x8002) { block=m.WParam!=IntPtr.Zero; return; }
        if (m.Msg==0x20a) { if(!block) offset=Math.Min(Travel,offset+32); Refresh(); return; }
        base.WndProc(ref m);
    }
    protected override void Dispose(bool disposing) { if(disposing) page.Dispose(); base.Dispose(disposing); }

    public static IntPtr Start(string golden)
    {
        SetErrorMode(3);
        using(var ready=new ManualResetEventSlim())
        {
            IntPtr handle=IntPtr.Zero;
            Exception failure=null;
            var t=new Thread(delegate()
            {
                try {
                    SetThreadDpiAwarenessContext(new IntPtr(-4));
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                    using(var form=new LongShotSource(golden))
                    {
                        form.Shown+=(s,e)=>{handle=form.Handle; ready.Set();};
                        Application.Run(form);
                    }
                }
                catch(Exception e) { if(handle==IntPtr.Zero){failure=e;ready.Set();}else Console.Error.WriteLine(e.Message); }
            });
            t.IsBackground=true; t.SetApartmentState(ApartmentState.STA); t.Start();
            if(!ready.Wait(5000)) throw new TimeoutException();
            if(failure!=null) throw failure;
            return handle;
        }
    }
}
