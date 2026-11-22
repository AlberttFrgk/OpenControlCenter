using System.Text.RegularExpressions;
using OpenControlCenter.Utility;

namespace OpenControlCenter.App.Startup;

public sealed partial record LaunchOptions
{
    private static readonly Regex SafePagePattern = SafePageRegex();

    public bool Simulate { get; init; }
    public bool CleanSimulate { get; init; }
    public bool Minimized { get; init; }
    public bool Uninstall { get; init; }
    public bool Tray { get; init; }
    public string? Page { get; init; }
    public string? Lang { get; init; }

    public static bool IsSafePageKey(string? page) =>
        !string.IsNullOrWhiteSpace(page) && SafePagePattern.IsMatch(page);

    public static LaunchOptions Parse(string[] args)
    {
        bool simulate = false;
        bool cleanSimulate = false;
        bool minimized = false;
        bool uninstall = false;
        bool tray = false;
        string? page = null;
        string? lang = null;

        int i = 0;
        while (i < args.Length)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--simulate":
                    simulate = true;
                    break;
                case "--clean-sim":
                    cleanSimulate = true;
                    break;
                case "--tray":
                    tray = true;
                    break;
                case "--minimized":
                case "/minimized":
                case "-minimized":
                    minimized = true;
                    break;
                case "--uninstall":
                case "/uninstall":
                    uninstall = true;
                    break;
                case "--page":
                    if (TryReadNextArg(args, ref i, out string pageCandidate) && IsSafePageKey(pageCandidate))
                    {
                        page = pageCandidate;
                    }
                    break;
                case "--lang":
                    if (TryReadNextArg(args, ref i, out string langCandidate)
                        && LocalizationManager.IsValidLanguageCode(langCandidate))
                    {
                        lang = langCandidate;
                    }
                    break;
                default:
                    break;
            }
            i++;
        }

        return new LaunchOptions
        {
            Simulate = simulate,
            CleanSimulate = cleanSimulate,
            Minimized = minimized,
            Uninstall = uninstall,
            Tray = tray,
            Page = page,
            Lang = lang
        };
    }

    private static bool TryReadNextArg(string[] args, ref int index, out string value)
    {
        if (index + 1 >= args.Length)
        {
            value = string.Empty;
            return false;
        }

        index++;
        value = args[index].Trim();
        return true;
    }

    public string ToArguments()
    {
        var list = new List<string>();
        if (Simulate) list.Add("--simulate");
        if (CleanSimulate) list.Add("--clean-sim");
        if (Tray) list.Add("--tray");
        if (Minimized) list.Add("--minimized");
        if (IsSafePageKey(Page))
        {
            list.Add("--page");
            list.Add(Page!);
        }
        if (!string.IsNullOrEmpty(Lang) && LocalizationManager.IsValidLanguageCode(Lang))
        {
            list.Add("--lang");
            list.Add(Lang);
        }
        return string.Join(' ', list);
    }

    [GeneratedRegex("^[a-zA-Z0-9_-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafePageRegex();
}
