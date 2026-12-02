using System.Runtime.InteropServices;
using Pane.Contracts;
using Pane.Settings;

namespace Pane.Services;

internal sealed partial class ScreenshotService
{
    public Task<ScreenshotImage> BeautifyAsync(ScreenshotImage image,ScreenshotBeautify style,double scale,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!style.Any) return Task.FromResult(image);
        return Task.Run(()=>Render(image,style,scale,ct),ct);
    }

    // 中心到圆角矩形边界的有符号距离，边沿一个物理像素内按覆盖率混合。
    static byte Coverage(int x,int y,int w,int h,double radius)
    {
        if (x<0 || x>=w || y<0 || y>=h) return 0;
        double dx=radius-Math.Min(x+.5,w-x-.5),dy=radius-Math.Min(y+.5,h-y-.5);
        if (dx<=0 || dy<=0) return 255;
        return (byte)Math.Clamp((radius+.5-Math.Sqrt(dx*dx+dy*dy))*255+.5,0,255);
    }
    static int Mul(int a,int b)=>(a*b+127)/255;
    sealed record Mask(int W,int H,byte[] Bytes)
    {
        internal int At(int x,int y)=>(uint)x<(uint)W && (uint)y<(uint)H ? Bytes[y*W+x] : 0;
    }
    static Mask Blur(Mask input,double sigma,int tail,CancellationToken ct)
    {
        double[] kernel=new double[tail*2+1];
        for(int i=-tail;i<=tail;i++) kernel[i+tail]=Math.Exp(-.5*i*i/(sigma*sigma));
        double sum=kernel.Sum();
        for(int i=0;i<kernel.Length;i++) kernel[i]/=sum;
        var temp=new float[input.Bytes.Length];
        byte[] output=new byte[temp.Length];
        for(int y=0;y<input.H;y++)
        {
            ct.ThrowIfCancellationRequested();
            for(int x=0;x<input.W;x++)
            {
                double v=0;
                for(int dx=Math.Max(-x,-tail);dx<=Math.Min(input.W-1-x,tail);dx++)
                    v+=input.Bytes[y*input.W+x+dx]*kernel[tail+dx];
                temp[y*input.W+x]=(float)v;
            }
        }
        for(int y=0;y<input.H;y++)
        {
            ct.ThrowIfCancellationRequested();
            int first=Math.Max(-y,-tail),last=Math.Min(input.H-1-y,tail);
            for(int x=0;x<input.W;x++)
            {
                double v=0;
                for(int dy=first;dy<=last;dy++) v+=temp[(y+dy)*input.W+x]*kernel[tail+dy];
                output[y*input.W+x]=(byte)Math.Round(v);
            }
        }
        return new(input.W,input.H,output);
    }
    static int Contract(int pos,int length,int core,int tail)
    {
        int middle=core/2;
        return tail+(pos<middle ? pos : Math.Max(middle,pos-(length-core)));
    }
    static ScreenshotImage Render(ScreenshotImage image,ScreenshotBeautify style,double scale,CancellationToken ct)
    {
        int w=image.Width,h=image.Height;
        if (!double.IsFinite(scale) || scale<=0 || w<=0 || h<=0 || image.Pixels.Length!=checked(w*h*4))
            throw new ArgumentException(nameof(image));
        int Px(double dip)=>checked((int)Math.Round(dip*scale,MidpointRounding.AwayFromZero));
        bool bg=style.Background>=1 && style.Background<=ScreenshotBeautify.Backgrounds.Length;
        double radius=style.Rounded ? Math.Min(ScreenshotBeautify.Radius*scale,Math.Min(w,h)*.5) : 0;
        double sigma=ScreenshotBeautify.ShadowBlur*.5*scale;
        int tail=style.Shadow ? checked((int)Math.Ceiling(3*sigma)) : 0,offset=style.Shadow ? Px(ScreenshotBeautify.ShadowOffset) : 0;
        int left=bg ? Px(ScreenshotBeautify.Padding) : tail,top=bg ? left : Math.Max(0,tail-offset);
        int ow=checked(w+left*2),oh=checked(h+top+(bg ? top : tail+offset));
        var output=new byte[checked(ow*oh*4)];
        var source=style.HasWatermark ? Watermark(image,style,scale,ct) : image.Pixels;
        int core=checked(2*((int)Math.Ceiling(radius)+tail)+1);
        int cw=Math.Min(w,core),ch=Math.Min(h,core);
        Mask? shadow=null;
        if (style.Shadow)
        {
            // 三倍标准差以外的像素不参与卷积，中央平直区域只需计算一列、一行。
            int mw=cw+2*tail,mh=ch+2*tail;
            var mask=new Mask(mw,mh,new byte[checked(mw*mh)]);
            for(int y=0;y<ch;y++)
                for(int x=0;x<cw;x++) mask.Bytes[(y+tail)*mw+x+tail]=Coverage(x,y,cw,ch,radius);
            shadow=Blur(mask,sigma,tail,ct);
        }
        var (from,to)=bg ? ScreenshotBeautify.Backgrounds[style.Background-1] : default;
        uint[] gradient=new uint[ow+oh-1];
        if(bg)
        {
            for(int i=0;i<gradient.Length;i++)
            {
                double f=(double)i/Math.Max(1,gradient.Length-1);
                uint Channel(int shift)=>(uint)Math.Round(((from>>shift)&255)*(1-f)+((to>>shift)&255)*f);
                gradient[i]=Channel(0)|(Channel(8)<<8)|(Channel(16)<<16)|0xff000000;
            }
        }
        int opacity=(int)Math.Round(255*ScreenshotBeautify.ShadowOpacity);
        int corner=(int)Math.Ceiling(radius);
        Parallel.For(0,oh,new ParallelOptions { CancellationToken=ct },y=>
        {
            int sy=y-top;
            int shadowY=Contract(sy-offset,h,ch,tail);
            int cut=(sy<corner || sy>=h-corner) ? corner : 0;
            int copyStart=left+cut,copyEnd=left+w-cut;
            for(int x=0;x<ow;x++)
            {
                if (!image.Alpha && sy>=0 && sy<h && x==copyStart && copyEnd>copyStart)
                {
                    Buffer.BlockCopy(source,(sy*w+cut)*4,output,(y*ow+x)*4,(copyEnd-copyStart)*4);
                    // 一期的不透明输入可能用 0 填充 BGRX 的第四字节。
                    for(int j=(y*ow+x)*4+3;j<(y*ow+copyEnd)*4;j+=4) output[j]=255;
                    x=copyEnd-1;
                    continue;
                }
                int sx=x-left;
                int cover=Coverage(sx,sy,w,h,radius);
                int index=cover>0 ? (sy*w+sx)*4 : 0;
                int alpha=image.Alpha ? Mul(cover,source[index+3]) : cover;
                int sh=shadow==null ? 0 : Mul(shadow.At(Contract(sx,w,cw,tail),shadowY),opacity);
                int dest=(y*ow+x)*4;
                int outAlpha=bg ? 255 : alpha+Mul(255-alpha,sh);
                uint color=gradient[x+y];
                for(int c=0;c<3;c++)
                {
                    int back=Mul((byte)(color>>(8*c)),255-sh);
                    output[dest+c]=outAlpha==0 ? (byte)0 : (byte)((source[index+c]*alpha+back*(255-alpha)+outAlpha/2)/outAlpha);
                }
                output[dest+3]=(byte)outAlpha;
            }
        });
        return new(ow,oh,output,!bg && (image.Alpha || style.Rounded || style.Shadow));
    }
    [DllImport("Pane.Screenshot.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int PaneScreenshotGlyphs(string text,float size,int maxWidth,out nint mask,out int width,out int height);

    static byte[] Watermark(ScreenshotImage image,ScreenshotBeautify style,double scale,CancellationToken ct)
    {
        string text=style.WatermarkText!;
        if(text.Length>ScreenshotBeautify.MaxWatermarkLength) text=text[..ScreenshotBeautify.MaxWatermarkLength];
        Marshal.ThrowExceptionForHR(PaneScreenshotGlyphs(text,(float)(13*scale),image.Width,out var memory,out int w,out int h));
        var glyphs=new Mask(w,h,new byte[checked(w*h)]);
        try { Marshal.Copy(memory,glyphs.Bytes,0,glyphs.Bytes.Length); }
        finally { Marshal.FreeCoTaskMem(memory); }
        byte[] pixels=(byte[])image.Pixels.Clone();
        void Ink(int x,int y,int color,int alpha)
        {
            if(alpha==0 || (uint)x>=(uint)image.Width || (uint)y>=(uint)image.Height) return;
            int i=(y*image.Width+x)*4;
            int under=Mul(image.Alpha ? pixels[i+3] : 255,255-alpha),total=under+alpha;
            for(int c=0;c<3;c++) pixels[i+c]=(byte)((color*alpha+pixels[i+c]*under+total/2)/total);
            pixels[i+3]=(byte)total;
        }
        if(!style.WatermarkTiled)
        {
            int inset=(int)Math.Round(12*scale),x0=image.Width-w-inset,y0=image.Height-h-inset;
            int tail=(int)Math.Ceiling(3*scale),mw=w+tail*2,mh=h+tail*2;
            var padded=new Mask(mw,mh,new byte[checked(mw*mh)]);
            for(int y=0;y<h;y++) Buffer.BlockCopy(glyphs.Bytes,y*w,padded.Bytes,(y+tail)*mw+tail,w);
            var shade=Blur(padded,scale,tail,ct);
            for(int y=0;y<mh;y++)
                for(int x=0;x<mw;x++) Ink(x0+x-tail,y0+y-tail+(int)Math.Round(scale),0,Mul(89,shade.At(x,y)));
            for(int y=0;y<h;y++)
                for(int x=0;x<w;x++) Ink(x0+x,y0+y,255,Mul(199,glyphs.At(x,y)));
        }
        else
        {
            const double cos=.8660254037844386,sin=.5;
            int rw=(int)Math.Ceiling(w*cos+h*sin)+2,rh=(int)Math.Ceiling(w*sin+h*cos)+2;
            var stamp=new Mask(rw,rh,new byte[checked(rw*rh)]);
            for(int y=0;y<rh;y++)
                for(int x=0;x<rw;x++)
                {
                    double dx=x+.5-rw*.5,dy=y+.5-rh*.5;
                    double gx=dx*cos-dy*sin+w*.5-.5,gy=dx*sin+dy*cos+h*.5-.5;
                    int ix=(int)Math.Floor(gx),iy=(int)Math.Floor(gy);
                    double fx=gx-ix,fy=gy-iy;
                    double coverage=(1-fy)*((1-fx)*glyphs.At(ix,iy)+fx*glyphs.At(ix+1,iy))
                        +fy*((1-fx)*glyphs.At(ix,iy+1)+fx*glyphs.At(ix+1,iy+1));
                    stamp.Bytes[y*rw+x]=(byte)Math.Round(coverage*.26);
                }
            int stepX=Math.Max(1,(int)Math.Round(180*scale)),stepY=Math.Max(1,(int)Math.Round(96*scale));
            int firstRow=-(rh/stepY+1);
            for(int row=firstRow;row*stepY-rh/2<image.Height;row++)
            {
                ct.ThrowIfCancellationRequested();
                int y0=row*stepY+(stepY-rh)/2;
                for(int x0=(stepX-rw)/2+(row&1)*stepX/2-(rw/stepX+1)*stepX;x0<image.Width;x0+=stepX)
                    for(int y=Math.Max(0,-y0);y<Math.Min(rh,image.Height-y0);y++)
                        for(int x=Math.Max(0,-x0);x<Math.Min(rw,image.Width-x0);x++)
                            Ink(x+x0,y+y0,128,stamp.Bytes[y*rw+x]);
            }
        }
        return pixels;
    }
}
