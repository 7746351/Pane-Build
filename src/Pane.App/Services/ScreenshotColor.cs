using System.Globalization;
using System.Text;
using Pane.Localization;
using Pane.Settings;

namespace Pane.Services;

internal sealed partial class ScreenshotService
{
    public string FormatColor(byte r,byte g,byte b,ColorFormat format,string? template)
    {
        var culture=CultureInfo.InvariantCulture;
        string Hex()=>$"#{r:X2}{g:X2}{b:X2}";
        if (format==ColorFormat.Rgb) return string.Create(culture,$"rgb({r}, {g}, {b})");
        if (format==ColorFormat.Hex || (format==ColorFormat.Custom &&
            (string.IsNullOrEmpty(template) || template.Length>ScreenshotSettings.MaxTemplateLength))) return Hex();
        double red=r/255d,green=g/255d,blue=b/255d;
        double max=Math.Max(red,Math.Max(green,blue)),min=Math.Min(red,Math.Min(green,blue));
        double chroma=max-min,light=(max+min)/2;
        double hue=chroma==0 ? 0 : 60*(max==red ? (green-blue)/chroma : max==green ? (blue-red)/chroma+2 : (red-green)/chroma+4);
        static int Round(double n)=>(int)Math.Round(n,MidpointRounding.AwayFromZero);
        int h=Round(hue<0 ? hue+360 : hue)%360,s=Round(chroma==0 ? 0 : 100*chroma/(1-Math.Abs(2*light-1))),l=Round(100*light);
        if (format==ColorFormat.Hsl) return string.Create(culture,$"hsl({h}, {s}%, {l}%)");
        static double Linear(double c)=>c<=.04045 ? c/12.92 : Math.Pow((c+.055)/1.055,2.4);
        red=Linear(red); green=Linear(green); blue=Linear(blue);
        double lmsL=Math.Cbrt(.4122214708*red+.5363325363*green+.0514459929*blue);
        double lmsM=Math.Cbrt(.2119034982*red+.6806995451*green+.1073969566*blue);
        double lmsS=Math.Cbrt(.0883024619*red+.2817188376*green+.6299787005*blue);
        string Lab(double n)=>(Math.Abs(n)<.0005 ? 0 : n).ToString("F3",culture);
        string L=Lab(.2104542553*lmsL+.793617785*lmsM-.0040720468*lmsS);
        string a=Lab(1.9779984951*lmsL-2.428592205*lmsM+.4505937099*lmsS);
        string bb=Lab(.0259040371*lmsL+.7827717662*lmsM-.808675766*lmsS);
        if (format==ColorFormat.Oklab) return $"oklab({L} {a} {bb})";
        if (format!=ColorFormat.Custom) return Hex();
        var output=new StringBuilder();
        string Value(string name)=>name switch {
            "r"=>r.ToString(culture),"g"=>g.ToString(culture),"b"=>b.ToString(culture),
            "R"=>r.ToString("X2",culture),"G"=>g.ToString("X2",culture),"B"=>b.ToString("X2",culture),
            "h"=>h.ToString(culture),"s"=>s.ToString(culture),"l"=>l.ToString(culture),"L"=>L,"a"=>a,_=>bb
        };
        return ParseTemplate(template!,output,Value)==null ? output.ToString() : Hex();
    }
    public string? CheckColorTemplate(string template)=>ParseTemplate(template,null,null);
    static string? ParseTemplate(string template,StringBuilder? output,Func<string,string>? value)
    {
        for(int i=0;i<template.Length;i++)
        {
            char c=template[i];
            if(c is not ('{' or '}')) { output?.Append(c); continue; }
            if(i+1<template.Length && template[i+1]==c) { output?.Append(c); i++; continue; }
            if(c=='}') return Strings.Settings_Screenshot_TemplateUnclosed;
            int end=template.IndexOf('}',i+1);
            if(end<0 || template.AsSpan(i+1,end-i-1).Contains('{')) return Strings.Settings_Screenshot_TemplateUnclosed;
            string name=template[(i+1)..end];
            if(name is not ("r" or "g" or "b" or "R" or "G" or "B" or "h" or "s" or "l" or "L" or "a" or "bb"))
                return string.Format(Strings.Settings_Screenshot_TemplateUnknown,name);
            output?.Append(value!(name));
            i=end;
        }
        return null;
    }
}
