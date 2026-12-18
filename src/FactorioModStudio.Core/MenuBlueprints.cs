namespace FactorioModStudio.Core;

/// <summary>
/// Recognises Factorio Menu Designer blueprint files (<c>*.fui.lua</c>, <c>*.fui.html</c>, <c>*.fui.yaml</c>, <c>*.fui.yml</c>)
/// and companion interactive preview scripts (<c>*.preview.lua</c>).
/// </summary>
public static class MenuBlueprints
{
    private static readonly string[] BlueprintSuffixes =
    {
        ".fui.lua",
        ".fui.html",
        ".fui.yaml",
        ".fui.yml"
    };

    private const string PreviewScriptSuffix = ".preview.lua";

    public static bool IsBlueprintPath(string? relativePath)
    {
        if (string.IsNullOrEmpty(relativePath)) return false;
        foreach (var suffix in BlueprintSuffixes)
        {
            if (relativePath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && relativePath.Length > suffix.Length)
            {
                var before = relativePath[relativePath.Length - suffix.Length - 1];
                if (before is not ('/' or '\\')) return true;
            }
        }
        return false;
    }

    public static bool IsPreviewScriptPath(string? relativePath)
    {
        if (string.IsNullOrEmpty(relativePath)) return false;
        if (!relativePath.EndsWith(PreviewScriptSuffix, StringComparison.OrdinalIgnoreCase) ||
            relativePath.Length <= PreviewScriptSuffix.Length)
            return false;

        var before = relativePath[relativePath.Length - PreviewScriptSuffix.Length - 1];
        return before is not ('/' or '\\');
    }

    public static bool IsMenuSourcePath(string? relativePath) =>
        IsBlueprintPath(relativePath) || IsPreviewScriptPath(relativePath);

    public static string? FormatOf(string? relativePath)
    {
        if (string.IsNullOrEmpty(relativePath)) return null;
        if (relativePath.EndsWith(".fui.lua", StringComparison.OrdinalIgnoreCase)) return "lua";
        if (relativePath.EndsWith(".fui.html", StringComparison.OrdinalIgnoreCase)) return "html";
        if (relativePath.EndsWith(".fui.yaml", StringComparison.OrdinalIgnoreCase) ||
            relativePath.EndsWith(".fui.yml", StringComparison.OrdinalIgnoreCase))
            return "yaml";
        return null;
    }
}
