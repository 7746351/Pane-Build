using System;
using System.Drawing;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
using System.Runtime.InteropServices;

// 夹具由探针驱动进程绘制，采样的产品进程只负责录制。
public sealed class RecordTimerSource : Form
{
    [DllImport("kernel32")] static extern uint SetErrorMode(uint mode);
    static Thread worker;
    static RecordTimerSource active;
    readonly Stopwatch elapsed=Stopwatch.StartNew();
    protected override bool ShowWithoutActivation {get{return true;}}
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Color.FromArgb(34,102,153));
        int x=(int)(elapsed.ElapsedMilliseconds/4%1800);
        e.Graphics.FillRectangle(Brushes.Orange,x,48,120,80);
        e.Graphics.DrawString(elapsed.ElapsedMilliseconds.ToString(),Font,Brushes.White,16,16);
    }
    public static IntPtr Start(bool offscreen)
    {
        SetErrorMode(3);
        using(var ready=new ManualResetEventSlim()) {
            Exception failure=null; IntPtr handle=IntPtr.Zero;
            worker=new Thread(delegate(){
                try {
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                    using(var form=new RecordTimerSource())
                    using(var timer=new System.Windows.Forms.Timer {Interval=33}) {
                        active=form;
                        form.FormBorderStyle=FormBorderStyle.None;form.ShowInTaskbar=false;
                        form.StartPosition=FormStartPosition.Manual;
                        int x=offscreen?SystemInformation.VirtualScreen.Left-2300:32;
                        form.Bounds=new Rectangle(x,32,1920,1080);form.DoubleBuffered=true;
                        timer.Tick+=(s,e)=>form.Invalidate();
                        form.Shown+=(s,e)=>{handle=form.Handle;timer.Start();ready.Set();};
                        Application.Run(form);
                    }
                } catch(Exception e) {failure=e;if(handle==IntPtr.Zero)ready.Set();else Console.Error.WriteLine(e.GetType().Name);}
            });
            worker.SetApartmentState(ApartmentState.STA);worker.IsBackground=true;worker.Start();
            if(!ready.Wait(5000))throw new TimeoutException();
            if(failure!=null)throw failure;
            return handle;
        }
    }
    public static void Stop()
    {
        if(active!=null && !active.IsDisposed)active.BeginInvoke((Action)active.Close);
        if(worker!=null && !worker.Join(3000))throw new TimeoutException();
    }
}
