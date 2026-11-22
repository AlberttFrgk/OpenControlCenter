using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenControlCenter.Utility
{
    internal readonly struct ActiveDeviceInterface
    {
        public readonly string DevicePath;
        public readonly string ServiceName;

        public ActiveDeviceInterface(string devicePath, string serviceName)
        {
            DevicePath = devicePath;
            ServiceName = serviceName;
        }
    }

    internal static class AcpiDriverTrust
    {
        private const uint DigcfPresent = 0x00000002;
        private const uint DigcfDeviceInterface = 0x00000010;
        private const uint SpdrpService = 0x00000004;
        private const int ErrorInsufficientBuffer = 122;
        private const int ErrorNoMoreItems = 259;

        private const uint WtdUiNone = 2;
        private const uint WtdRevokeNone = 0;
        private const uint WtdChoiceFile = 1;
        private const uint WtdChoiceCatalog = 2;
        private const uint WtdStateActionVerify = 1;
        private const uint WtdStateActionClose = 2;
        private const uint WtdCacheOnlyUrlRetrieval = 0x00001000;

        private static readonly Guid WintrustActionGenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        private static readonly Guid DriverActionVerifySubsystem = new("F750E6C3-38EE-11d1-85E5-00C04FC295EE");
        private static readonly IntPtr InvalidHandleValue = new(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct SpDeviceInterfaceData
        {
            public uint cbSize;
            public Guid InterfaceClassGuid;
            public uint Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SpDevinfoData
        {
            public uint cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WintrustFileInfo
        {
            public uint cbStruct;
            public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WintrustCatalogInfo
        {
            public uint cbStruct;
            public uint dwCatalogVersion;
            public string pcwszCatalogFilePath;
            public string pcwszMemberTag;
            public string pcwszMemberFilePath;
            public IntPtr hMemberFile;
            public IntPtr pbCalculatedFileHash;
            public uint cbCalculatedFileHash;
            public IntPtr pcCatalogContext;
            public IntPtr hCatAdmin;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WintrustData
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pInfoStruct;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CatalogInfo
        {
            public uint cbStruct;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string wszCatalogFile;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr SetupDiGetClassDevsW(
            ref Guid ClassGuid,
            string Enumerator,
            IntPtr hwndParent,
            uint Flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiEnumDeviceInterfaces(
            IntPtr DeviceInfoSet,
            IntPtr DeviceInfoData,
            ref Guid InterfaceClassGuid,
            uint MemberIndex,
            ref SpDeviceInterfaceData DeviceInterfaceData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiGetDeviceInterfaceDetailW(
            IntPtr DeviceInfoSet,
            ref SpDeviceInterfaceData DeviceInterfaceData,
            IntPtr DeviceInterfaceDetailData,
            uint DeviceInterfaceDetailDataSize,
            out uint RequiredSize,
            ref SpDevinfoData DeviceInfoData);

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiGetDeviceRegistryPropertyW(
            IntPtr DeviceInfoSet,
            ref SpDevinfoData DeviceInfoData,
            uint Property,
            out uint PropertyRegDataType,
            byte[] PropertyBuffer,
            uint PropertyBufferSize,
            out uint RequiredSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int WinVerifyTrust(
            IntPtr hwnd,
            ref Guid pgActionID,
            ref WintrustData pWVTData);

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptCATAdminAcquireContext2(
            out IntPtr phCatAdmin,
            ref Guid pgSubsystem,
            string pwszHashAlgorithm,
            IntPtr pStrongHashPolicy,
            uint dwFlags);

        [DllImport("wintrust.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptCATAdminReleaseContext(IntPtr hCatAdmin, uint dwFlags);

        [DllImport("wintrust.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptCATAdminCalcHashFromFileHandle2(
            IntPtr hCatAdmin,
            IntPtr hFile,
            ref uint pcbHash,
            byte[] pbHash,
            uint dwFlags);

        [DllImport("wintrust.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr CryptCATAdminEnumCatalogFromHash(
            IntPtr hCatAdmin,
            byte[] pbHash,
            uint cbHash,
            uint dwFlags,
            IntPtr phPrevCatInfo);

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptCATCatalogInfoFromContext(
            IntPtr hCatInfo,
            ref CatalogInfo psCatInfo,
            uint dwFlags);

        [DllImport("wintrust.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CryptCATAdminReleaseCatalogContext(
            IntPtr hCatAdmin,
            IntPtr hCatInfo,
            uint dwFlags);

        public static IReadOnlyList<ActiveDeviceInterface> EnumerateActiveDeviceInterfaces(Guid interfaceGuid)
        {
            var results = new List<ActiveDeviceInterface>();
            IntPtr devInfoSet = SetupDiGetClassDevsW(
                ref interfaceGuid,
                null,
                IntPtr.Zero,
                DigcfPresent | DigcfDeviceInterface);

            if (devInfoSet == IntPtr.Zero || devInfoSet == InvalidHandleValue)
            {
                return results;
            }

            try
            {
                var ifaceData = new SpDeviceInterfaceData
                {
                    cbSize = (uint)Marshal.SizeOf<SpDeviceInterfaceData>()
                };

                for (uint index = 0; SetupDiEnumDeviceInterfaces(devInfoSet, IntPtr.Zero, ref interfaceGuid, index, ref ifaceData); index++)
                {
                    if (TryReadDeviceInterface(devInfoSet, ref ifaceData, out ActiveDeviceInterface entry))
                    {
                        results.Add(entry);
                    }
                }

                int lastErr = Marshal.GetLastWin32Error();
                if (lastErr != 0 && lastErr != ErrorNoMoreItems)
                {
                    AppLogger.Log("AcpiDriverTrust.EnumerateActiveDeviceInterfaces", new InvalidOperationException($"SetupDiEnumDeviceInterfaces Win32 error {lastErr}."));
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("AcpiDriverTrust.EnumerateActiveDeviceInterfaces", ex);
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(devInfoSet);
            }

            return results;
        }

        private static bool TryReadDeviceInterface(
            IntPtr devInfoSet,
            ref SpDeviceInterfaceData ifaceData,
            out ActiveDeviceInterface result)
        {
            result = default;

            var devInfoData = new SpDevinfoData
            {
                cbSize = (uint)Marshal.SizeOf<SpDevinfoData>()
            };

            SetupDiGetDeviceInterfaceDetailW(devInfoSet, ref ifaceData, IntPtr.Zero, 0, out uint requiredSize, ref devInfoData);
            if (requiredSize < 6 || Marshal.GetLastWin32Error() != ErrorInsufficientBuffer)
            {
                return false;
            }

            IntPtr detailBuf = Marshal.AllocHGlobal((int)requiredSize);
            try
            {
                Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                if (!SetupDiGetDeviceInterfaceDetailW(devInfoSet, ref ifaceData, detailBuf, requiredSize, out _, ref devInfoData))
                {
                    return false;
                }

                string devicePath = Marshal.PtrToStringUni(IntPtr.Add(detailBuf, 4)) ?? string.Empty;
                if (string.IsNullOrWhiteSpace(devicePath))
                {
                    return false;
                }

                string serviceName = ReadDeviceServiceName(devInfoSet, ref devInfoData);
                result = new ActiveDeviceInterface(devicePath, serviceName);
                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(detailBuf);
            }
        }

        private static string ReadDeviceServiceName(IntPtr devInfoSet, ref SpDevinfoData devInfoData)
        {
            byte[] buf = new byte[512];
            if (!SetupDiGetDeviceRegistryPropertyW(devInfoSet, ref devInfoData, SpdrpService, out _, buf, (uint)buf.Length, out uint requiredBytes)
                || requiredBytes < 2)
            {
                return string.Empty;
            }

            int byteCount = (int)Math.Min((uint)buf.Length, requiredBytes);
            return Encoding.Unicode.GetString(buf, 0, byteCount).TrimEnd('\0').Trim();
        }

        public static bool VerifyWindowsDriverTrust(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return false;
            }

            try
            {
                if (VerifyEmbeddedSignature(filePath))
                {
                    return true;
                }

                return VerifyCatalogSignature(filePath, "SHA256") || VerifyCatalogSignature(filePath, "SHA1");
            }
            catch (Exception ex)
            {
                AppLogger.Log("AcpiDriverTrust.VerifyWindowsDriverTrust", ex);
                return false;
            }
        }

        private static bool VerifyEmbeddedSignature(string filePath)
        {
            var fileInfo = new WintrustFileInfo
            {
                cbStruct = (uint)Marshal.SizeOf<WintrustFileInfo>(),
                pcwszFilePath = filePath,
                hFile = IntPtr.Zero,
                pgKnownSubject = IntPtr.Zero
            };

            IntPtr fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WintrustFileInfo>());
            try
            {
                Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);
                return RunWinVerifyTrust(WtdChoiceFile, fileInfoPtr) == 0;
            }
            finally
            {
                Marshal.DestroyStructure<WintrustFileInfo>(fileInfoPtr);
                Marshal.FreeHGlobal(fileInfoPtr);
            }
        }

        private static bool VerifyCatalogSignature(string filePath, string hashAlgorithm)
        {
            Guid subsystem = DriverActionVerifySubsystem;
            if (!CryptCATAdminAcquireContext2(out IntPtr hCatAdmin, ref subsystem, hashAlgorithm, IntPtr.Zero, 0)
                || hCatAdmin == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                IntPtr fileHandle = stream.SafeFileHandle.DangerousGetHandle();
                byte[] hash = ComputeCatalogHash(hCatAdmin, fileHandle);
                if (hash == null || hash.Length == 0)
                {
                    return false;
                }

                string memberTag = ToUpperHex(hash);
                return VerifyAgainstMatchingCatalogs(hCatAdmin, filePath, fileHandle, hash, memberTag);
            }
            finally
            {
                CryptCATAdminReleaseContext(hCatAdmin, 0);
            }
        }

        private static byte[] ComputeCatalogHash(IntPtr hCatAdmin, IntPtr fileHandle)
        {
            uint hashSize = 0;
            CryptCATAdminCalcHashFromFileHandle2(hCatAdmin, fileHandle, ref hashSize, null, 0);
            if (hashSize == 0)
            {
                return Array.Empty<byte>();
            }

            byte[] hash = new byte[hashSize];
            return CryptCATAdminCalcHashFromFileHandle2(hCatAdmin, fileHandle, ref hashSize, hash, 0)
                ? hash
                : Array.Empty<byte>();
        }

        private static bool VerifyAgainstMatchingCatalogs(
            IntPtr hCatAdmin,
            string filePath,
            IntPtr fileHandle,
            byte[] hash,
            string memberTag)
        {
            IntPtr hCatInfo = CryptCATAdminEnumCatalogFromHash(hCatAdmin, hash, (uint)hash.Length, 0, IntPtr.Zero);
            while (hCatInfo != IntPtr.Zero)
            {
                try
                {
                    var catInfo = new CatalogInfo
                    {
                        cbStruct = (uint)Marshal.SizeOf<CatalogInfo>()
                    };

                    if (CryptCATCatalogInfoFromContext(hCatInfo, ref catInfo, 0)
                        && !string.IsNullOrWhiteSpace(catInfo.wszCatalogFile)
                        && VerifyCatalogMember(hCatAdmin, catInfo.wszCatalogFile, filePath, fileHandle, hash, memberTag))
                    {
                        CryptCATAdminReleaseCatalogContext(hCatAdmin, hCatInfo, 0);
                        return true;
                    }
                }
                catch
                {
                    CryptCATAdminReleaseCatalogContext(hCatAdmin, hCatInfo, 0);
                    throw;
                }

                hCatInfo = CryptCATAdminEnumCatalogFromHash(hCatAdmin, hash, (uint)hash.Length, 0, hCatInfo);
            }

            return false;
        }

        private static bool VerifyCatalogMember(
            IntPtr hCatAdmin,
            string catalogPath,
            string memberFilePath,
            IntPtr fileHandle,
            byte[] hash,
            string memberTag)
        {
            IntPtr hashPtr = Marshal.AllocHGlobal(hash.Length);
            IntPtr catInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WintrustCatalogInfo>());
            try
            {
                Marshal.Copy(hash, 0, hashPtr, hash.Length);
                var wci = new WintrustCatalogInfo
                {
                    cbStruct = (uint)Marshal.SizeOf<WintrustCatalogInfo>(),
                    dwCatalogVersion = 0,
                    pcwszCatalogFilePath = catalogPath,
                    pcwszMemberTag = memberTag,
                    pcwszMemberFilePath = memberFilePath,
                    hMemberFile = fileHandle,
                    pbCalculatedFileHash = hashPtr,
                    cbCalculatedFileHash = (uint)hash.Length,
                    pcCatalogContext = IntPtr.Zero,
                    hCatAdmin = hCatAdmin
                };

                Marshal.StructureToPtr(wci, catInfoPtr, false);
                return RunWinVerifyTrust(WtdChoiceCatalog, catInfoPtr) == 0;
            }
            finally
            {
                Marshal.DestroyStructure<WintrustCatalogInfo>(catInfoPtr);
                Marshal.FreeHGlobal(catInfoPtr);
                Marshal.FreeHGlobal(hashPtr);
            }
        }

        private static int RunWinVerifyTrust(uint unionChoice, IntPtr infoStructPtr)
        {
            Guid actionId = WintrustActionGenericVerifyV2;
            var data = new WintrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WintrustData>(),
                pPolicyCallbackData = IntPtr.Zero,
                pSIPClientData = IntPtr.Zero,
                dwUIChoice = WtdUiNone,
                fdwRevocationChecks = WtdRevokeNone,
                dwUnionChoice = unionChoice,
                pInfoStruct = infoStructPtr,
                dwStateAction = WtdStateActionVerify,
                hWVTStateData = IntPtr.Zero,
                pwszURLReference = IntPtr.Zero,
                dwProvFlags = WtdCacheOnlyUrlRetrieval,
                dwUIContext = 0,
                pSignatureSettings = IntPtr.Zero
            };

            try
            {
                return WinVerifyTrust(InvalidHandleValue, ref actionId, ref data);
            }
            finally
            {
                if (data.hWVTStateData != IntPtr.Zero)
                {
                    data.dwStateAction = WtdStateActionClose;
                    data.pInfoStruct = IntPtr.Zero;
                    WinVerifyTrust(InvalidHandleValue, ref actionId, ref data);
                }
            }
        }

        private static string ToUpperHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes)
            {
                sb.Append(b.ToString("X2"));
            }
            return sb.ToString();
        }
    }
}
