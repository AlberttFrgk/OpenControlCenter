using System.Reflection;

namespace OpenControlCenter.App.Helpers;

/// <summary>Opens application icon and OSD PNG assets embedded into the assembly.</summary>
internal static class EmbeddedAssets
{
    private static readonly Assembly ResourceAssembly = typeof(EmbeddedAssets).Assembly;

    private static readonly Dictionary<string, string> ResourceLookup = BuildLookup();

    private static Dictionary<string, string> BuildLookup()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in ResourceAssembly.GetManifestResourceNames())
        {
            map[name] = name;
        }
        return map;
    }

    public static Stream? OpenIconStream() => Open("Assets/main_icon.ico");

    public static Stream? OpenOsdStream(string imageName)
    {
        if (string.IsNullOrWhiteSpace(imageName))
        {
            return null;
        }

        string safeName = Path.GetFileName(imageName);
        return string.IsNullOrWhiteSpace(safeName) ? null : Open("Assets/OSD/" + safeName);
    }

    private static Stream? Open(string logicalName)
    {
        return ResourceLookup.TryGetValue(logicalName, out string? actualName)
            ? ResourceAssembly.GetManifestResourceStream(actualName)
            : null;
    }
}
