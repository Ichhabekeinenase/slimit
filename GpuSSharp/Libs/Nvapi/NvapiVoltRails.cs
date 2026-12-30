using System.Runtime.InteropServices;

namespace GpuSSharp.Libs.Nvapi;

/// <summary>
/// NVAPI voltage-rail control (VoltVoltRails*) for the NVVDD/MSVDD rails on GA102+
/// NVIDIA GPUs. Mirrors the buffer protocol of tuner-port/ga102_tuner_linux.py
/// (NVAPI/LACT query-interface IDs and RM control IDs).
///
/// Linux only: libnvidia-api.so.1. Reads work as a normal user; writes require
/// root (slimitd runs as root). NVVDD offsets are snapped to the 6.25 mV PWM step
/// and clamped to [stock 1081.25 mV, 1125 mV]; targets above 1100 mV need the
/// Stage-2 VIX OCP and are refused unless allowStockOcp is set. MSVDD stays stock.
/// </summary>
public static class NvapiVoltRails
{
    // ---- NVAPI query-interface function IDs (LACT-compatible fallbacks) ----
    const uint NVAPI_INITIALIZE             = 0x0150E828;
    const uint NVAPI_ENUM_PHYSICAL_GPUS     = 0xE5AC921F;
    const uint NVAPI_VOLT_RAILS_GET_STATUS  = 0x5D0634EE; // RM control 0x00021620
    const uint LACT_VOLT_RAILS_GET_STATUS   = 0x465F9BCF;
    const uint NVAPI_VOLT_RAILS_GET_CONTROL = 0xA3070DB0; // RM control 0x00010AC8
    const uint LACT_VOLT_RAILS_GET_CONTROL  = 0x9DF23CA1;
    const uint NVAPI_VOLT_RAILS_SET_CONTROL = 0x87C55C8A; // RM control 0x2080F214
    const uint LACT_VOLT_RAILS_SET_CONTROL  = 0xB9306D9B;

    // ---- RM control IDs + version written into the buffer header ----
    const uint RM_VOLT_CONTROL_GET = 0x00010AC8;
    const uint RM_VOLT_STATUS_GET  = 0x00021620;
    const uint BUF_VERSION = 0x3;

    // ---- GA102 rail layout offsets inside the control buffer ----
    const int PCT_OFF         = 8;
    const int RAIL0_ID_OFF    = 0x48;        // NVVDD rail id (expected 1)
    const int RAIL0_DELTA_OFF = 0x4C;        // 6 x int32 uV deltas (rel, alt, ov, 0, 0, 0)
    const int RAIL1_ID_OFF    = 0x48 + 0x54; // MSVDD rail id (expected 3)
    const int RAIL1_DELTA_OFF = 0x4C + 0x54;

    // ---- Status buffer layout: 9 x uint32 per rail ----
    const int STATUS_RAIL_OFF    = 0xA0;
    const int STATUS_RAIL_STRIDE = 0xAC;

    // ---- Voltage constants (uV) — mirror tuner-port/ga102_tuner_linux.py ----
    public const int STOCK_REL_UV = 1081250; // stock NVVDD relative voltage
    public const int STOCK_ALT_UV = 1100000; // stock alternate voltage
    public const int STOCK_OV_UV  = 1100000; // stock overvoltage
    public const int PWM_STEP_UV  = 6250;    // PWM/DVFS step
    public const int NVVDD_MAX_UV = 1125000; // hard rail ceiling
    public const int BUF_SIZE     = 0x20000; // 128 KiB safe allocation

    /// <summary>Stock NVVDD target in mV (relative rail).</summary>
    public const double StockRelMv = 1081.25;

    /// <summary>
    /// Max NVVDD offset in mV reachable without the Stage-2 VIX OCP:
    /// 18 mV snaps (round to 6.25 uV steps) to 18.75 mV -> 1100.0 mV rail target.
    /// </summary>
    public const int NvvddMaxOffsetMvNoOcp = 18;

    // ---- Delegates ----
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate IntPtr FnQueryInterface(uint id);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int FnInit();
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int FnEnumGpus(IntPtr gpusBuf, ref uint count);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int FnVolt(IntPtr gpu, IntPtr buf);

    static IntPtr _lib = IntPtr.Zero;
    static bool _initialized;
    static bool _available;
    static FnInit? _fnInit;
    static FnEnumGpus? _fnEnum;
    static FnVolt? _fnVstat;
    static FnVolt? _fnVctlGet;
    static FnVolt? _fnVctlSet;
    static readonly IntPtr[] _gpuHandles = new IntPtr[64];
    static uint _gpuCount;
    static readonly object InitLock = new();

    /// <summary>True when libnvidia-api.so.1 and the volt-rail control functions resolved.</summary>
    public static bool IsAvailable
    {
        get { EnsureInit(); return _available; }
    }

    /// <summary>Number of physical GPUs enumerated by NVAPI (0 when unavailable).</summary>
    public static uint GpuCount
    {
        get { EnsureInit(); return _gpuCount; }
    }

    /// <summary>NVAPI handle for the physical GPU at deviceIndex (IntPtr.Zero when out of range).</summary>
    public static IntPtr GetGpuHandle(uint deviceIndex)
    {
        EnsureInit();
        return deviceIndex < _gpuCount ? _gpuHandles[deviceIndex] : IntPtr.Zero;
    }

    static bool TryLoadLib()
    {
        if (NativeLibrary.TryLoad("libnvidia-api.so.1", out _lib)) return true;
        return NativeLibrary.TryLoad("/usr/lib/x86_64-linux-gnu/libnvidia-api.so.1", out _lib);
    }

    static IntPtr Export(string name) => NativeLibrary.GetExport(_lib, name);

    static IntPtr Resolve(FnQueryInterface qi, params uint[] ids)
    {
        foreach (var id in ids)
        {
            var p = qi(id);
            if (p != IntPtr.Zero) return p;
        }
        return IntPtr.Zero;
    }

    static void EnsureInit()
    {
        if (_initialized) return;
        lock (InitLock)
        {
            if (_initialized) return;
            _initialized = true;
            try
            {
                if (!TryLoadLib()) return;

                var qi = (FnQueryInterface)Marshal.GetDelegateForFunctionPointer(
                    Export("nvapi_QueryInterface"), typeof(FnQueryInterface));

                IntPtr pInit  = Resolve(qi, NVAPI_INITIALIZE);
                IntPtr pEnum  = Resolve(qi, NVAPI_ENUM_PHYSICAL_GPUS);
                IntPtr pStat  = Resolve(qi, NVAPI_VOLT_RAILS_GET_STATUS, LACT_VOLT_RAILS_GET_STATUS);
                IntPtr pGet   = Resolve(qi, NVAPI_VOLT_RAILS_GET_CONTROL, LACT_VOLT_RAILS_GET_CONTROL);
                IntPtr pSet   = Resolve(qi, NVAPI_VOLT_RAILS_SET_CONTROL, LACT_VOLT_RAILS_SET_CONTROL);

                if (pInit == IntPtr.Zero || pEnum == IntPtr.Zero ||
                    pStat == IntPtr.Zero || pGet == IntPtr.Zero || pSet == IntPtr.Zero)
                    return;

                _fnInit    = Marshal.GetDelegateForFunctionPointer<FnInit>(pInit);
                _fnEnum    = Marshal.GetDelegateForFunctionPointer<FnEnumGpus>(pEnum);
                _fnVstat   = Marshal.GetDelegateForFunctionPointer<FnVolt>(pStat);
                _fnVctlGet = Marshal.GetDelegateForFunctionPointer<FnVolt>(pGet);
                _fnVctlSet = Marshal.GetDelegateForFunctionPointer<FnVolt>(pSet);

                if (_fnInit() != 0) return;

                var buf = Marshal.AllocHGlobal(64 * IntPtr.Size);
                try
                {
                    uint count = 64;
                    int rc = _fnEnum(buf, ref count);
                    if (rc != 0 || count == 0) return;
                    _gpuCount = count;
                    for (uint i = 0; i < count && i < 64; i++)
                        _gpuHandles[i] = Marshal.ReadIntPtr(buf, (int)i * IntPtr.Size);
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }

                _available = _gpuCount > 0;
            }
            catch
            {
                _available = false;
            }
        }
    }

    static void WriteHeader(byte[] buf, uint ctrlId)
    {
        BitConverter.TryWriteBytes(buf.AsSpan(0, 4), ctrlId);
        BitConverter.TryWriteBytes(buf.AsSpan(4, 4), BUF_VERSION);
    }

    static int CallVolt(FnVolt fn, IntPtr gpu, byte[] buf)
    {
        var h = GCHandle.Alloc(buf, GCHandleType.Pinned);
        try { return fn(gpu, h.AddrOfPinnedObject()); }
        finally { h.Free(); }
    }

    static void WriteRailDeltas(byte[] buf, int off, int relUv, int altUv, int ovUv)
    {
        BitConverter.TryWriteBytes(buf.AsSpan(off, 4), relUv);
        BitConverter.TryWriteBytes(buf.AsSpan(off + 4, 4), altUv);
        BitConverter.TryWriteBytes(buf.AsSpan(off + 8, 4), ovUv);
        BitConverter.TryWriteBytes(buf.AsSpan(off + 12, 4), 0);
        BitConverter.TryWriteBytes(buf.AsSpan(off + 16, 4), 0);
        BitConverter.TryWriteBytes(buf.AsSpan(off + 20, 4), 0);
    }

    /// <summary>
    /// Reads one rail's status words (9 x uint32 at 0xA0 + railIdx*0xAC).
    /// Values are uV; returned in mV. w[1]=curr, w[2]=rel, w[3]=alt, w[4]=ov, w[5]=max.
    /// </summary>
    public static (double currMv, double relMv, double maxMv) ReadRailStatus(byte[] statBuf, int railIdx)
    {
        int off = STATUS_RAIL_OFF + railIdx * STATUS_RAIL_STRIDE;
        double curr = BitConverter.ToUInt32(statBuf, off + 4)  / 1000.0;
        double rel  = BitConverter.ToUInt32(statBuf, off + 8)  / 1000.0;
        double max  = BitConverter.ToUInt32(statBuf, off + 20) / 1000.0;
        return (curr, rel, max);
    }

    /// <summary>
    /// Sets the NVVDD rail target to targetMv (absolute mV). Snaps to the PWM step,
    /// clamps to [stock, 1125 mV], refuses &gt;1100 mV without allowStockOcp (Stage-2 OCP).
    /// MSVDD is forced strictly stock. Verified by readback.
    /// </summary>
    public static (bool ok, string msg) SetNvvddTargetMv(IntPtr gpu, byte[] ctlBuf, byte[] statBuf,
        double targetMv, bool allowStockOcp = false)
    {
        int targetUv = (int)Math.Round(targetMv * 1000.0 / PWM_STEP_UV) * PWM_STEP_UV;
        targetUv = Math.Max(STOCK_REL_UV, Math.Min(NVVDD_MAX_UV, targetUv));

        if (targetUv > STOCK_ALT_UV && !allowStockOcp)
            return (false, $"NVVDD target {targetUv / 1000.0} mV exceeds {STOCK_ALT_UV / 1000.0} mV (needs Stage-2 OCP)");

        int relUv = Math.Max(0, targetUv - STOCK_REL_UV);
        int altUv = Math.Max(0, targetUv - STOCK_ALT_UV);
        int ovUv  = Math.Max(0, targetUv - STOCK_OV_UV);

        WriteHeader(ctlBuf, RM_VOLT_CONTROL_GET);
        int rc = CallVolt(_fnVctlGet!, gpu, ctlBuf);
        if (rc != 0) return (false, $"VoltVoltRailsGetControl failed rc={rc}");

        uint r0 = BitConverter.ToUInt32(ctlBuf, RAIL0_ID_OFF);
        uint r1 = BitConverter.ToUInt32(ctlBuf, RAIL1_ID_OFF);
        if (r0 != 1 || r1 != 3)
            return (false, $"Unexpected GA102 volt-rail layout (rail0={r0}, rail1={r1}; expected 1 and 3)");

        ctlBuf[PCT_OFF] = 0;
        BitConverter.TryWriteBytes(ctlBuf.AsSpan(RAIL0_ID_OFF, 4), 1u);   // Rail 0 = NVVDD
        WriteRailDeltas(ctlBuf, RAIL0_DELTA_OFF, relUv, altUv, ovUv);
        BitConverter.TryWriteBytes(ctlBuf.AsSpan(RAIL1_ID_OFF, 4), 3u);   // Rail 1 = MSVDD strictly stock
        WriteRailDeltas(ctlBuf, RAIL1_DELTA_OFF, 0, 0, 0);

        rc = CallVolt(_fnVctlSet!, gpu, ctlBuf);
        if (rc != 0) return (false, $"VoltVoltRailsSetControl({targetMv} mV) failed rc={rc}");

        WriteHeader(statBuf, RM_VOLT_STATUS_GET);
        rc = CallVolt(_fnVstat!, gpu, statBuf);
        if (rc != 0) return (false, $"VoltVoltRailsGetStatus failed rc={rc}");

        var nvvdd = ReadRailStatus(statBuf, 0);
        var msvdd = ReadRailStatus(statBuf, 1);

        if (Math.Abs(nvvdd.maxMv - targetUv / 1000.0) > 0.05)
            return (false, $"NVVDD readback mismatch: expected {targetUv / 1000.0} mV, got {nvvdd.maxMv} mV");
        if (Math.Abs(msvdd.relMv - StockRelMv) > 0.05)
            return (false, $"MSVDD changed unexpectedly: rel {msvdd.relMv} mV (expected {StockRelMv})");

        return (true, $"NVVDD set to {nvvdd.maxMv} mV");
    }

    /// <summary>
    /// Reads the currently applied NVVDD relative delta (uV) from the control buffer.
    /// Returns 0 on failure. Used to report AppliedCoreVoltageOffsetMv.
    /// </summary>
    public static int ReadAppliedNvvddDeltaUv(IntPtr gpu, byte[] ctlBuf)
    {
        try
        {
            WriteHeader(ctlBuf, RM_VOLT_CONTROL_GET);
            int rc = CallVolt(_fnVctlGet!, gpu, ctlBuf);
            if (rc != 0) return 0;
            return BitConverter.ToInt32(ctlBuf, RAIL0_DELTA_OFF);
        }
        catch
        {
            return 0;
        }
    }
}
