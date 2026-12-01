// 用户可在设置中指定本机字体，简体默认优先使用本机完整版和随包字体。
// 字体是 XAML 的 StaticResource（PaneFontUi / PaneFontDisplay），在启动时、建任何窗口之前按设置改好；换了字体重启后生效。
// 选中的字体后面跟着回落链：没装或缺字时用微软雅黑（繁体界面用微软正黑）/ Segoe。
using Pane.Contracts;
using Pane.Hosting;
namespace Pane;
public sealed partial class App
{
    /// <summary>本机字体列表；工程在 024 里赋真实实现（DirectWrite），演示模式用假数据；没有时设置页让用户手填字族名。</summary>
    public IFontCatalog? Fonts {get;set;}
    /// <summary>这次启动实际用的界面字体（设置页据此判断「重启后生效」）。</summary>
    public string? AppliedUiFont {get;private set;}
    public const string DefaultUiFont="MiSans VF";
    // 繁体界面（048）：MiSans VF 和微软雅黑的繁体是简体字形，默认字体和缺字回落都换成微软正黑。要在 ApplyUiLanguage 之后用
    public string DefaultFont=>UiLanguage=="zh-Hant"?CjkFallbackFont:DefaultUiFont;
    public string CjkFallbackFont=>FontFamilies.CjkFallback(UiLanguage);
    public void ApplyUiFont(string? configuredFont = null)
    {
        if(demo)Fonts??=new Pane.DesignData.FontCatalogSample();
        var configured = configuredFont ?? Store?.Current.General.UiFont;
        AppliedUiFont=configured;
        GlassParameters.SetFonts(FontFamilies.Create(UiLanguage, configured, AppContext.BaseDirectory));
    }
}
