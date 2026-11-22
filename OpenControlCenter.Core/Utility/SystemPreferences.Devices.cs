using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using OpenControlCenter.Controls;

namespace OpenControlCenter.Utility
{
    internal enum DevNodeState
    {
        NotPresent,
        DisabledNotPresent,
        Enabled,
        Disabled,
        OtherProblem
    }

    internal enum CameraEcSyncMode
    {
        SkipEcPowerSwitch,
        SyncEcPowerSwitch
    }

    internal readonly struct DeviceEnableOperations
    {
        public Func<DevNodeState> ReadState { get; init; }
        public Action ApplyNative { get; init; }
        public Action RunPnpUtil { get; init; }
        public Action RunPowerShell { get; init; }
    }

    public static partial class SystemPreferences
    {
        [DllImport("ole32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint CoCreateInstance(ref Guid clsid, IntPtr pv, uint ctx, ref Guid iid, out IntPtr ppv);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetSystemRadioStateDelegate(IntPtr cg, out int radioState, out int settingSource, out int p3);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetSystemRadioStateDelegate(IntPtr ptr, int state);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ReleaseDelegate(IntPtr ptr);

        private static readonly Guid CLSID_RadioManager = new Guid("581333F6-28DB-41BE-BC7A-FF201F12F3F6");
        private static readonly Guid IID_RadioManager = new Guid("DB3AFBFB-08E6-46C6-AA70-BF9A34C30AB7");
        private static readonly Guid GUID_DEVCLASS_CAMERA = new Guid("ca3e7ab9-b4c3-4ae6-8251-579ef933890f");
        private static readonly Guid GUID_DEVCLASS_IMAGE = new Guid("6bdd1fc6-810f-11d0-bec7-08002be2092f");
        private static readonly Guid GUID_DEVCLASS_DISPLAY = new Guid("4d36e968-e325-11ce-bfc1-08002be10318");

        private const uint DIGCF_PRESENT = 0x00000002;
        private const uint DIF_PROPERTYCHANGE = 0x00000012;
        private const uint DICS_ENABLE = 0x00000001;
        private const uint DICS_DISABLE = 0x00000002;
        private const uint DICS_FLAG_GLOBAL = 0x00000001;
        private const uint DICS_FLAG_CONFIGSPECIFIC = 0x00000002;
        private const uint DN_HAS_PROBLEM = 0x00000400;
        private const uint CM_PROB_DISABLED = 0x00000016;
        private const uint SPDRP_CONFIGFLAGS = 0x0000000A;
        private const uint CONFIGFLAG_DISABLED = 0x00000001;
        private const string ConsentAllow = "Allow";
        private const string ConsentDeny = "Deny";
        private const string ConsentValueName = "Value";
        private const string CameraEnabledValueName = "CameraEnabled";
        private const string MicrophoneEnabledValueName = "MicrophoneEnabled";
        private const string WebcamConsentHklmKey = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";
        private const string WebcamConsentHkcuKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";
        private const string WebcamConsentNonPackagedKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam\NonPackaged";
        private const string WebcamConsentSubKey = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";
        private const string MicConsentHklmKey = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
        private const string MicConsentHkcuKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
        private const string MicConsentNonPackagedKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone\NonPackaged";

        [StructLayout(LayoutKind.Sequential)]
        private struct SpDevInfoData
        {
            public int cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SpClassInstallHeader
        {
            public int cbSize;
            public int InstallFunction;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SpPropChangeParams
        {
            public SpClassInstallHeader ClassInstallHeader;
            public int StateChange;
            public int Scope;
            public int HwProfile;
        }

        [DllImport("setupapi.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr SetupDiGetClassDevs(
            ref Guid ClassGuid,
            [MarshalAs(UnmanagedType.LPStr)] string Enumerator,
            IntPtr hwndParent,
            uint Flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetupDiEnumDeviceInfo(
            IntPtr DeviceInfoSet,
            uint MemberIndex,
            ref SpDevInfoData DeviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetupDiSetClassInstallParams(
            IntPtr DeviceInfoSet,
            ref SpDevInfoData DeviceInfoData,
            ref SpPropChangeParams ClassInstallParams,
            int ClassInstallParamsSize);

        [DllImport("setupapi.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetupDiCallClassInstaller(
            uint InstallFunction,
            IntPtr DeviceInfoSet,
            ref SpDevInfoData DeviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

        [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetupDiGetDeviceInstanceId(
            IntPtr DeviceInfoSet,
            ref SpDevInfoData DeviceInfoData,
            StringBuilder DeviceInstanceId,
            int DeviceInstanceIdSize,
            out int RequiredSize);

        [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetupDiGetDeviceRegistryProperty(
            IntPtr DeviceInfoSet,
            ref SpDevInfoData DeviceInfoData,
            uint Property,
            out uint PropertyRegDataType,
            out uint PropertyBuffer,
            uint PropertyBufferSize,
            out uint RequiredSize);

        [DllImport("cfgmgr32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint CM_Get_DevNode_Status(
            out uint pulStatus,
            out uint pulProblemNumber,
            uint dnDevInst,
            uint ulFlags);

        private static readonly object _dgpuLock = new object();
        private static readonly object _cameraLock = new object();
        private static readonly object _cameraConsentLock = new object();
        private static long _lastCameraToggleTicks;
        private static bool _pendingCameraState;
        private static bool _hasPendingCameraState;
        private static long _pendingCameraUntilTicks;
        private static bool _desiredCameraPnpState;
        private static bool _hasDesiredCameraPnpState;
        private static bool _cameraPnpWorkerRunning;
        private static int _cameraUserMutationSeq;
        private static int _micUserMutationSeq;

        [ComImport]
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private sealed class MMDeviceEnumeratorComObject
        {
        }

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IMMDeviceCollection ppDevices);
        }

        [ComImport]
        [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig]
            int GetCount(out int pcDevices);

            [PreserveSig]
            int Item(int nDevice, out IMMDevice ppDevice);
        }

        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        }

        [ComImport]
        [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
            [PreserveSig] int GetChannelCount(out int pnChannelCount);
            [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
            [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
            [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
            [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
            [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }

        private const int VK_AIRPLANE = 0x84;
        private static long _lastMicToggleTicks;

        private static int CountClassDevices(Guid classGuid, uint flags)
        {
            int count = 0;
            IntPtr hDevInfo = SetupDiGetClassDevs(ref classGuid, null, IntPtr.Zero, flags);
            if (hDevInfo == IntPtr.Zero || hDevInfo == (IntPtr)(-1))
            {
                return 0;
            }

            try
            {
                SpDevInfoData data = new SpDevInfoData { cbSize = Marshal.SizeOf(typeof(SpDevInfoData)) };
                uint idx = 0;
                while (SetupDiEnumDeviceInfo(hDevInfo, idx, ref data))
                {
                    count++;
                    idx++;
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(hDevInfo);
            }
            return count;
        }

        private static bool TryGetPendingCameraStateLocked(out bool state)
        {
            if (_hasPendingCameraState)
            {
                if (MonotonicClock.IsBefore(_pendingCameraUntilTicks))
                {
                    state = _pendingCameraState;
                    return true;
                }
                _hasPendingCameraState = false;
            }

            state = false;
            return false;
        }

        public static bool GetCameraState()
        {
            lock (_cameraLock)
            {
                if (TryGetPendingCameraStateLocked(out bool pending))
                {
                    return pending;
                }
            }

            return ReadRawCameraState();
        }

        private static bool GetCameraStateLocked() =>
            TryGetPendingCameraStateLocked(out bool pending) ? pending : ReadRawCameraState();

        private static bool ReadRawCameraState()
        {
            if (HasDisabledCameraDevNode())
            {
                return false;
            }

            try
            {
                int installedCameras = CountClassDevices(GUID_DEVCLASS_CAMERA, 0);
                int presentCameras = CountClassDevices(GUID_DEVCLASS_CAMERA, DIGCF_PRESENT);
                if (installedCameras > 0 && presentCameras == 0)
                {
                    return false;
                }

                return !IsConsentDenied(WebcamConsentHklmKey)
                    && !IsConsentDenied(WebcamConsentHkcuKey);
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.GetCameraState.Consent", ex);
            }

            return true;
        }

        private static bool IsConsentDenied(string registryPath)
        {
            object val = Registry.GetValue(registryPath, ConsentValueName, null);
            return val != null && string.Equals(val.ToString(), ConsentDeny, StringComparison.OrdinalIgnoreCase);
        }

        private static void PersistDevicePreference(string valueName, bool enable, string logContext)
        {
            try
            {
                Registry.SetValue(AppRegistryKey, valueName, enable ? 1 : 0, RegistryValueKind.DWord);
            }
            catch (Exception ex)
            {
                AppLogger.Log(logContext, ex);
            }
        }

        private static bool? ReadSavedDevicePreference(string valueName, string logContext)
        {
            try
            {
                object val = Registry.GetValue(AppRegistryKey, valueName, null);
                return val != null ? Convert.ToInt32(val) != 0 : null;
            }
            catch (Exception ex)
            {
                AppLogger.Log(logContext, ex);
                return null;
            }
        }

        internal static void PersistCameraState(bool enable) =>
            PersistDevicePreference(CameraEnabledValueName, enable, "SystemPreferences.PersistCameraState");

        internal static void PersistMicrophoneState(bool enable) =>
            PersistDevicePreference(MicrophoneEnabledValueName, enable, "SystemPreferences.PersistMicrophoneState");

        internal static bool ShouldRestoreCameraState(
            bool desired,
            bool currentWindowsState,
            bool? currentEcPower,
            bool hasPresentCameraDevice) =>
            currentWindowsState != desired
            || ShouldWriteCameraEcPower(CameraEcSyncMode.SyncEcPowerSwitch, desired, currentEcPower)
            || (!desired && hasPresentCameraDevice);

        private static Guid[] GetActiveCameraClassGuids()
        {
            return CountClassDevices(GUID_DEVCLASS_CAMERA, 0) > 0
                ? new[] { GUID_DEVCLASS_CAMERA }
                : new[] { GUID_DEVCLASS_IMAGE };
        }

        private static bool HasDisabledCameraDevNode()
        {
            try
            {
                return GetActiveCameraClassGuids().Any(HasDisabledDeviceInClass);
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.GetCameraState.DevNode", ex);
                return false;
            }
        }

        private static bool HasDisabledDeviceInClass(Guid classGuid)
        {
            Guid guidCopy = classGuid;
            IntPtr hDevInfo = SetupDiGetClassDevs(ref guidCopy, null, IntPtr.Zero, 0);
            if (hDevInfo == IntPtr.Zero || hDevInfo == (IntPtr)(-1))
            {
                return false;
            }

            try
            {
                SpDevInfoData devInfoData = new SpDevInfoData { cbSize = Marshal.SizeOf(typeof(SpDevInfoData)) };
                uint index = 0;
                while (SetupDiEnumDeviceInfo(hDevInfo, index, ref devInfoData))
                {
                    index++;
                    if (CM_Get_DevNode_Status(out uint status, out uint problem, devInfoData.DevInst, 0) == 0 &&
                        (problem == CM_PROB_DISABLED || (status & DN_HAS_PROBLEM) != 0))
                    {
                        return true;
                    }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(hDevInfo);
            }
            return false;
        }

        public static bool ToggleCamera()
        {
            bool target;
            lock (_cameraLock)
            {
                if (MonotonicClock.ElapsedMs(_lastCameraToggleTicks) < 250.0)
                {
                    return GetCameraStateLocked();
                }

                Interlocked.Increment(ref _cameraUserMutationSeq);
                _lastCameraToggleTicks = MonotonicClock.NowTicks();
                target = !GetCameraStateLocked();
                QueueCameraStateLocked(target);
            }

            PersistCameraState(target);
            FinishCameraTransition(target, showOsd: true, CameraEcSyncMode.SyncEcPowerSwitch);
            return target;
        }

        public static bool SetCameraState(bool enable, bool showOsd = true) =>
            ApplyCameraStateTransition(enable, showOsd, CameraEcSyncMode.SyncEcPowerSwitch);

        internal static bool SetCameraStateFromHardware(bool enable, bool showOsd = true) =>
            ApplyCameraStateTransition(enable, showOsd, CameraEcSyncMode.SkipEcPowerSwitch);

        private static bool ApplyCameraStateTransition(
            bool enable,
            bool showOsd,
            CameraEcSyncMode ecSyncMode,
            bool persist = true,
            bool isUserMutation = true)
        {
            lock (_cameraLock)
            {
                if (isUserMutation)
                {
                    Interlocked.Increment(ref _cameraUserMutationSeq);
                }
                _lastCameraToggleTicks = MonotonicClock.NowTicks();
                QueueCameraStateLocked(enable);
            }

            if (persist)
            {
                PersistCameraState(enable);
            }
            FinishCameraTransition(enable, showOsd, ecSyncMode);
            return enable;
        }

        internal static void RestoreSavedCameraState()
        {
            try
            {
                bool? saved = ReadSavedDevicePreference(CameraEnabledValueName, "SystemPreferences.ReadSavedCameraState");
                bool currentWindowsState = ReadRawCameraState();
                if (!saved.HasValue)
                {
                    PersistCameraState(currentWindowsState);
                    return;
                }

                bool desired = saved.Value;
                int expectedSeq = Volatile.Read(ref _cameraUserMutationSeq);
                bool hasPresent = CountClassDevices(GUID_DEVCLASS_CAMERA, DIGCF_PRESENT) > 0;
                if (ShouldRestoreCameraState(desired, currentWindowsState, ReadEcCameraPowerState(), hasPresent))
                {
                    ApplyCameraStateTransition(
                        desired,
                        showOsd: false,
                        CameraEcSyncMode.SyncEcPowerSwitch,
                        persist: false,
                        isUserMutation: false);
                }
                else
                {
                    _lastCameraState = desired;
                    WriteCameraAppSetting(desired);
                }

                if (!desired)
                {
                    _ = VerifyCameraDisabledAfterBootAsync(expectedSeq);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.RestoreSavedCameraState", ex);
            }
        }

        private static async Task VerifyCameraDisabledAfterBootAsync(int expectedSeq)
        {
            try
            {
                await Task.Delay(2500).ConfigureAwait(false);
                if (Volatile.Read(ref _cameraUserMutationSeq) != expectedSeq)
                {
                    return;
                }

                bool hasPresent = CountClassDevices(GUID_DEVCLASS_CAMERA, DIGCF_PRESENT) > 0;
                if (ShouldRestoreCameraState(false, ReadRawCameraState(), ReadEcCameraPowerState(), hasPresent))
                {
                    ApplyCameraStateTransition(
                        enable: false,
                        showOsd: false,
                        CameraEcSyncMode.SyncEcPowerSwitch,
                        persist: false,
                        isUserMutation: false);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.VerifyCameraDisabledAfterBoot", ex);
            }
        }

        private static void WriteCameraAppSetting(bool enable)
        {
            byte[] camBytes = BitConverter.GetBytes(enable ? 1 : 0);
            InsydeDriver.WriteAppSettings(1, 6, 1, ref camBytes[0]);
        }

        private static void QueueCameraStateLocked(bool enable)
        {
            _pendingCameraState = enable;
            _hasPendingCameraState = true;
            _pendingCameraUntilTicks = MonotonicClock.DeadlineFromNowMs(3500.0);
            _lastCameraState = enable;
            _suppressCameraOsdUntilTicks = MonotonicClock.DeadlineFromNowMs(3000.0);
            _desiredCameraPnpState = enable;
            _hasDesiredCameraPnpState = true;
        }

        private static void FinishCameraTransition(bool enable, bool showOsd, CameraEcSyncMode ecSyncMode)
        {
            ApplyCameraConsentAndEc(enable, ecSyncMode);
            if (showOsd)
            {
                OsdOverlay.ShowCamera(enable);
            }
            NotifyHardwareStateChanged();
            StartCameraPnpWorkerIfNeeded();
        }

        private static void StartCameraPnpWorkerIfNeeded()
        {
            lock (_cameraLock)
            {
                if (!_cameraPnpWorkerRunning && _hasDesiredCameraPnpState)
                {
                    _cameraPnpWorkerRunning = true;
                    _ = Task.Run(ProcessCameraPnpQueue);
                }
            }
        }

        public static void SetDeviceEnabled(Guid classGuid, string[] instanceIdFilters, bool enable)
        {
            try
            {
                Guid guidCopy = classGuid;
                IntPtr hDevInfo = SetupDiGetClassDevs(ref guidCopy, null, IntPtr.Zero, 0);
                if (hDevInfo == IntPtr.Zero || hDevInfo == (IntPtr)(-1))
                    return;

                try
                {
                    SpDevInfoData devInfoData = new SpDevInfoData { cbSize = Marshal.SizeOf(typeof(SpDevInfoData)) };
                    uint index = 0;

                    while (SetupDiEnumDeviceInfo(hDevInfo, index, ref devInfoData))
                    {
                        index++;
                        string instanceId = ReadDeviceInstanceId(hDevInfo, ref devInfoData);
                        if (MatchesAnyInstanceFilter(instanceId, instanceIdFilters))
                        {
                            ApplyDeviceEnableChange(hDevInfo, ref devInfoData, instanceId, enable);
                        }
                    }
                }
                finally
                {
                    SetupDiDestroyDeviceInfoList(hDevInfo);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.SetDeviceEnabled", ex);
            }
        }

        private static string ReadDeviceInstanceId(IntPtr hDevInfo, ref SpDevInfoData devInfoData)
        {
            StringBuilder instanceIdBuf = new StringBuilder(512);
            return SetupDiGetDeviceInstanceId(hDevInfo, ref devInfoData, instanceIdBuf, instanceIdBuf.Capacity, out _)
                ? instanceIdBuf.ToString()
                : string.Empty;
        }

        private static bool MatchesAnyInstanceFilter(string instanceId, string[] instanceIdFilters)
        {
            if (instanceIdFilters == null || instanceIdFilters.Length == 0)
            {
                return true;
            }
            if (string.IsNullOrEmpty(instanceId))
            {
                return false;
            }
            return Array.Exists(instanceIdFilters, filter => instanceId.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        internal static bool IsDevNodeAtTarget(DevNodeState state, bool enable) =>
            enable
                ? state == DevNodeState.Enabled
                : (state == DevNodeState.Disabled || state == DevNodeState.DisabledNotPresent || state == DevNodeState.NotPresent);

        private static bool IsEnableTransitionComplete(DevNodeState initialState, DevNodeState currentState, bool enable)
        {
            if (!enable)
            {
                return IsDevNodeAtTarget(currentState, enable: false);
            }

            return currentState == DevNodeState.Enabled
                || (initialState == DevNodeState.DisabledNotPresent && currentState == DevNodeState.NotPresent);
        }

        internal static bool ApplyDeviceEnableStrategy(bool enable, in DeviceEnableOperations ops)
        {
            DevNodeState initialState = ops.ReadState();
            if (initialState == DevNodeState.NotPresent)
            {
                return false;
            }
            if (IsDevNodeAtTarget(initialState, enable))
            {
                return true;
            }

            Action[] attempts = { ops.ApplyNative, ops.RunPnpUtil, ops.RunPowerShell };
            foreach (Action attempt in attempts)
            {
                attempt?.Invoke();
                if (IsEnableTransitionComplete(initialState, ops.ReadState(), enable))
                {
                    return true;
                }
            }

            return false;
        }

        private static DevNodeState ReadDevNodeState(IntPtr hDevInfo, SpDevInfoData devInfoData)
        {
            if (CM_Get_DevNode_Status(out uint status, out uint problem, devInfoData.DevInst, 0) != 0)
            {
                bool hasFlags = SetupDiGetDeviceRegistryProperty(
                    hDevInfo,
                    ref devInfoData,
                    SPDRP_CONFIGFLAGS,
                    out _,
                    out uint configFlags,
                    sizeof(uint),
                    out _);
                return hasFlags && (configFlags & CONFIGFLAG_DISABLED) != 0
                    ? DevNodeState.DisabledNotPresent
                    : DevNodeState.NotPresent;
            }
            if (problem == CM_PROB_DISABLED)
            {
                return DevNodeState.Disabled;
            }
            if (problem != 0 || (status & DN_HAS_PROBLEM) != 0)
            {
                return DevNodeState.OtherProblem;
            }
            return DevNodeState.Enabled;
        }

        private static void ApplyDeviceEnableChange(IntPtr hDevInfo, ref SpDevInfoData devInfoData, string instanceId, bool enable)
        {
            SpDevInfoData localDevInfo = devInfoData;
            ApplyDeviceEnableStrategy(
                enable,
                new DeviceEnableOperations
                {
                    ReadState = () => ReadDevNodeState(hDevInfo, localDevInfo),
                    ApplyNative = () => ApplyNativeDevicePropertyChange(hDevInfo, localDevInfo, enable),
                    RunPnpUtil = () => RunPnpUtilDeviceChange(instanceId, enable),
                    RunPowerShell = () => RunPowerShellDeviceChange(instanceId, enable)
                });
        }

        private static void ApplyNativeDevicePropertyChange(IntPtr hDevInfo, SpDevInfoData devInfoData, bool enable)
        {
            SpPropChangeParams pcp = new SpPropChangeParams
            {
                ClassInstallHeader = new SpClassInstallHeader
                {
                    cbSize = Marshal.SizeOf(typeof(SpClassInstallHeader)),
                    InstallFunction = (int)DIF_PROPERTYCHANGE
                },
                StateChange = enable ? (int)DICS_ENABLE : (int)DICS_DISABLE,
                Scope = (int)DICS_FLAG_GLOBAL,
                HwProfile = 0
            };

            int pcpSize = Marshal.SizeOf(typeof(SpPropChangeParams));
            if (!SetupDiSetClassInstallParams(hDevInfo, ref devInfoData, ref pcp, pcpSize))
            {
                pcp.Scope = (int)DICS_FLAG_CONFIGSPECIFIC;
                SetupDiSetClassInstallParams(hDevInfo, ref devInfoData, ref pcp, pcpSize);
            }

            SetupDiCallClassInstaller(DIF_PROPERTYCHANGE, hDevInfo, ref devInfoData);
        }

        private static void RunPnpUtilDeviceChange(string instanceId, bool enable)
        {
            if (!IsSafeDeviceInstanceId(instanceId))
            {
                return;
            }

            try
            {
                ProcessRunner.Run(
                    ProcessRunner.ResolveSystemTool("pnputil.exe"),
                    (enable ? "/enable-device \"" : "/disable-device \"") + instanceId + "\"",
                    2000,
                    out _);
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.SetDeviceEnabled.PnpUtil", ex);
            }
        }

        private static void RunPowerShellDeviceChange(string instanceId, bool enable)
        {
            if (!IsSafeDeviceInstanceId(instanceId))
            {
                return;
            }

            try
            {
                string cmd = enable ? "Enable-PnpDevice" : "Disable-PnpDevice";
                ProcessRunner.Run(
                    ProcessRunner.ResolveSystemTool("powershell.exe"),
                    $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{cmd} -InstanceId '{instanceId}' -Confirm:$false -ErrorAction SilentlyContinue\"",
                    3000,
                    out _);
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.SetDeviceEnabled.Ps", ex);
            }
        }

        private static bool IsSafeDeviceInstanceId(string instanceId)
        {
            if (string.IsNullOrWhiteSpace(instanceId) || instanceId.Length > 200)
            {
                return false;
            }

            for (int i = 0; i < instanceId.Length; i++)
            {
                char c = instanceId[i];
                bool ok = (c >= 'a' && c <= 'z') ||
                          (c >= 'A' && c <= 'Z') ||
                          (c >= '0' && c <= '9') ||
                          c == '_' || c == '\\' || c == '&' || c == '#' ||
                          c == '.' || c == '-' || c == '{' || c == '}' ||
                          c == '+' || c == ':';
                if (!ok)
                {
                    return false;
                }
            }

            return true;
        }

        public static void SetDiscreteGpuState(bool enable)
        {
            lock (_dgpuLock)
            {
                try
                {
                    string[] discreteGpuFilters = new string[] { "PCI\\VEN_10DE", "PCI\\VEN_1002" };

                    if (enable)
                    {
                        Thread.Sleep(300);
                        RunScanDevices();
                        SetDeviceEnabled(GUID_DEVCLASS_DISPLAY, discreteGpuFilters, true);
                        RunScanDevices();

                        NvidiaPowerControl.ResetDetection();
                        if (NvidiaPowerControl.IsNvidiaPresent)
                        {
                            NvidiaPowerControl.SetTgpOffset(NvidiaPowerControl.GetTgpOffset());
                        }
                    }
                    else
                    {
                        SetDeviceEnabled(GUID_DEVCLASS_DISPLAY, discreteGpuFilters, false);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Log("SystemPreferences.SetDiscreteGpuState", ex);
                }
            }
        }

        private static void RunScanDevices()
        {
            try
            {
                ProcessRunner.Run("pnputil.exe", "/scan-devices", 3000, out _);
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.RunScanDevices", ex);
            }
        }

        public static void SetCameraHardwareState(bool enable)
        {
            SetCameraState(enable, showOsd: false);
        }

        private static void ProcessCameraPnpQueue()
        {
            try
            {
                while (true)
                {
                    bool target;
                    lock (_cameraLock)
                    {
                        if (!_hasDesiredCameraPnpState)
                        {
                            _hasPendingCameraState = false;
                            _cameraPnpWorkerRunning = false;
                            break;
                        }

                        target = _desiredCameraPnpState;
                        _hasDesiredCameraPnpState = false;
                    }

                    ApplyCameraPnpDevices(target);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.ProcessCameraPnpQueue", ex);
                lock (_cameraLock)
                {
                    _hasPendingCameraState = false;
                    _hasDesiredCameraPnpState = false;
                    _cameraPnpWorkerRunning = false;
                }
            }

            _lastCameraState = GetCameraState();
            NotifyHardwareStateChanged();
        }

        internal static bool ShouldWriteCameraEcPower(CameraEcSyncMode syncMode, bool targetEnable, bool? currentEcCameraPower)
        {
            if (syncMode == CameraEcSyncMode.SkipEcPowerSwitch)
            {
                return false;
            }

            return !currentEcCameraPower.HasValue || currentEcCameraPower.Value != targetEnable;
        }

        private static bool? ReadEcCameraPowerState()
        {
            try
            {
                int ecState = 0;
                return InsydeDriver.GetDCHU_Data_Integer(6, ref ecState) >= 0 ? ecState != 0 : null;
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.ReadEcCameraPowerState", ex);
                return null;
            }
        }

        private static bool HasNewerCameraTransitionPending()
        {
            lock (_cameraLock)
            {
                return _hasDesiredCameraPnpState;
            }
        }

        private static bool WaitForCameraPresenceChange(bool waitForPresent, int maxWaitMs, int stepMs)
        {
            for (int waited = 0; waited < maxWaitMs; waited += stepMs)
            {
                if (HasNewerCameraTransitionPending())
                {
                    return false;
                }

                bool hasPresent = CountClassDevices(GUID_DEVCLASS_CAMERA, DIGCF_PRESENT) > 0;
                if (hasPresent == waitForPresent)
                {
                    return true;
                }

                Thread.Sleep(stepMs);
            }

            return (CountClassDevices(GUID_DEVCLASS_CAMERA, DIGCF_PRESENT) > 0) == waitForPresent;
        }

        private static void ApplyCameraPnpDevices(bool enable)
        {
            try
            {
                if (!enable &&
                    ReadEcCameraPowerState() == false &&
                    WaitForCameraPresenceChange(waitForPresent: false, maxWaitMs: 450, stepMs: 50))
                {
                    // EC USB 5V power cut already detached the camera cleanly; avoid stamping ConfigFlags = 1.
                    return;
                }

                if (enable &&
                    CountClassDevices(GUID_DEVCLASS_CAMERA, 0) > 0 &&
                    CountClassDevices(GUID_DEVCLASS_CAMERA, DIGCF_PRESENT) == 0)
                {
                    WaitForCameraPresenceChange(waitForPresent: true, maxWaitMs: 1800, stepMs: 100);
                }

                if (HasNewerCameraTransitionPending())
                {
                    return;
                }

                foreach (Guid classGuid in GetActiveCameraClassGuids())
                {
                    SetDeviceEnabled(classGuid, null, enable);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.SetCameraHardwareState.Dev", ex);
            }
        }

        private static void ApplyCameraConsentAndEc(bool enable, CameraEcSyncMode ecSyncMode)
        {
            lock (_cameraConsentLock)
            {
                bool effectiveEnable;
                lock (_cameraLock)
                {
                    effectiveEnable = _hasPendingCameraState ? _pendingCameraState : enable;
                }

                string regValue = effectiveEnable ? ConsentAllow : ConsentDeny;
                try
                {
                    Registry.SetValue(WebcamConsentHklmKey, ConsentValueName, regValue, RegistryValueKind.String);
                }
                catch
                {
                    // HKLM write requires elevation when not elevated
                }

                try
                {
                    Registry.SetValue(WebcamConsentHkcuKey, ConsentValueName, regValue, RegistryValueKind.String);
                    Registry.SetValue(WebcamConsentNonPackagedKey, ConsentValueName, regValue, RegistryValueKind.String);

                    using (RegistryKey consentKey = Registry.CurrentUser.OpenSubKey(WebcamConsentSubKey, true))
                    {
                        if (consentKey != null)
                        {
                            foreach (string subName in consentKey.GetSubKeyNames())
                            {
                                try
                                {
                                    using (RegistryKey subKey = consentKey.OpenSubKey(subName, true))
                                    {
                                        subKey?.SetValue(ConsentValueName, regValue, RegistryValueKind.String);
                                    }
                                }
                                catch (Exception ex)
                                {
                                    AppLogger.Log("SystemPreferences.SetCameraHardwareState.ConsentSub", ex);
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Log("SystemPreferences.SetCameraHardwareState.Consent", ex);
                }

                try
                {
                    byte[] camBytes = BitConverter.GetBytes(effectiveEnable ? 1 : 0);
                    InsydeDriver.WriteAppSettings(1, 6, 1, ref camBytes[0]);
                    if (ShouldWriteCameraEcPower(ecSyncMode, effectiveEnable, ReadEcCameraPowerState()))
                    {
                        InsydeDriver.SetDCHU_Data(34, camBytes, 4);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Log("SystemPreferences.SetCameraHardwareState.Ec", ex);
                }

                SendHKeyMessage(257, (byte)(effectiveEnable ? 1 : 0));
            }
        }

        private static void ReleaseComObjectSafe(object comObj)
        {
            if (comObj != null && Marshal.IsComObject(comObj))
            {
                Marshal.ReleaseComObject(comObj);
            }
        }

        internal static bool ResolveEffectiveMicrophoneState(bool? endpointMuted, bool consentDenied, bool? ecMuted)
        {
            if (endpointMuted == true || consentDenied)
            {
                return false;
            }

            if (endpointMuted.HasValue)
            {
                return !endpointMuted.Value;
            }

            return !ecMuted.HasValue || !ecMuted.Value;
        }

        private static bool IsMicrophoneConsentDenied()
        {
            try
            {
                return IsConsentDenied(MicConsentHkcuKey) || IsConsentDenied(MicConsentHklmKey);
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.GetMicrophoneState.Reg", ex);
                return false;
            }
        }

        private static void ForEachCaptureEndpoint(Func<IAudioEndpointVolume, bool> visitor, string logContext)
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDeviceCollection collection = null;
            try
            {
                enumerator = (object)new MMDeviceEnumeratorComObject() as IMMDeviceEnumerator;
                if (enumerator == null || enumerator.EnumAudioEndpoints(1, 1, out collection) != 0 || collection == null)
                {
                    return;
                }

                collection.GetCount(out int count);
                Guid iid = typeof(IAudioEndpointVolume).GUID;
                for (int i = 0; i < count; i++)
                {
                    if (VisitCaptureEndpoint(collection, i, ref iid, visitor))
                    {
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log(logContext, ex);
            }
            finally
            {
                ReleaseComObjectSafe(collection);
                ReleaseComObjectSafe(enumerator);
            }
        }

        private static bool VisitCaptureEndpoint(
            IMMDeviceCollection collection,
            int index,
            ref Guid iid,
            Func<IAudioEndpointVolume, bool> visitor)
        {
            IMMDevice device = null;
            object epObj = null;
            try
            {
                if (collection.Item(index, out device) == 0 && device != null &&
                    device.Activate(ref iid, 23, IntPtr.Zero, out epObj) == 0 &&
                    epObj is IAudioEndpointVolume endpointVolume)
                {
                    return visitor(endpointVolume);
                }
            }
            finally
            {
                ReleaseComObjectSafe(epObj);
                ReleaseComObjectSafe(device);
            }

            return false;
        }

        private static bool? TryReadMicrophoneEndpointMuted()
        {
            bool? muted = null;
            ForEachCaptureEndpoint(
                ep =>
                {
                    if (ep.GetMute(out bool isMuted) == 0)
                    {
                        muted = isMuted;
                        return true;
                    }
                    return false;
                },
                "SystemPreferences.GetMicrophoneState.Com");
            return muted;
        }

        private static bool? TryReadEcMicrophoneMuted()
        {
            try
            {
                byte val = 0;
                if (InsydeDriver.ReadAppSettings(1, 41, 1, ref val) != 0)
                {
                    return val != 0;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.GetMicrophoneState.Ec", ex);
            }
            return null;
        }

        public static bool GetMicrophoneState() =>
            ResolveEffectiveMicrophoneState(
                TryReadMicrophoneEndpointMuted(),
                IsMicrophoneConsentDenied(),
                TryReadEcMicrophoneMuted());

        public static bool ToggleMicrophone()
        {
            if (MonotonicClock.ElapsedMs(_lastMicToggleTicks) < 250.0)
            {
                return _lastMicState ?? GetMicrophoneState();
            }
            _lastMicToggleTicks = MonotonicClock.NowTicks();
            bool target = !GetMicrophoneState();
            SetMicrophoneState(target);
            OsdOverlay.ShowMicrophone(target);
            return target;
        }

        public static void SetMicrophoneState(bool enable) =>
            SetMicrophoneStateInternal(enable, persist: true, isUserMutation: true);

        private static void SetMicrophoneStateInternal(bool enable, bool persist, bool isUserMutation)
        {
            if (isUserMutation)
            {
                Interlocked.Increment(ref _micUserMutationSeq);
            }

            _lastMicState = enable;
            _suppressMicOsdUntilTicks = MonotonicClock.DeadlineFromNowMs(2500.0);

            Guid ctx = Guid.Empty;
            ForEachCaptureEndpoint(
                ep =>
                {
                    ep.SetMute(!enable, ref ctx);
                    return false;
                },
                "SystemPreferences.SetMicrophoneState.Com");

            ApplyMicrophoneConsentAndEc(enable);
            if (persist)
            {
                PersistMicrophoneState(enable);
            }

            NotifyHardwareStateChanged();
        }

        private static void ApplyMicrophoneConsentAndEc(bool enable)
        {
            string regValue = enable ? ConsentAllow : ConsentDeny;
            try
            {
                Registry.SetValue(MicConsentHkcuKey, ConsentValueName, regValue, RegistryValueKind.String);
                Registry.SetValue(MicConsentNonPackagedKey, ConsentValueName, regValue, RegistryValueKind.String);
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.SetMicrophoneState.Hkcu", ex);
            }

            try
            {
                Registry.SetValue(MicConsentHklmKey, ConsentValueName, regValue, RegistryValueKind.String);
            }
            catch
            {
                // HKLM write requires elevation when not elevated
            }

            try
            {
                byte mutedByte = (byte)(enable ? 0 : 1);
                InsydeDriver.WriteAppSettings(1, 41, 1, ref mutedByte);
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.SetMicrophoneState.Ec", ex);
            }
        }

        internal static void RestoreSavedMicrophoneState()
        {
            try
            {
                bool? saved = ReadSavedDevicePreference(MicrophoneEnabledValueName, "SystemPreferences.ReadSavedMicrophoneState");
                bool? endpointMuted = TryReadMicrophoneEndpointMuted();
                bool consentDenied = IsMicrophoneConsentDenied();
                bool? ecMuted = TryReadEcMicrophoneMuted();

                bool desired;
                bool needsSync;
                if (!saved.HasValue)
                {
                    desired = !consentDenied && ResolveEffectiveMicrophoneState(endpointMuted, consentDenied: false, ecMuted);
                    PersistMicrophoneState(desired);
                    needsSync = !desired && (endpointMuted != true || ecMuted != true);
                }
                else
                {
                    desired = saved.Value;
                    bool expectedMute = !desired;
                    needsSync = endpointMuted != expectedMute
                        || consentDenied != expectedMute
                        || ecMuted != expectedMute;
                }

                _lastMicState = desired;
                if (needsSync)
                {
                    SetMicrophoneStateInternal(desired, persist: false, isUserMutation: false);
                }

                int expectedSeq = Volatile.Read(ref _micUserMutationSeq);
                _ = VerifyMicrophoneStateAfterBootAsync(desired, expectedSeq);
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.RestoreSavedMicrophoneState", ex);
            }
        }

        private static async Task VerifyMicrophoneStateAfterBootAsync(bool desired, int expectedSeq)
        {
            try
            {
                int[] delaysMs = { 1500, 2500 };
                foreach (int delayMs in delaysMs)
                {
                    await Task.Delay(delayMs).ConfigureAwait(false);
                    if (Volatile.Read(ref _micUserMutationSeq) != expectedSeq)
                    {
                        return;
                    }

                    bool? endpointMuted = TryReadMicrophoneEndpointMuted();
                    if ((endpointMuted.HasValue && endpointMuted.Value != !desired) ||
                        GetMicrophoneState() != desired)
                    {
                        SetMicrophoneStateInternal(desired, persist: false, isUserMutation: false);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.VerifyMicrophoneStateAfterBoot", ex);
            }
        }

        private static T RunInSta<T>(Func<T> action)
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            {
                return action();
            }

            T result = default;
            Exception error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    result = action();
                }
                catch (Exception ex)
                {
                    error = ex;
                }
            })
            {
                IsBackground = true,
                Name = "RadioManagerSta"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (error != null)
            {
                throw error;
            }
            return result;
        }

        private static bool TryOpenRadioManagerVtable(out IntPtr irm, out IntPtr[] methods, out ReleaseDelegate release)
        {
            irm = IntPtr.Zero;
            methods = null;
            release = null;

            Guid clsid = CLSID_RadioManager;
            Guid iid = IID_RadioManager;
            if (CoCreateInstance(ref clsid, IntPtr.Zero, 4, ref iid, out irm) != 0 || irm == IntPtr.Zero)
            {
                irm = IntPtr.Zero;
                return false;
            }

            IntPtr vtbl = Marshal.ReadIntPtr(irm);
            if (vtbl == IntPtr.Zero)
            {
                return false;
            }

            methods = new IntPtr[8];
            Marshal.Copy(vtbl, methods, 0, 8);
            if (methods[2] == IntPtr.Zero || methods[5] == IntPtr.Zero)
            {
                return false;
            }

            release = (ReleaseDelegate)Marshal.GetDelegateForFunctionPointer(methods[2], typeof(ReleaseDelegate));
            return true;
        }

        public static bool GetAirplaneModeState()
        {
            try
            {
                return RunInSta(() =>
                {
                    IntPtr irm = IntPtr.Zero;
                    ReleaseDelegate release = null;
                    try
                    {
                        if (TryOpenRadioManagerVtable(out irm, out IntPtr[] methods, out release))
                        {
                            var getState = (GetSystemRadioStateDelegate)Marshal.GetDelegateForFunctionPointer(methods[5], typeof(GetSystemRadioStateDelegate));
                            if (getState(irm, out int currentState, out _, out _) == 0)
                            {
                                return currentState == 0;
                            }
                        }
                    }
                    finally
                    {
                        if (irm != IntPtr.Zero && release != null)
                        {
                            release(irm);
                        }
                    }
                    return false;
                });
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.GetAirplaneModeState", ex);
            }
            return false;
        }

        public static bool ToggleAirplaneMode()
        {
            SendHKeyMessage(264, 0);

            bool newActiveState = false;
            bool toggledViaCom = false;
            try
            {
                (toggledViaCom, newActiveState) = RunInSta(() =>
                {
                    IntPtr irm = IntPtr.Zero;
                    ReleaseDelegate release = null;
                    try
                    {
                        if (TryOpenRadioManagerVtable(out irm, out IntPtr[] methods, out release) && methods[6] != IntPtr.Zero)
                        {
                            var getState = (GetSystemRadioStateDelegate)Marshal.GetDelegateForFunctionPointer(methods[5], typeof(GetSystemRadioStateDelegate));
                            var setState = (SetSystemRadioStateDelegate)Marshal.GetDelegateForFunctionPointer(methods[6], typeof(SetSystemRadioStateDelegate));
                            if (getState(irm, out int currentState, out _, out _) == 0)
                            {
                                int targetState = (currentState == 0) ? 1 : 0;
                                setState(irm, targetState);
                                return (true, targetState == 0);
                            }
                        }
                    }
                    finally
                    {
                        if (irm != IntPtr.Zero && release != null)
                        {
                            release(irm);
                        }
                    }
                    return (false, false);
                });
            }
            catch (Exception ex)
            {
                AppLogger.Log("SystemPreferences.ToggleAirplaneMode", ex);
            }

            if (!toggledViaCom)
            {
                NativeMethods.keybd_event(VK_AIRPLANE, 0x47, 0, 0);
                NativeMethods.keybd_event(VK_AIRPLANE, 0x47, NativeMethods.KEYEVENTF_KEYUP, 0);
            }

            _lastAirplaneState = newActiveState;
            _suppressAirplaneOsdUntilTicks = MonotonicClock.DeadlineFromNowMs(2000.0);
            OsdOverlay.ShowAirplane(newActiveState);
            NotifyHardwareStateChanged();
            return newActiveState;
        }
    }
}

