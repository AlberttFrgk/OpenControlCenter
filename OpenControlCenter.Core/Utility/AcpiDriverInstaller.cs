using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace OpenControlCenter.Utility
{
    public static class AcpiDriverInstaller
    {
        private readonly struct ExpectedDriverFile
        {
            public readonly string FileName;
            public readonly long Length;
            public readonly string Sha256;
            public readonly string CertThumbprint;

            public ExpectedDriverFile(string fileName, long length, string sha256, string certThumbprint)
            {
                FileName = fileName;
                Length = length;
                Sha256 = sha256;
                CertThumbprint = certThumbprint;
            }
        }

        private const string PrimaryInfName = "AcpiBridge.inf";
        private const long AcpiBridgeSysLength = 64176L;
        private const string AcpiBridgeSysSha256 = "5C01679117AAB5629526DAB211EB0D57B1035631CD498710D2450290DCF80F35";

        private static readonly ExpectedDriverFile[] ExpectedDriverFiles = new ExpectedDriverFile[]
        {
            new ExpectedDriverFile("AcpiBridge.inf", 2531L, "BED440E1BA302E65C1DF97F53BE451AD1CDA01C53CFC70A69F8C03D795307EC3", null),
            new ExpectedDriverFile("AcpiBridge.sys", AcpiBridgeSysLength, AcpiBridgeSysSha256, "7EC40A94C507A5D67BA991A456661A86387FDAAF"),
            new ExpectedDriverFile("acpibridge.cat", 11345L, "77AD8661C7D30B6EBE091A74EBF9F4A97AD3AFEC2102331894D191286553BE11", "BA3C7053CDAD447B4C9E15ABAECB26F0291EFB92")
        };

        private static readonly object InstalledSysCacheLock = new object();
        private static string _cachedSysPath;
        private static long _cachedSysLength = -1;
        private static long _cachedSysWriteTicks = -1;
        private static bool _cachedSysAuthentic;

        private static readonly Guid AcpiBridgeInterfaceGuid = new Guid("86994c74-ad43-4812-b7e7-0c420b5c5fd7");
        private const string AcpiBridgeDevicePath = @"\\?\ACPI#CLV0001#1#{86994c74-ad43-4812-b7e7-0c420b5c5fd7}";
        private const int ErrorAccessDenied = 5;
        private const uint GENERIC_READ = 0x80000000;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CreateFile(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseHandle(IntPtr hObject);

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct Luid
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct TokenPrivileges
        {
            public uint PrivilegeCount;
            public Luid Luid;
            public uint Attributes;
        }

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern bool LookupPrivilegeValue(string lpSystemName, string lpName, out Luid lpLuid);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr TokenHandle, bool DisableAllPrivileges, ref TokenPrivileges NewState, uint BufferLengthInBytes, IntPtr PreviousState, IntPtr ReturnLength);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ExitWindowsEx(uint uFlags, uint dwReason);

        private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
        private const uint TOKEN_QUERY = 0x0008;
        private const string SE_SHUTDOWN_NAME = "SeShutdownPrivilege";
        private const uint SE_PRIVILEGE_ENABLED = 0x00000002;
        private const uint EWX_REBOOT = 0x00000002;
        private const uint EWX_FORCE = 0x00000004;

        /// <summary>
        /// Checks whether a trusted Clevo/Insyde ACPI bridge driver is installed and responding.
        /// </summary>
        public static bool IsDriverWorking()
        {
            try
            {
                IReadOnlyList<ActiveDeviceInterface> interfaces =
                    AcpiDriverTrust.EnumerateActiveDeviceInterfaces(AcpiBridgeInterfaceGuid);
                foreach (ActiveDeviceInterface iface in interfaces)
                {
                    if (CanOpenAcpiBridgeDevice(iface.DevicePath, allowAccessDenied: true)
                        && IsInstalledSysAuthentic(iface.ServiceName))
                    {
                        return true;
                    }
                }

                if (CanOpenAcpiBridgeDevice(AcpiBridgeDevicePath, allowAccessDenied: false)
                    && IsInstalledSysAuthentic())
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("AcpiDriverInstaller.IsDriverWorking", ex);
            }

            return false;
        }

        /// <summary>
        /// Reads the installed driver version for AcpiBridge (ACPI\CLV0001).
        /// </summary>
        public static string GetInstalledDriverVersion()
        {
            return ReadInstalledDeviceDriverVersion(new[] { "CLV0001", "VEN_CLV&DEV_0001" })
                ?? ReadSysFileVersion("AcpiBridge");
        }

        internal static bool IsSafeDriverClassSubkey(string subkey)
        {
            if (string.IsNullOrWhiteSpace(subkey) || subkey.Length > 64)
            {
                return false;
            }

            int slash = subkey.IndexOf('\\');
            if (slash <= 2 || slash != subkey.LastIndexOf('\\') || slash >= subkey.Length - 1)
            {
                return false;
            }

            string guidPart = subkey.Substring(0, slash);
            string indexPart = subkey.Substring(slash + 1);
            if (!Guid.TryParseExact(guidPart, "B", out _))
            {
                return false;
            }

            for (int i = 0; i < indexPart.Length; i++)
            {
                if (indexPart[i] < '0' || indexPart[i] > '9')
                {
                    return false;
                }
            }

            return true;
        }

        private static string ReadInstalledDeviceDriverVersion(string[] acpiHardwareIds)
        {
            foreach (string hwid in acpiHardwareIds)
            {
                try
                {
                    using (RegistryKey enumKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Enum\ACPI\" + hwid))
                    {
                        if (enumKey == null)
                        {
                            continue;
                        }

                        foreach (string instanceName in enumKey.GetSubKeyNames())
                        {
                            using (RegistryKey instKey = enumKey.OpenSubKey(instanceName))
                            {
                                string driverRef = (instKey?.GetValue("Driver") as string)?.Trim();
                                if (!IsSafeDriverClassSubkey(driverRef))
                                {
                                    continue;
                                }

                                using (RegistryKey classKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\" + driverRef))
                                {
                                    string version = (classKey?.GetValue("DriverVersion") as string)?.Trim();
                                    if (!string.IsNullOrEmpty(version))
                                    {
                                        return version;
                                    }
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Log("AcpiDriverInstaller.ReadInstalledDeviceDriverVersion", ex);
                }
            }

            return null;
        }

        private static string ReadSysFileVersion(string serviceName)
        {
            try
            {
                string winDir = Path.GetDirectoryName(Environment.SystemDirectory) ?? @"C:\Windows";
                string sysPath = ReadServiceSysPath(serviceName, winDir);
                if (string.IsNullOrEmpty(sysPath))
                {
                    string fallback = Path.Combine(Environment.SystemDirectory, @"drivers\" + serviceName + ".sys");
                    if (File.Exists(fallback))
                    {
                        sysPath = fallback;
                    }
                }

                if (string.IsNullOrEmpty(sysPath)
                    || IsReparsePoint(sysPath)
                    || !IsUnderSystemDriverDirectory(sysPath, Environment.SystemDirectory))
                {
                    return null;
                }

                string version = FileVersionInfo.GetVersionInfo(sysPath).FileVersion?.Trim();
                return string.IsNullOrEmpty(version) ? null : version;
            }
            catch (Exception ex)
            {
                AppLogger.Log("AcpiDriverInstaller.ReadSysFileVersion", ex);
                return null;
            }
        }

        private static bool CanOpenAcpiBridgeDevice(string devicePath, bool allowAccessDenied)
        {
            if (string.IsNullOrWhiteSpace(devicePath))
            {
                return false;
            }

            IntPtr hDevice = CreateFile(
                devicePath,
                GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (hDevice != IntPtr.Zero && hDevice != new IntPtr(-1))
            {
                CloseHandle(hDevice);
                return true;
            }

            return allowAccessDenied && Marshal.GetLastWin32Error() == ErrorAccessDenied;
        }

        /// <summary>
        /// Verifies the default AcpiBridge driver folder under a read lock and installs the WHQL-signed Clevo/Insyde driver.
        /// </summary>
        public static bool InstallDriver(out bool rebootRequired, bool force = false)
        {
            rebootRequired = false;
            if (!force && IsDriverWorking())
            {
                return true;
            }

            string driverDir = GetExpectedDriverDirectory();
            List<FileStream> lockedStreams;
            string integrityError;
            if (!LockAndVerifyDriverPackage(driverDir, out lockedStreams, out integrityError))
            {
                AppLogger.Log(
                    "AcpiDriverInstaller.IntegrityViolation",
                    new UnauthorizedAccessException(integrityError ?? "AcpiBridge driver folder failed integrity verification."));
                return false;
            }

            int installExitCode;
            try
            {
                string infPrimary = Path.Combine(driverDir, PrimaryInfName);
                installExitCode = RunPnpUtil(string.Format("/add-driver \"{0}\" /install", infPrimary), out _);
                // 0 = Success, 3010 = Reboot required, 259 = ERROR_NO_MORE_ITEMS (package added, devices already current or waiting for restart)
                bool primaryOk = installExitCode == 0 || installExitCode == 3010 || installExitCode == 259;
                if (!primaryOk)
                {
                    return false;
                }

                if (installExitCode == 3010)
                {
                    rebootRequired = true;
                }

                RunPnpUtil("/scan-devices");
                EnsureEventLogSource();
            }
            finally
            {
                DisposeStreams(lockedStreams);
            }

            Thread.Sleep(500);

            if (force)
            {
                StartupManager.SetRunAtStartup(true);
                rebootRequired = true;
                return true;
            }

            if (IsDriverWorking())
            {
                return true;
            }

            if (installExitCode != 3010
                && installExitCode != 259
                && !IsServicePendingDelete("AcpiBridge")
                && !IsInstalledSysAuthentic())
            {
                return false;
            }

            rebootRequired = true;
            return true;
        }

        private static bool IsServicePendingDelete(string serviceName)
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + serviceName))
                {
                    if (key == null)
                    {
                        return false;
                    }

                    object deleteFlag = key.GetValue("DeleteFlag");
                    object driverDelete = key.GetValue("DriverDelete");
                    return (deleteFlag is int df && df != 0) || (driverDelete is int dd && dd != 0);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("AcpiDriverInstaller.IsServicePendingDelete", ex);
                return false;
            }
        }

        /// <summary>
        /// Verifies that the default AcpiBridge driver folder next to the application executable is unmodified and complete.
        /// </summary>
        public static bool VerifyDriverPackage(out string failureReason)
        {
            return VerifyDriverPackage(GetExpectedDriverDirectory(), out failureReason);
        }

        /// <summary>
        /// Verifies that <paramref name="driverDir"/> is the default AcpiBridge folder and contains only the pinned Clevo/Insyde driver files.
        /// </summary>
        public static bool VerifyDriverPackage(string driverDir, out string failureReason)
        {
            List<FileStream> lockedStreams;
            bool ok = LockAndVerifyDriverPackage(driverDir, out lockedStreams, out failureReason);
            DisposeStreams(lockedStreams);
            return ok;
        }

        private static string GetExpectedDriverDirectory()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            return NormalizeFullPath(Path.Combine(baseDir, "AcpiBridge"));
        }

        private static string NormalizeFullPath(string path)
        {
            string fullPath = Path.GetFullPath(path);
            if (fullPath.Length > 3)
            {
                fullPath = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            return fullPath;
        }

        private static bool IsReparsePoint(string path)
        {
            try
            {
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch (Exception ex)
            {
                AppLogger.Log("AcpiDriverInstaller.IsReparsePoint", ex);
                return true;
            }
        }

        internal static string ExpandKernelServiceImagePath(string imagePath, string windowsDirectory)
        {
            if (string.IsNullOrWhiteSpace(imagePath) || string.IsNullOrWhiteSpace(windowsDirectory))
            {
                return null;
            }

            string trimmed = imagePath.Trim().Trim('"');
            if (trimmed.Length == 0)
            {
                return null;
            }

            string winDir = windowsDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string resolved;
            if (trimmed.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
            {
                resolved = Path.Combine(winDir, trimmed.Substring(@"\SystemRoot\".Length));
            }
            else if (trimmed.StartsWith(@"%SystemRoot%\", StringComparison.OrdinalIgnoreCase))
            {
                resolved = Path.Combine(winDir, trimmed.Substring(@"%SystemRoot%\".Length));
            }
            else if (trimmed.StartsWith(@"\??\", StringComparison.Ordinal))
            {
                resolved = trimmed.Substring(@"\??\".Length);
            }
            else if (!Path.IsPathRooted(trimmed))
            {
                resolved = Path.Combine(winDir, trimmed);
            }
            else
            {
                resolved = trimmed;
            }

            try
            {
                return Path.GetFullPath(resolved);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return null;
            }
        }

        internal static bool IsUnderSystemDriverDirectory(string fullPath, string systemDirectory)
        {
            if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(systemDirectory))
            {
                return false;
            }

            try
            {
                string candidate = Path.GetFullPath(fullPath);
                string sysRoot = Path.GetFullPath(systemDirectory)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string driversPrefix = sysRoot + Path.DirectorySeparatorChar + "drivers" + Path.DirectorySeparatorChar;
                string driverStorePrefix = sysRoot + Path.DirectorySeparatorChar + "DriverStore"
                    + Path.DirectorySeparatorChar + "FileRepository" + Path.DirectorySeparatorChar;

                return candidate.StartsWith(driversPrefix, StringComparison.OrdinalIgnoreCase)
                    || candidate.StartsWith(driverStorePrefix, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return false;
            }
        }

        private static string ResolveInstalledSysPath(string detectedServiceName = null)
        {
            string winDir = Path.GetDirectoryName(Environment.SystemDirectory) ?? @"C:\Windows";
            var serviceNames = new List<string>(3);
            string trimmedDetected = detectedServiceName?.Trim();
            if (!string.IsNullOrEmpty(trimmedDetected))
            {
                serviceNames.Add(trimmedDetected);
            }

            foreach (string known in new[] { "AcpiBridge", "AcpiBridge1" })
            {
                if (!string.Equals(trimmedDetected, known, StringComparison.OrdinalIgnoreCase))
                {
                    serviceNames.Add(known);
                }
            }

            foreach (string serviceName in serviceNames)
            {
                string pathFromReg = ReadServiceSysPath(serviceName, winDir);
                if (!string.IsNullOrEmpty(pathFromReg))
                {
                    return pathFromReg;
                }
            }

            string primary = Path.Combine(Environment.SystemDirectory, @"drivers\AcpiBridge.sys");
            if (File.Exists(primary))
            {
                return primary;
            }

            string secondary = Path.Combine(Environment.SystemDirectory, @"drivers\AcpiBridge1.sys");
            return File.Exists(secondary) ? secondary : null;
        }

        private static string ReadServiceSysPath(string serviceName, string windowsDirectory)
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + serviceName))
                {
                    string imagePath = key?.GetValue("ImagePath") as string;
                    string expanded = ExpandKernelServiceImagePath(imagePath, windowsDirectory);
                    if (!string.IsNullOrEmpty(expanded)
                        && expanded.EndsWith(".sys", StringComparison.OrdinalIgnoreCase)
                        && File.Exists(expanded))
                    {
                        return expanded;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("AcpiDriverInstaller.ReadServiceSysPath", ex);
            }

            return null;
        }

        private static bool IsInstalledSysAuthentic(string detectedServiceName = null)
        {
            try
            {
                string sysPath = ResolveInstalledSysPath(detectedServiceName);
                if (string.IsNullOrEmpty(sysPath)
                    || IsReparsePoint(sysPath)
                    || !IsUnderSystemDriverDirectory(sysPath, Environment.SystemDirectory))
                {
                    ResetInstalledSysCache();
                    return false;
                }

                var info = new FileInfo(sysPath);
                long length = info.Length;
                long writeTicks = info.LastWriteTimeUtc.Ticks;
                lock (InstalledSysCacheLock)
                {
                    if (string.Equals(_cachedSysPath, sysPath, StringComparison.OrdinalIgnoreCase)
                        && _cachedSysLength == length
                        && _cachedSysWriteTicks == writeTicks)
                    {
                        return _cachedSysAuthentic;
                    }
                }

                bool authentic = MatchesPinnedSysHash(sysPath, length)
                    || AcpiDriverTrust.VerifyWindowsDriverTrust(sysPath);

                lock (InstalledSysCacheLock)
                {
                    _cachedSysPath = sysPath;
                    _cachedSysLength = length;
                    _cachedSysWriteTicks = writeTicks;
                    _cachedSysAuthentic = authentic;
                }

                return authentic;
            }
            catch (Exception ex)
            {
                AppLogger.Log("AcpiDriverInstaller.IsInstalledSysAuthentic", ex);
                return false;
            }
        }

        private static void ResetInstalledSysCache()
        {
            lock (InstalledSysCacheLock)
            {
                _cachedSysPath = null;
                _cachedSysLength = -1;
                _cachedSysWriteTicks = -1;
                _cachedSysAuthentic = false;
            }
        }

        private static bool MatchesPinnedSysHash(string sysPath, long length)
        {
            foreach (ExpectedDriverFile expected in ExpectedDriverFiles)
            {
                if (!expected.FileName.EndsWith(".sys", StringComparison.OrdinalIgnoreCase) || expected.Length != length)
                {
                    continue;
                }

                using (var fs = new FileStream(sysPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (fs.Length == expected.Length &&
                        string.Equals(ComputeStreamSha256Hex(fs), expected.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool LockAndVerifyDriverPackage(string driverDir, out List<FileStream> lockedStreams, out string failureReason)
        {
            lockedStreams = new List<FileStream>();
            failureReason = null;

            try
            {
                if (string.IsNullOrWhiteSpace(driverDir))
                {
                    failureReason = LocalizationManager.T("DriverErrEmptyPath", "AcpiBridge driver directory path is empty.");
                    return false;
                }

                string expectedDir = GetExpectedDriverDirectory();
                string normalizedDir = NormalizeFullPath(driverDir);
                if (!string.Equals(normalizedDir, expectedDir, StringComparison.OrdinalIgnoreCase))
                {
                    failureReason = LocalizationManager.T("DriverErrWrongDir", "Driver directory does not match the pinned application AcpiBridge folder.");
                    return false;
                }

                string baseDir = NormalizeFullPath(AppDomain.CurrentDomain.BaseDirectory);
                if (!Directory.Exists(normalizedDir) || IsReparsePoint(baseDir) || IsReparsePoint(normalizedDir))
                {
                    failureReason = LocalizationManager.T("DriverErrMissingOrReparse", "AcpiBridge driver folder is missing or uses an unsafe reparse point.");
                    return false;
                }

                if (Directory.GetDirectories(normalizedDir).Length != 0)
                {
                    failureReason = LocalizationManager.T("DriverErrSubdir", "Unexpected subdirectory detected inside AcpiBridge driver folder.");
                    return false;
                }

                string[] actualFiles = Directory.GetFiles(normalizedDir);
                if (actualFiles.Length != ExpectedDriverFiles.Length)
                {
                    failureReason = LocalizationManager.T("DriverErrFileCount", "AcpiBridge driver folder file count does not match the pinned manifest.");
                    return false;
                }

                var expectedByName = new Dictionary<string, ExpectedDriverFile>(StringComparer.OrdinalIgnoreCase);
                foreach (ExpectedDriverFile expected in ExpectedDriverFiles)
                {
                    expectedByName[expected.FileName] = expected;
                }

                var verifiedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string actualPath in actualFiles)
                {
                    string fileName = Path.GetFileName(actualPath);
                    if (!expectedByName.TryGetValue(fileName, out ExpectedDriverFile expected))
                    {
                        failureReason = LocalizationManager.Format("DriverErrUnauthorizedFileFmt", fileName);
                        DisposeStreams(lockedStreams);
                        return false;
                    }

                    if (!VerifySingleDriverFile(actualPath, expected, lockedStreams, out failureReason))
                    {
                        DisposeStreams(lockedStreams);
                        return false;
                    }

                    verifiedNames.Add(expected.FileName);
                }

                if (verifiedNames.Count != ExpectedDriverFiles.Length)
                {
                    failureReason = LocalizationManager.T("DriverErrMissingFile", "One or more required AcpiBridge driver files are missing.");
                    DisposeStreams(lockedStreams);
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                failureReason = ex.Message;
                DisposeStreams(lockedStreams);
                return false;
            }
        }

        private static bool VerifySingleDriverFile(
            string filePath,
            ExpectedDriverFile expected,
            List<FileStream> lockedStreams,
            out string failureReason)
        {
            failureReason = null;

            if (IsReparsePoint(filePath))
            {
                failureReason = LocalizationManager.Format("DriverErrReparseFileFmt", expected.FileName);
                return false;
            }

            // Keep read-share lock held until verification/installation completes to block concurrent tampering.
            var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            lockedStreams.Add(fs);

            if (fs.Length != expected.Length)
            {
                failureReason = LocalizationManager.Format("DriverErrSizeFmt", expected.FileName);
                return false;
            }

            string actualHash = ComputeStreamSha256Hex(fs);
            if (!string.Equals(actualHash, expected.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                failureReason = LocalizationManager.Format("DriverErrHashFmt", expected.FileName);
                return false;
            }

            if (expected.CertThumbprint != null)
            {
                using (X509Certificate baseCert = X509Certificate.CreateFromSignedFile(filePath))
                using (var cert2 = new X509Certificate2(baseCert))
                {
                    if (!string.Equals(cert2.Thumbprint, expected.CertThumbprint, StringComparison.OrdinalIgnoreCase))
                    {
                        failureReason = LocalizationManager.Format("DriverErrCertFmt", expected.FileName);
                        return false;
                    }
                }
            }

            return true;
        }

        private static string ComputeStreamSha256Hex(FileStream stream)
        {
            stream.Position = 0;
            using (SHA256 sha256 = SHA256.Create())
            {
                byte[] hash = sha256.ComputeHash(stream);
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash)
                {
                    sb.Append(b.ToString("X2"));
                }
                return sb.ToString();
            }
        }

        private static void DisposeStreams(List<FileStream> streams)
        {
            if (streams == null)
            {
                return;
            }

            foreach (FileStream stream in streams)
            {
                try
                {
                    stream?.Dispose();
                }
                catch (Exception ex)
                {
                    AppLogger.Log("AcpiDriverInstaller.DisposeStreams", ex);
                }
            }

            streams.Clear();
        }

        private static void EnableShutdownPrivilege()
        {
            try
            {
                using (Process current = Process.GetCurrentProcess())
                {
                    if (OpenProcessToken(current.Handle, TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out IntPtr hToken))
                    {
                        try
                        {
                            TokenPrivileges tp = new TokenPrivileges
                            {
                                PrivilegeCount = 1,
                                Attributes = SE_PRIVILEGE_ENABLED
                            };
                            if (LookupPrivilegeValue(null, SE_SHUTDOWN_NAME, out tp.Luid))
                            {
                                AdjustTokenPrivileges(hToken, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
                            }
                        }
                        finally
                        {
                            CloseHandle(hToken);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("AcpiDriverInstaller.EnableShutdownPrivilege", ex);
            }
        }

        public static void RestartComputer()
        {
            try
            {
                EnableShutdownPrivilege();

                string shutdownPath = ProcessRunner.ResolveSystemTool("shutdown.exe");
                if (ProcessRunner.Run(shutdownPath, "/r /t 0 /f", 3000, out _) == 0)
                {
                    return;
                }

                if (ExitWindowsEx(EWX_REBOOT | EWX_FORCE, 0x00020000 | 0x00000004 | 0x40000000))
                {
                    return;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("RestartComputer", ex);
            }

            try
            {
                string psPath = ProcessRunner.ResolveSystemTool("powershell.exe");
                ProcessRunner.Run(psPath, "-NoProfile -ExecutionPolicy Bypass -Command Restart-Computer -Force", 3000, out _);
            }
            catch (Exception ex)
            {
                AppLogger.Log("RestartComputerFallback", ex);
            }
        }

        public static bool UninstallDriver()
        {
            try
            {
                StartupManager.SetRunAtStartup(false);

                string scPath = ProcessRunner.ResolveSystemTool("sc.exe");
                ProcessRunner.Run(scPath, "stop AcpiBridge", 10000, out _);
                ProcessRunner.Run(scPath, "delete AcpiBridge", 10000, out _);
                ProcessRunner.Run(scPath, "stop AcpiBridge1", 10000, out _);
                ProcessRunner.Run(scPath, "delete AcpiBridge1", 10000, out _);

                RunPnpUtil("/remove-device /deviceid \"ACPI\\CLV0001\"");
                RunPnpUtil("/remove-device /deviceid \"ACPI\\CLV0002\"");
                RunPnpUtil("/remove-device \"ACPI\\CLV0001\\1\"");

                DeletePublishedDriversMatching("acpibridge");

                RunPnpUtil("/scan-devices");
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Log("UninstallDriver", ex);
                return false;
            }
        }

        private static void DeletePublishedDriversMatching(string pattern)
        {
            try
            {
                string pnpPath = ProcessRunner.ResolveSystemTool("pnputil.exe");
                if (ProcessRunner.Run(pnpPath, "/enum-drivers", 10000, out string output) >= 0 && !string.IsNullOrEmpty(output))
                {
                    var lines = output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
                    string currentPublishedName = null;

                    foreach (string line in lines)
                    {
                        string trimmed = line.Trim();
                        if (trimmed.StartsWith("Published Name:", StringComparison.OrdinalIgnoreCase))
                        {
                            currentPublishedName = trimmed.Substring(trimmed.IndexOf(':') + 1).Trim();
                        }
                        else if (trimmed.StartsWith("Original Name:", StringComparison.OrdinalIgnoreCase))
                        {
                            string origName = trimmed.Substring(trimmed.IndexOf(':') + 1).Trim();
                            if (origName.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) >= 0 && IsSafePublishedInfName(currentPublishedName))
                            {
                                RunPnpUtil(string.Format("/delete-driver {0} /uninstall /force", currentPublishedName));
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("DeletePublishedDriversMatching", ex);
            }
        }

        private static bool IsSafePublishedInfName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length < 8 || name.Length > 32)
            {
                return false;
            }
            if (!name.StartsWith("oem", StringComparison.OrdinalIgnoreCase) ||
                !name.EndsWith(".inf", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            for (int i = 3; i < name.Length - 4; i++)
            {
                if (name[i] < '0' || name[i] > '9')
                {
                    return false;
                }
            }
            return true;
        }

        private static int RunPnpUtil(string arguments, out string output)
        {
            output = string.Empty;
            try
            {
                string pnpPath = ProcessRunner.ResolveSystemTool("pnputil.exe");
                int code = ProcessRunner.Run(pnpPath, arguments, 15000, out string raw);
                output = raw.Trim();
                return code;
            }
            catch (Exception ex)
            {
                AppLogger.Log("RunPnpUtil", ex);
                return -1;
            }
        }

        private static void RunPnpUtil(string arguments)
        {
            RunPnpUtil(arguments, out _);
        }

        private static void EnsureEventLogSource()
        {
            try
            {
                if (!EventLog.SourceExists("PowerBIOSServer_Out"))
                {
                    EventLog.CreateEventSource("PowerBIOSServer_Out", "OutLog");
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("AcpiDriverInstaller.EnsureEventLogSource", ex);
            }
        }
    }
}
