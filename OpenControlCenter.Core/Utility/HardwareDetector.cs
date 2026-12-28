using System;
using System.Linq;
using Microsoft.Win32;

namespace OpenControlCenter.Utility
{
    public enum CpuBrand
    {
        Intel,
        Amd,
        Unknown
    }

    public enum GpuBrand
    {
        Nvidia,
        Amd,
        Intel,
        Unknown
    }

    public static class HardwareDetector
    {
        private static string _cachedLaptopModel;

        /// <summary>Reads the SMBIOS vendor and product name (for example "Acer Aspire A715-59G") from the registry.</summary>
        public static string DetectLaptopModel()
        {
            string cached = _cachedLaptopModel;
            if (cached != null)
            {
                return cached;
            }

            string result = string.Empty;
            try
            {
                const string biosKey = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS";
                string manufacturer = (Registry.GetValue(biosKey, "SystemManufacturer", "") as string)?.Trim();
                string product = (Registry.GetValue(biosKey, "SystemProductName", "") as string)?.Trim();
                string baseBoard = (Registry.GetValue(biosKey, "BaseBoardProduct", "") as string)?.Trim();

                result = FormatLaptopModel(manufacturer, product, baseBoard);
            }
            catch (Exception ex)
            {
                AppLogger.Log("HardwareDetector.DetectLaptopModel", ex);
            }

            _cachedLaptopModel = result;
            return result;
        }

        private static readonly string[] ManufacturerSuffixes = new[]
        {
            " Technology Co., Ltd.",
            " Co., Ltd.",
            " CO., LTD.",
            " CO.,LTD.",
            " Co.,Ltd.",
            " Corporation",
            " Corp.",
            " Computer",
            " Inc.",
            " Ltd.",
            " CO.",
            " Co."
        };

        internal static string FormatLaptopModel(string manufacturer, string product, string baseBoard)
        {
            string vendor = CleanManufacturer(manufacturer);
            string model = IsMeaningfulModel(product)
                ? product.Trim()
                : (IsMeaningfulModel(baseBoard) ? baseBoard.Trim() : string.Empty);

            if (vendor.Length > 0 && model.Length > 0)
            {
                return model.StartsWith(vendor, StringComparison.OrdinalIgnoreCase)
                    ? model
                    : vendor + " " + model;
            }

            return model.Length > 0 ? model : vendor;
        }

        private static string CleanManufacturer(string value)
        {
            if (!IsMeaningfulModel(value))
            {
                return string.Empty;
            }

            string trimmed = value.Trim();
            foreach (string suffix in ManufacturerSuffixes)
            {
                if (trimmed.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    trimmed = trimmed.Substring(0, trimmed.Length - suffix.Length).TrimEnd(',', ' ');
                    break;
                }
            }

            return IsMeaningfulModel(trimmed) ? trimmed : string.Empty;
        }

        private static bool IsMeaningfulModel(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            string trimmed = value.Trim();
            return trimmed.IndexOf("To be filled", StringComparison.OrdinalIgnoreCase) < 0
                && trimmed.IndexOf("System Product Name", StringComparison.OrdinalIgnoreCase) < 0
                && trimmed.IndexOf("System manufacturer", StringComparison.OrdinalIgnoreCase) < 0
                && trimmed.IndexOf("Default string", StringComparison.OrdinalIgnoreCase) < 0
                && !string.Equals(trimmed, "Not Applicable", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(trimmed, "OEM", StringComparison.OrdinalIgnoreCase);
        }

        public static CpuBrand DetectCpu(out string cpuModel)
        {
            cpuModel = "CPU";
            try
            {
                object val = Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "");
                if (val != null && !string.IsNullOrWhiteSpace(val.ToString()))
                {
                    cpuModel = val.ToString().Trim();
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("HardwareDetector.DetectCpu", ex);
            }

            if (cpuModel.IndexOf("AMD", StringComparison.OrdinalIgnoreCase) >= 0 ||
                cpuModel.IndexOf("Ryzen", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return CpuBrand.Amd;
            }
            if (cpuModel.IndexOf("Intel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                cpuModel.IndexOf("Core", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return CpuBrand.Intel;
            }

            return CpuBrand.Unknown;
        }

        public static GpuBrand DetectGpu(out string gpuModel)
        {
            gpuModel = "GPU";
            try
            {
                using (RegistryKey baseKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                {
                    if (baseKey == null)
                        return GpuBrand.Unknown;

                    GpuBrand bestBrand = GpuBrand.Unknown;
                    string bestModel = null;

                    foreach (string sub in baseKey.GetSubKeyNames())
                    {
                        if (!sub.StartsWith('0'))
                            continue;

                        string desc = ReadSubKeyDescription(baseKey, sub);
                        if (desc == null)
                            continue;

                        GpuBrand brand = ClassifyGpuBrand(desc);
                        if (brand == GpuBrand.Nvidia)
                        {
                            gpuModel = desc;
                            return GpuBrand.Nvidia;
                        }

                        if (brand != GpuBrand.Unknown && bestBrand == GpuBrand.Unknown)
                        {
                            bestBrand = brand;
                            bestModel = desc;
                        }
                    }

                    if (bestBrand != GpuBrand.Unknown)
                    {
                        gpuModel = bestModel;
                        return bestBrand;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("HardwareDetector.DetectGpu", ex);
            }

            return GpuBrand.Unknown;
        }

        private static string ReadSubKeyDescription(RegistryKey baseKey, string sub)
        {
            using (RegistryKey subKey = baseKey.OpenSubKey(sub))
            {
                object descVal = subKey?.GetValue("DriverDesc") ?? subKey?.GetValue("ProviderName");
                return descVal?.ToString();
            }
        }

        private static GpuBrand ClassifyGpuBrand(string desc)
        {
            if (ContainsAnyIgnoreCase(desc, "NVIDIA", "GeForce", "RTX", "GTX", "Quadro"))
            {
                return GpuBrand.Nvidia;
            }
            if (ContainsAnyIgnoreCase(desc, "Radeon", "AMD"))
            {
                return GpuBrand.Amd;
            }
            if (desc.IndexOf("Intel", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return GpuBrand.Intel;
            }
            return GpuBrand.Unknown;
        }

        private static bool ContainsAnyIgnoreCase(string source, params string[] tokens)
        {
            return tokens.Any(token => source.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0);
        }
    }
}
