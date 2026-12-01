namespace Pane.Hosting;

internal sealed record FontFamilies(string Ui, string Display)
{
    internal const string BundledFile = "Assets/Fonts/MiSans-Subset.ttf";
    internal const string BundledFamily = "ms-appx:///" + BundledFile + "#MiSans VF";
    internal string Mono => "Cascadia Mono, Consolas, " + Ui;

    internal static string CjkFallback(string language) =>
        language == "zh-Hant" ? "Microsoft JhengHei UI" : "Microsoft YaHei UI";

    internal static FontFamilies Create(string language, string? configured, string directory)
    {
        var families = new List<string>();
        if (!string.IsNullOrEmpty(configured))
            families.Add(configured);
        else if (language != "zh-Hant")
        {
            families.Add("MiSans VF");
            families.Add("MiSans");
            if (File.Exists(Path.Combine(directory, BundledFile)))
                families.Add(BundledFamily);
        }
        var cjk = CjkFallback(language);
        if (!families.Contains(cjk, StringComparer.OrdinalIgnoreCase))
            families.Add(cjk);
        var prefix = string.Join(", ", families);
        return new(prefix + ", Segoe UI Variable Text", prefix + ", Segoe UI Variable Display");
    }
}
