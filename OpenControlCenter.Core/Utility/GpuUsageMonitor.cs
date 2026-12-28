using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenControlCenter.Utility;

/// <summary>Describes an active DXGI hardware graphics adapter.</summary>
public sealed record GpuAdapterInfo(
    string Description,
    uint VendorId,
    ulong DedicatedVideoMemoryBytes,
    ulong LuidKey);

/// <summary>Snapshot of Integrated and Dedicated GPU utilization and MUX availability state.</summary>
public readonly record struct GpuUsageSnapshot(
    bool HasIntegratedGpu,
    string IntegratedName,
    double IntegratedUsagePercent,
    bool IsIntegratedDisabled,
    bool HasDedicatedGpu,
    string DedicatedName,
    double DedicatedUsagePercent,
    bool IsDedicatedDisabled,
    bool IsDedicatedSleeping = false);

/// <summary>
/// Samples per-GPU utilization percentages via DXGI adapter enumeration and native PDH
/// (<c>\GPU Engine(*)\Utilization Percentage</c>) without blocking the UI thread.
/// </summary>
public sealed class GpuUsageMonitor : IDisposable
{
    private const uint VendorMicrosoft = 0x1414;
    private const uint VendorNvidia = 0x10DE;
    private const uint VendorIntel = 0x8086;
    private const uint DxgiAdapterFlagSoftware = 2;
    private const ulong DedicatedVramThresholdBytes = 2UL * 1024 * 1024 * 1024;
    private const ulong MultiAdapterDedicatedMinBytes = 1024UL * 1024 * 1024;
    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhCstatusValidData = 0;
    private const uint PdhCstatusNewData = 1;
    private const int PdhMoreData = unchecked((int)0x800007D2);
    private const uint DigcfPresent = 0x00000002;
    private const uint SpdrpHardwareId = 0x00000001;
    private const int PowerDeviceD1 = 2;
    private const int PowerDeviceD3 = 4;
    private static readonly long SleepProbeCacheTicks = TimeSpan.FromMilliseconds(500).Ticks;

    private static readonly Guid IidDxgiFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid GuidDevClassDisplay = new("4d36e968-e325-11ce-bfc1-08002be10318");
    private static readonly DevPropKey DevPkeyDevicePowerData = new(
        new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
        32);

    private static readonly object SleepProbeLock = new();
    private static long _lastSleepProbeTicks;
    private static bool _lastDedicatedSleeping;

    private readonly object _sync = new();
    private IntPtr _pdhQuery;
    private IntPtr _pdhCounter;
    private IntPtr _pdhBuffer;
    private uint _pdhBufferSize;
    private bool _pdhInitialized;
    private bool _hasBaselineCollect;
    private bool _everSawDedicated;
    private bool _disposed;

    private IReadOnlyList<GpuAdapterInfo>? _cachedAdapters;

    /// <summary>Samples current Integrated and Dedicated GPU usage.</summary>
    public GpuUsageSnapshot Sample(
        bool refreshAdapters,
        bool gpuMuxSupported,
        bool gpuMuxDiscreteOnly,
        bool nvidiaPresentHint,
        string gpuModelHint,
        bool powerSaverActive = false)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return default;
            }

            if (refreshAdapters || _cachedAdapters is null)
            {
                _cachedAdapters = EnumerateDxgiHardwareAdapters();
            }

            Dictionary<ulong, double> usageByLuid = SamplePdhEngineUsageByLuid();
            bool dedicatedSleeping = !powerSaverActive && IsDedicatedGpuSleeping();
            GpuUsageSnapshot snapshot = ResolveGpuStatus(
                _cachedAdapters,
                usageByLuid,
                gpuMuxSupported,
                gpuMuxDiscreteOnly,
                nvidiaPresentHint || _everSawDedicated,
                gpuModelHint,
                powerSaverActive,
                dedicatedSleeping);
            if (snapshot.HasDedicatedGpu)
            {
                _everSawDedicated = true;
            }
            return snapshot;
        }
    }

    /// <summary>
    /// Checks whether the discrete GPU is currently in a Dx sleep state (D1–D3) via SetupAPI
    /// <c>DEVPKEY_Device_PowerData</c> without waking the GPU.
    /// </summary>
    public static bool IsDedicatedGpuSleeping()
    {
        long now = Environment.TickCount64 * TimeSpan.TicksPerMillisecond;
        lock (SleepProbeLock)
        {
            if (_lastSleepProbeTicks != 0 && (now - _lastSleepProbeTicks) < SleepProbeCacheTicks)
            {
                return _lastDedicatedSleeping;
            }

            bool sleeping = ProbeDedicatedGpuSleeping();
            _lastDedicatedSleeping = sleeping;
            _lastSleepProbeTicks = now;
            return sleeping;
        }
    }

    /// <summary>Parses <c>PD_MostRecentPowerState</c> from a <c>CM_POWER_DATA</c> buffer (offset 4).</summary>
    public static int ParsePowerDataDeviceState(ReadOnlySpan<byte> powerData)
    {
        return powerData.Length >= 8 ? BinaryPrimitives.ReadInt32LittleEndian(powerData.Slice(4, 4)) : 0;
    }

    /// <summary>Returns true for runtime-suspended device power states D1–D3.</summary>
    public static bool IsSleepingPowerState(int powerState)
    {
        return powerState is >= PowerDeviceD1 and <= PowerDeviceD3;
    }

    private static bool ProbeDedicatedGpuSleeping()
    {
        Guid displayClass = GuidDevClassDisplay;
        IntPtr devInfoSet = SetupDiGetClassDevsW(ref displayClass, null, IntPtr.Zero, DigcfPresent);
        if (devInfoSet == IntPtr.Zero || devInfoSet == new IntPtr(-1))
        {
            return false;
        }

        try
        {
            var devInfo = new SpDevInfoData { cbSize = (uint)Marshal.SizeOf<SpDevInfoData>() };
            bool foundIntel = false;
            int? nvidiaState = null;
            int? otherNonIntelState = null;

            for (uint i = 0; SetupDiEnumDeviceInfo(devInfoSet, i, ref devInfo); i++)
            {
                string hwId = ReadHardwareId(devInfoSet, ref devInfo);
                if (string.IsNullOrEmpty(hwId) || hwId.IndexOf(@"PCI\VEN_", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                if (hwId.IndexOf("VEN_8086", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    foundIntel = true;
                    continue;
                }

                int state = ReadDevicePowerState(devInfoSet, ref devInfo);
                if (hwId.IndexOf("VEN_10DE", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    nvidiaState = state;
                    break;
                }

                otherNonIntelState ??= state;
            }

            if (nvidiaState.HasValue)
            {
                return IsSleepingPowerState(nvidiaState.Value);
            }

            return foundIntel && otherNonIntelState.HasValue && IsSleepingPowerState(otherNonIntelState.Value);
        }
        catch (Exception ex)
        {
            AppLogger.Log("GpuUsageMonitor.ProbeDedicatedGpuSleeping", ex);
            return false;
        }
        finally
        {
            _ = SetupDiDestroyDeviceInfoList(devInfoSet);
        }
    }

    private static string ReadHardwareId(IntPtr devInfoSet, ref SpDevInfoData devInfo)
    {
        byte[] buf = new byte[512];
        if (!SetupDiGetDeviceRegistryPropertyW(devInfoSet, ref devInfo, SpdrpHardwareId, out _, buf, (uint)buf.Length, out uint required)
            || required < 2)
        {
            return string.Empty;
        }

        int len = (int)Math.Min((uint)buf.Length, required);
        return Encoding.Unicode.GetString(buf, 0, len);
    }

    private static int ReadDevicePowerState(IntPtr devInfoSet, ref SpDevInfoData devInfo)
    {
        DevPropKey key = DevPkeyDevicePowerData;
        byte[] buf = new byte[64];
        if (!SetupDiGetDevicePropertyW(devInfoSet, ref devInfo, ref key, out _, buf, (uint)buf.Length, out uint required, 0)
            || required < 8)
        {
            return 0;
        }

        return ParsePowerDataDeviceState(buf.AsSpan(0, (int)Math.Min((uint)buf.Length, required)));
    }

    /// <summary>Splits DXGI hardware adapters into at most one Integrated and one Dedicated GPU.</summary>
    public static (GpuAdapterInfo? Integrated, GpuAdapterInfo? Dedicated) ClassifyAdapters(
        IReadOnlyList<GpuAdapterInfo> adapters)
    {
        if (adapters.Count == 0)
        {
            return (null, null);
        }

        if (adapters.Count == 1)
        {
            GpuAdapterInfo single = adapters[0];
            bool singleIsDedicated = single.VendorId == VendorNvidia
                || single.DedicatedVideoMemoryBytes >= DedicatedVramThresholdBytes;
            return singleIsDedicated ? (null, single) : (single, null);
        }

        GpuAdapterInfo? dedicated = SelectDedicatedAdapter(adapters);
        GpuAdapterInfo? integrated = SelectIntegratedAdapter(adapters, dedicated);
        return (integrated, dedicated);
    }

    private static GpuAdapterInfo? SelectDedicatedAdapter(IReadOnlyList<GpuAdapterInfo> adapters)
    {
        GpuAdapterInfo? dedicated = null;
        for (int i = 0; i < adapters.Count; i++)
        {
            if (IsBetterDedicatedCandidate(adapters[i], dedicated))
            {
                dedicated = adapters[i];
            }
        }

        // Only treat the largest adapter as dedicated if it is NVIDIA or carries >= 1 GiB dedicated VRAM.
        if (dedicated is not null
            && dedicated.VendorId != VendorNvidia
            && dedicated.DedicatedVideoMemoryBytes < MultiAdapterDedicatedMinBytes)
        {
            return null;
        }

        return dedicated;
    }

    private static bool IsBetterDedicatedCandidate(GpuAdapterInfo candidate, GpuAdapterInfo? current)
    {
        if (current is null)
        {
            return true;
        }
        if (candidate.VendorId == VendorNvidia)
        {
            return current.VendorId != VendorNvidia
                || candidate.DedicatedVideoMemoryBytes > current.DedicatedVideoMemoryBytes;
        }
        return current.VendorId != VendorNvidia
            && candidate.DedicatedVideoMemoryBytes > current.DedicatedVideoMemoryBytes;
    }

    private static GpuAdapterInfo? SelectIntegratedAdapter(
        IReadOnlyList<GpuAdapterInfo> adapters,
        GpuAdapterInfo? dedicated)
    {
        GpuAdapterInfo? integrated = null;
        for (int i = 0; i < adapters.Count; i++)
        {
            GpuAdapterInfo candidate = adapters[i];
            if (!ReferenceEquals(candidate, dedicated)
                && (candidate.VendorId == VendorIntel || integrated is null))
            {
                integrated = candidate;
            }
        }
        return integrated;
    }

    /// <summary>Resolves dashboard display metrics and MUX/Power Saver disabled states from adapter info and PDH samples.</summary>
    public static GpuUsageSnapshot ResolveGpuStatus(
        IReadOnlyList<GpuAdapterInfo> adapters,
        IReadOnlyDictionary<ulong, double> usageByLuid,
        bool gpuMuxSupported,
        bool gpuMuxDiscreteOnly,
        bool nvidiaPresentHint,
        string gpuModelHint,
        bool powerSaverActive = false,
        bool dedicatedSleeping = false)
    {
        (GpuAdapterInfo? integrated, GpuAdapterInfo? dedicated) = ClassifyAdapters(adapters);

        bool muxEnabled = gpuMuxSupported && gpuMuxDiscreteOnly;
        bool hasDedicated = dedicated is not null
            || nvidiaPresentHint
            || (powerSaverActive && !string.IsNullOrWhiteSpace(gpuModelHint));
        bool isIntegratedDisabled = muxEnabled;
        bool isDedicatedDisabled = powerSaverActive;
        bool isDedicatedSleeping = hasDedicated && !isDedicatedDisabled && dedicatedSleeping;
        bool hasIntegrated = integrated is not null || muxEnabled || powerSaverActive;

        double integratedUsage = 0.0;
        if (!isIntegratedDisabled
            && integrated is not null
            && usageByLuid.TryGetValue(integrated.LuidKey, out double iVal))
        {
            integratedUsage = Math.Clamp(iVal, 0.0, 100.0);
        }

        double dedicatedUsage = 0.0;
        if (!isDedicatedDisabled
            && !isDedicatedSleeping
            && dedicated is not null
            && usageByLuid.TryGetValue(dedicated.LuidKey, out double dVal))
        {
            dedicatedUsage = Math.Clamp(dVal, 0.0, 100.0);
        }

        string integratedName = integrated?.Description ?? string.Empty;
        string dedicatedName = dedicated?.Description ?? gpuModelHint;

        return new GpuUsageSnapshot(
            HasIntegratedGpu: hasIntegrated,
            IntegratedName: integratedName,
            IntegratedUsagePercent: integratedUsage,
            IsIntegratedDisabled: isIntegratedDisabled,
            HasDedicatedGpu: hasDedicated,
            DedicatedName: dedicatedName,
            DedicatedUsagePercent: dedicatedUsage,
            IsDedicatedDisabled: isDedicatedDisabled,
            IsDedicatedSleeping: isDedicatedSleeping);
    }

    /// <summary>
    /// Aggregates per-process PDH GPU Engine instances using Windows Task Manager semantics:
    /// sum utilization across processes sharing the same (LUID, engine) key, then take the max
    /// across engines per LUID and clamp to [0, 100].
    /// </summary>
    public static Dictionary<ulong, double> AggregatePdhEngineInstances(
        IEnumerable<(string InstanceName, double Value)> samples)
    {
        var sumByLuidAndEngine = new Dictionary<(ulong Luid, string EngineKey), double>();

        foreach ((string instanceName, double value) in samples)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < 0)
            {
                continue;
            }

            if (!TryParseLuidAndEngineKey(instanceName, out ulong luid, out string engineKey))
            {
                continue;
            }

            (ulong, string) key = (luid, engineKey);
            sumByLuidAndEngine.TryGetValue(key, out double current);
            sumByLuidAndEngine[key] = current + value;
        }

        var maxByLuid = new Dictionary<ulong, double>();
        foreach (KeyValuePair<(ulong Luid, string EngineKey), double> kv in sumByLuidAndEngine)
        {
            double clamped = Math.Clamp(kv.Value, 0.0, 100.0);
            if (!maxByLuid.TryGetValue(kv.Key.Luid, out double currentMax) || clamped > currentMax)
            {
                maxByLuid[kv.Key.Luid] = clamped;
            }
        }

        return maxByLuid;
    }

    /// <summary>Parses a PDH GPU Engine instance name such as pid_123_luid_0x00000000_0x0001205B_phys_0_eng_0_engtype_3D.</summary>
    public static bool TryParseLuidAndEngineKey(string? instanceName, out ulong luidKey, out string engineKey)
    {
        luidKey = 0;
        engineKey = string.Empty;
        if (string.IsNullOrEmpty(instanceName))
        {
            return false;
        }

        const string luidPrefix = "luid_0x";
        int luidIdx = instanceName.IndexOf(luidPrefix, StringComparison.OrdinalIgnoreCase);
        if (luidIdx < 0)
        {
            return false;
        }

        int highStart = luidIdx + luidPrefix.Length;
        int sepIdx = instanceName.IndexOf("_0x", highStart, StringComparison.OrdinalIgnoreCase);
        if (sepIdx <= highStart)
        {
            return false;
        }

        int lowStart = sepIdx + 3;
        int lowEnd = instanceName.IndexOf('_', lowStart);
        if (lowEnd <= lowStart)
        {
            return false;
        }

        if (!uint.TryParse(instanceName.AsSpan(highStart, sepIdx - highStart), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint high)
            || !uint.TryParse(instanceName.AsSpan(lowStart, lowEnd - lowStart), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint low))
        {
            return false;
        }

        luidKey = ((ulong)high << 32) | low;
        engineKey = instanceName.Substring(lowEnd + 1);
        return engineKey.Length > 0;
    }

    private static List<GpuAdapterInfo> EnumerateDxgiHardwareAdapters()
    {
        var result = new List<GpuAdapterInfo>(2);
        IntPtr factory = IntPtr.Zero;
        try
        {
            Guid iid = IidDxgiFactory1;
            if (CreateDXGIFactory1(ref iid, out factory) != 0 || factory == IntPtr.Zero)
            {
                return result;
            }

            IntPtr factoryVtbl = Marshal.ReadIntPtr(factory);
            // IDXGIFactory1::EnumAdapters1 is at vtable slot 12 (IUnknown 3 + IDXGIObject 4 + IDXGIFactory 5).
            var enumAdapters1 = Marshal.GetDelegateForFunctionPointer<EnumAdapters1Delegate>(
                Marshal.ReadIntPtr(factoryVtbl, 12 * IntPtr.Size));

            uint index = 0;
            while (enumAdapters1(factory, index++, out IntPtr adapter) == 0 && adapter != IntPtr.Zero)
            {
                try
                {
                    IntPtr adapterVtbl = Marshal.ReadIntPtr(adapter);
                    // IDXGIAdapter1::GetDesc1 is at vtable slot 10 (IUnknown 3 + IDXGIObject 4 + IDXGIAdapter 3).
                    var getDesc1 = Marshal.GetDelegateForFunctionPointer<GetDesc1Delegate>(
                        Marshal.ReadIntPtr(adapterVtbl, 10 * IntPtr.Size));

                    if (getDesc1(adapter, out DxgiAdapterDesc1 desc) == 0)
                    {
                        bool isSoftware = (desc.Flags & DxgiAdapterFlagSoftware) != 0 || desc.VendorId == VendorMicrosoft;
                        if (!isSoftware)
                        {
                            ulong luidKey = ((ulong)(uint)desc.AdapterLuid.HighPart << 32) | desc.AdapterLuid.LowPart;
                            result.Add(new GpuAdapterInfo(
                                desc.Description?.Trim() ?? string.Empty,
                                desc.VendorId,
                                (ulong)desc.DedicatedVideoMemory,
                                luidKey));
                        }
                    }
                }
                finally
                {
                    Marshal.Release(adapter);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Log("GpuUsageMonitor.EnumerateDxgiHardwareAdapters", ex);
        }
        finally
        {
            if (factory != IntPtr.Zero)
            {
                Marshal.Release(factory);
            }
        }

        return result;
    }

    private Dictionary<ulong, double> SamplePdhEngineUsageByLuid()
    {
        try
        {
            if (!TryEnsurePdhQueryInitialized())
            {
                return new Dictionary<ulong, double>();
            }

            if (PdhCollectQueryData(_pdhQuery) != 0)
            {
                return new Dictionary<ulong, double>();
            }

            // Rate counters need two collections before valid samples can be read.
            if (!_hasBaselineCollect)
            {
                _hasBaselineCollect = true;
                return new Dictionary<ulong, double>();
            }

            if (!TryReadPdhCounterArray(out uint itemCount))
            {
                return new Dictionary<ulong, double>();
            }

            return AggregatePdhEngineInstances(ParsePdhItems(itemCount));
        }
        catch (Exception ex)
        {
            AppLogger.Log("GpuUsageMonitor.SamplePdhEngineUsageByLuid", ex);
            return new Dictionary<ulong, double>();
        }
    }

    private bool TryEnsurePdhQueryInitialized()
    {
        if (!_pdhInitialized)
        {
            _pdhInitialized = true;
            if (PdhOpenQueryW(null, IntPtr.Zero, out _pdhQuery) != 0
                || PdhAddEnglishCounterW(_pdhQuery, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _pdhCounter) != 0)
            {
                ClosePdhQuery();
                return false;
            }
        }

        return _pdhQuery != IntPtr.Zero && _pdhCounter != IntPtr.Zero;
    }

    private bool TryReadPdhCounterArray(out uint itemCount)
    {
        uint bufferSize = _pdhBuffer != IntPtr.Zero ? _pdhBufferSize : 0;
        itemCount = 0;
        int status = PdhGetFormattedCounterArrayW(_pdhCounter, PdhFmtDouble, ref bufferSize, ref itemCount, _pdhBuffer);

        for (int attempt = 0; attempt < 2 && status == PdhMoreData; attempt++)
        {
            if (bufferSize == 0)
            {
                return false;
            }

            // Allocate slightly extra headroom so small instance-count growth doesn't reallocate every tick.
            uint nextSize = bufferSize + 8192;
            IntPtr nextBuffer = Marshal.AllocHGlobal((int)nextSize);
            if (_pdhBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_pdhBuffer);
            }
            _pdhBuffer = nextBuffer;
            _pdhBufferSize = nextSize;
            bufferSize = nextSize;
            itemCount = 0;

            status = PdhGetFormattedCounterArrayW(_pdhCounter, PdhFmtDouble, ref bufferSize, ref itemCount, _pdhBuffer);
        }

        return status == 0 && itemCount > 0;
    }

    private List<(string InstanceName, double Value)> ParsePdhItems(uint itemCount)
    {
        int itemSize = Marshal.SizeOf<PdhFmtCounterValueItemW>();
        var parsed = new List<(string InstanceName, double Value)>((int)itemCount);
        for (int i = 0; i < (int)itemCount; i++)
        {
            var item = Marshal.PtrToStructure<PdhFmtCounterValueItemW>(IntPtr.Add(_pdhBuffer, i * itemSize));
            if (item.FmtValue.CStatus is PdhCstatusValidData or PdhCstatusNewData && item.SzName != IntPtr.Zero)
            {
                string? name = Marshal.PtrToStringUni(item.SzName);
                if (!string.IsNullOrEmpty(name))
                {
                    parsed.Add((name, item.FmtValue.DoubleValue));
                }
            }
        }
        return parsed;
    }

    private void ClosePdhQuery()
    {
        if (_pdhQuery != IntPtr.Zero)
        {
            _ = PdhCloseQuery(_pdhQuery);
            _pdhQuery = IntPtr.Zero;
            _pdhCounter = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ClosePdhQuery();
            if (_pdhBuffer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(_pdhBuffer);
                _pdhBuffer = IntPtr.Zero;
                _pdhBufferSize = 0;
            }
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapters1Delegate(IntPtr factory, uint adapter, out IntPtr ppAdapter);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc1Delegate(IntPtr adapter, out DxgiAdapterDesc1 desc);

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DxgiAdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public UIntPtr DedicatedVideoMemory;
        public UIntPtr DedicatedSystemMemory;
        public UIntPtr SharedSystemMemory;
        public Luid AdapterLuid;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValue
    {
        public uint CStatus;
        public double DoubleValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValueItemW
    {
        public IntPtr SzName;
        public PdhFmtCounterValue FmtValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevInfoData
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey
    {
        public Guid FmtId;
        public uint Pid;

        public DevPropKey(Guid fmtId, uint pid)
        {
            FmtId = fmtId;
            Pid = pid;
        }
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr SetupDiGetClassDevsW(
        ref Guid ClassGuid,
        string? Enumerator,
        IntPtr hwndParent,
        uint Flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(
        IntPtr DeviceInfoSet,
        uint MemberIndex,
        ref SpDevInfoData DeviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDeviceRegistryPropertyW(
        IntPtr DeviceInfoSet,
        ref SpDevInfoData DeviceInfoData,
        uint Property,
        out uint PropertyRegDataType,
        byte[] PropertyBuffer,
        uint PropertyBufferSize,
        out uint RequiredSize);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiGetDevicePropertyW(
        IntPtr DeviceInfoSet,
        ref SpDevInfoData DeviceInfoData,
        ref DevPropKey PropertyKey,
        out uint PropertyType,
        byte[] PropertyBuffer,
        uint PropertyBufferSize,
        out uint RequiredSize,
        uint Flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

    [DllImport("dxgi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int PdhOpenQueryW(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

    [DllImport("pdh.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int PdhGetFormattedCounterArrayW(
        IntPtr hCounter,
        uint dwFormat,
        ref uint lpdwBufferSize,
        ref uint lpdwItemCount,
        IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int PdhCloseQuery(IntPtr hQuery);
}
