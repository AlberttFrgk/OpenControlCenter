#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using OpenControlCenter.Controls;

namespace OpenControlCenter.Services
{
    public enum KeyboardLayoutId
    {
        Auto = 0,
        CompactNumpad15 = 1,
        SlimNumpad15 = 2,
        CompactTkl14 = 3
    }

    public sealed record KeyboardLayoutOption(
        KeyboardLayoutId Id,
        string AssetKey,
        string LocalizationKey);

    /// <summary>
    /// Shared Clevo/ODM base chassis keyboard layout catalog and SMBIOS auto-detection.
    /// ODMs such as Acer (Aspire A715-59G / Kelilu), Gigabyte (G5/G7), Schenker/XMG, Tuxedo,
    /// System76, and Sager share physical Clevo chassis keyboard tooling.
    /// </summary>
    public static class KeyboardLayoutCatalog
    {
        public static IReadOnlyList<KeyboardLayoutOption> Options { get; } = new KeyboardLayoutOption[]
        {
            new(KeyboardLayoutId.Auto, "clevo_15_nh", "KbLayoutAuto"),
            new(KeyboardLayoutId.CompactNumpad15, "clevo_15_nh", "KbLayoutNh50"),
            new(KeyboardLayoutId.SlimNumpad15, "clevo_15_nl", "KbLayoutNl50"),
            new(KeyboardLayoutId.CompactTkl14, "clevo_14_tkl", "KbLayoutNv40")
        };

        private static readonly string[] CompactTkl14Tokens =
        {
            "NV40", "NV41", "NV4",
            "L140", "L141", "L240",
            "NL40", "NL41", "NL4",
            "NS40", "NS41", "NS4",
            "V140", "S140", "N141", "N140"
        };

        private static readonly string[] SlimNumpad15Tokens =
        {
            "NL50", "NL51", "NL5",
            "NS50", "NS51", "NS5",
            "L150", "V155", "P775", "X170", "X370"
        };

        private static readonly Lazy<(string? Model, string? Board)> CachedDmi =
            new(QuerySystemDmiStrings);

        public static string GetAssetKey(KeyboardLayoutId layoutId)
        {
            KeyboardLayoutId resolved = layoutId == KeyboardLayoutId.Auto
                ? ResolveAutoLayout()
                : layoutId;

            return resolved switch
            {
                KeyboardLayoutId.SlimNumpad15 => "clevo_15_nl",
                KeyboardLayoutId.CompactTkl14 => "clevo_14_tkl",
                _ => "clevo_15_nh"
            };
        }

        public static KeyboardLayoutId ResolveAutoLayout()
        {
            (string? model, string? board) = CachedDmi.Value;
            return ResolveAutoLayout(model, board);
        }

        /// <summary>
        /// Maps WMI/SMBIOS product strings to a physical Clevo base keyboard layout.
        /// Extracted cleanly for deterministic unit testing across Clevo &amp; ODM models.
        /// </summary>
        public static KeyboardLayoutId ResolveAutoLayout(
            string? systemModel,
            string? baseBoardProduct)
        {
            string combined = string.Concat(systemModel ?? string.Empty, " ", baseBoardProduct ?? string.Empty)
                .Trim()
                .ToUpperInvariant();

            if (!string.IsNullOrEmpty(combined))
            {
                if (CompactTkl14Tokens.Any(token => combined.Contains(token, StringComparison.Ordinal)))
                {
                    return KeyboardLayoutId.CompactTkl14;
                }

                if (SlimNumpad15Tokens.Any(token => combined.Contains(token, StringComparison.Ordinal)))
                {
                    return KeyboardLayoutId.SlimNumpad15;
                }
            }

            // Modern 15.6"/17.3" Clevo and ODM gaming/performance laptops (NH50/NH55/NP50/PB50/A715/Kelilu/G5)
            // include a compact 4-column numpad regardless of 1-zone vs 3-zone vs white backlight.
            return KeyboardLayoutId.CompactNumpad15;
        }

        public static int ClampOptionIndex(int rawIndex) =>
            rawIndex >= 0 && rawIndex < Options.Count ? rawIndex : 0;

        private static (string? Model, string? Board) QuerySystemDmiStrings()
        {
            string? model = ReadFirstWmiProperty("SELECT Model FROM Win32_ComputerSystem", "Model");
            string? board = ReadFirstWmiProperty("SELECT Product FROM Win32_BaseBoard", "Product");
            return (model, board);
        }

        private static string? ReadFirstWmiProperty(string query, string propertyName)
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(query);
                foreach (ManagementBaseObject obj in searcher.Get())
                {
                    using (obj)
                    {
                        string? val = obj[propertyName]?.ToString();
                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            return val.Trim();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                OpenControlCenter.Utility.AppLogger.Log("KeyboardLayoutCatalog.ReadFirstWmiProperty", ex);
            }
            return null;
        }
    }
}
