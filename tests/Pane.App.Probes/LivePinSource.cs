// 由隐藏桌面启动器加载，确保 DWM 源与被测程序属于不同的进程。
using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using System.Runtime.InteropServices;

public sealed class LivePinSource : Form
{
    [DllImport("kernel32")] static extern uint SetErrorMode(uint mode);
    protected override bool ShowWithoutActivation { get { return true; } }
    [DllImport("user32")] static extern bool ShowWindow(IntPtr window,int command);
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        // 右半边作测试底色，实时贴图从左半边取色，半透明合成值可精确预测。
        e.Graphics.FillRectangle(Brushes.White,ClientSize.Width/2,0,ClientSize.Width,ClientSize.Height);
    }
    protected override void WndProc(ref Message message)
    {
        if(message.Msg==0x8008) { ShowWindow(Handle,7); return; }
        if(message.Msg==0x8009) { ShowWindow(Handle,4); return; }
        if(message.Msg==0x8007)
        {
            BackColor=Color.FromArgb(34,170,85);
            Refresh();
            return;
        }
        base.WndProc(ref message);
    }

    public static IntPtr Start()
    {
        SetErrorMode(3);
        using(var ready=new ManualResetEventSlim())
        {
            IntPtr handle=IntPtr.Zero;
            Exception failure=null;
            var thread=new Thread(delegate()
            {
                try
                {
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                    using(var form=new LivePinSource { FormBorderStyle=FormBorderStyle.None,
                        StartPosition=FormStartPosition.Manual,Bounds=new Rectangle(48,48,240,160),
                        TopMost=true,ShowInTaskbar=false,BackColor=Color.FromArgb(209,64,39) })
                    {
                        form.Shown+=(s,e)=>{handle=form.Handle;ready.Set();};
                        Application.Run(form);
                    }
                }
                catch(Exception e) { if(handle==IntPtr.Zero) { failure=e;ready.Set(); } else Console.Error.WriteLine(e); }
            });
            thread.IsBackground=true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            if(!ready.Wait(5000)) throw new TimeoutException();
            if(failure!=null) throw failure;
            return handle;
        }
    }
}
