using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using GpuSSharp.Types;
using Serilog;
using SLimit.Contracts;
using SLimit.Gui.Models;
using SLimit.Gui.Utils;

namespace SLimit.Gui.ViewModels;

public partial class GpuViewModel : ViewModelBase, IDisposable
{
    private readonly IGpu _gpu;
    private CancellationTokenSource? _updateCts;
    
    [ObservableProperty] private GpuMetrics? _latestGpuMetrics;
    [ObservableProperty] private FanCurve? _appliedFanCurve;
    [ObservableProperty] private string _displayName;
    [ObservableProperty] private bool _shortDisplayNameMode;
    [ObservableProperty] private SolidColorBrush _vendorColor;
    
    
    
    public GpuCapabilities Capabilities => _gpu.Capabilities;
    
    private Task? _runningUpdateTask;
    
    public event EventHandler? GpuMetricsUpdatedEvent;
    
    #region Fixed Properties

    public string Name => _gpu.Name;
    public GpuVendor Vendor => _gpu.Vendor;

    public uint DeviceIndex => _gpu.DeviceIndex;
    public string DevicePciAddress => _gpu.DevicePciAddress;
    
    public uint GpuPowerLimitDefaultMilliW => _gpu.PowerLimitDefaultMw;
    public uint GpuPowerLimitMaxMilliW => _gpu.PowerLimitMaxMw;
    public uint GpuPowerLimitMinMilliW => _gpu.PowerLimitMinMw;
    
    public double GpuPowerLimitMinW => GpuPowerLimitMinMilliW / 1000f;
    public double GpuPowerLimitMaxW => GpuPowerLimitMaxMilliW / 1000f;
    public double GpuPowerLimitDefaultW => GpuPowerLimitDefaultMilliW / 1000f;
    
    public uint GpuFansCount => _gpu.FansCount;
    
    public uint GpuTemperatureThresholdShutdown => _gpu.TemperatureThresholdShutdown;
    public uint GpuTemperatureThresholdSlowdown => _gpu.TemperatureThresholdSlowdown;
    public uint GpuTemperatureThresholdThrottle => _gpu.TemperatureThresholdThrottle;
    
    
    
    public uint ClockCoreMaxMhz => _gpu.ClockCoreMaxMhz;
    public uint ClockCoreMinMhz => _gpu.ClockCoreMinMhz;
    public uint ClockMemMaxMhz  => _gpu.ClockMemMaxMhz ;
    public uint ClockMemMinMhz  => _gpu.ClockMemMinMhz ;

    public int VoltageCoreMinOffsetMv => _gpu.VoltageCoreMinOffsetMv;
    public int VoltageCoreMaxOffsetMv => _gpu.VoltageCoreMaxOffsetMv;
    
    //DRIVER

    public string DriverVersion => _gpu.DriverVersion;
    
    
    #endregion
    
    #region Setters

    // private bool SetCoreClockOffset(int clockOffsetMhz) =>
    //     SnvctlCliTool.RunSudoCliCommand($"-c {clockOffsetMhz}", DevicePciAddress) is not null;



    public bool ResetGpuClocks()
    {
        if (Program.DaemonSession is null || Vendor != GpuVendor.Amd)
            return false;
        
        var reply = Program.DaemonSession.Client?.GpuResetClocks(new GpuIdMessage()
        {
            GpuId = DevicePciAddress,
        });
        
        Log.Information("Sent reset gpu request to daemon: GPU: {gpuId}",DevicePciAddress);
        if (reply is not null && reply.StatusCode != 0)
        {
            Log.Error("Error reply from daemon! : {replyMsg}",reply.Message);
            return false;
        }

        return true;
    }
    
    public bool SetPowerLimit(int limitMw)
    {
        if (Program.DaemonSession is null)
            return false;
        
        var reply = Program.DaemonSession.Client?.GpuApplyPowerLimit(new PowerLimitSetRequest()
        {
            GpuId = DevicePciAddress,
            PowerLimitMw = (uint)limitMw
        });
        
        Log.Information("Sent power limit request to daemon: GPU: {gpuId} PL: {powerLimitMw}",DevicePciAddress,limitMw);
        if (reply is not null && reply.StatusCode != 0)
        {
            Log.Error("Error reply from daemon! : {replyMsg}",reply.Message);
            return false;
        }

        return true;
        // SnvctlCliTool.RunSudoCliCommand($"-p {limitMw}", DevicePciAddress) is not null;
    }
    
    public bool SetCoreVoltageOffset(int offsetMv)
    {
        if (Program.DaemonSession is null)
            return false;
        
        // Console.WriteLine("VOFF"+offsetMv);
        
        var reply = Program.DaemonSession.Client?.GpuApplyVoltageOffset(new VoltageOffsetSetRequest()
        {
            GpuId = DevicePciAddress,
            VoltOffsetMv = offsetMv
        });
        
        
        Log.Information("Sent voltage offset request to daemon: GPU: {gpuId} mV: {vOffmV}",DevicePciAddress,offsetMv);
        if (reply is not null && reply.StatusCode != 0)
        {
            Log.Error("Error reply from daemon! : {replyMsg}",reply.Message);
            return false;
        }

        return true;
        // SnvctlCliTool.RunSudoCliCommand($"-p {limitMw}", DevicePciAddress) is not null;
    }

    // Tuner-knob bridge (NVAPI domain via daemon -> ga102_tuner_linux.py).
    // Nullable args => only the knobs the caller sets are applied.
    public bool ApplyTunerKnobs(int? xbarOffsetMhz, double? xbarRatio, int? mclkOffsetMhz,
                                double? thermTargetC, double? nvvddTargetMv, double? msvddTargetMv,
                                bool allowStockOcp, bool allowUndervolt)
    {
        if (Program.DaemonSession is null)
            return false;

        var req = new TunerKnobSetRequest { GpuId = DevicePciAddress };
        if (xbarOffsetMhz.HasValue) req.XbarOffsetMhz = xbarOffsetMhz.Value;
        if (xbarRatio.HasValue)     req.XbarRatio = xbarRatio.Value;
        if (mclkOffsetMhz.HasValue) req.MclkOffsetMhz = mclkOffsetMhz.Value;
        if (thermTargetC.HasValue)  req.ThermTargetC = thermTargetC.Value;
        if (nvvddTargetMv.HasValue) req.NvvddTargetMv = nvvddTargetMv.Value;
        if (msvddTargetMv.HasValue) req.MsvddTargetMv = msvddTargetMv.Value;
        if (allowStockOcp)          req.AllowStockOcp = true;
        if (allowUndervolt)         req.AllowUndervolt = true;

        var reply = Program.DaemonSession.Client?.GpuApplyTunerKnobs(req);

        Log.Information("Sent tuner knob request to daemon: GPU: {gpuId} XBAR:{xbar} ratio:{ratio} MCLK:{mclk} therm:{therm} NVVDD:{nvvdd} MSVDD:{msvdd}",
            DevicePciAddress, xbarOffsetMhz, xbarRatio, mclkOffsetMhz, thermTargetC, nvvddTargetMv, msvddTargetMv);
        if (reply is not null && reply.StatusCode != 0)
        {
            Log.Error("Error reply from daemon (tuner knobs): {replyMsg}", reply.Message);
            return false;
        }

        return reply is not null && reply.StatusCode == 0;
    }

    public string? GetTunerTelemetryJson()
    {
        if (Program.DaemonSession is null)
            return null;

        var reply = Program.DaemonSession.Client?.GpuGetTunerTelemetry(new GpuIdMessage { GpuId = DevicePciAddress });
        if (reply is not null && reply.StatusCode == 0)
            return reply.TelemetryJson;

        Log.Error("Error reply from daemon (tuner telemetry): {replyMsg}", reply?.Message);
        return null;
    }

    // T14: fan speed by mem temp (daemon reads GDDR6X temp via tuner telemetry
    // and maps it through an auto curve: 0% below ramp start -> target% at ramp end).
    public bool ApplyMemTempFan(uint targetSpeedPct, uint rampStartC, uint rampEndC)
    {
        if (Program.DaemonSession?.Client is null)
            return false;

        var reply = Program.DaemonSession.Client.GpuApplyMemTempFan(new MemTempFanSetRequest()
        {
            GpuId = DevicePciAddress,
            TargetSpeedPct = targetSpeedPct,
            RampStartC = rampStartC,
            RampEndC = rampEndC
        });

        Log.Information("Sent mem-temp fan request to daemon: GPU: {gpuId} target:{pct}% ramp:{start}..{end}C",
            DevicePciAddress, targetSpeedPct, rampStartC, rampEndC);
        if (reply is not null && reply.StatusCode != 0)
        {
            Log.Error("Error reply from daemon (mem-temp fan): {replyMsg}", reply.Message);
            return false;
        }

        return reply is not null && reply.StatusCode == 0;
    }

    // T15: explicit temp->fan% curve points (user-friendly mem-temp fan editor).
    // T19: tempSource (0=mem/1=highest/2=core/3=hotspot) + optional tempSource2 => max of both;
    // 3 sources => caller passes tempSource=1 (highest).
    public bool ApplyMemTempFanCurve(IEnumerable<(uint TempC, uint FanPct)> points, int tempSource = 1, int tempSource2 = -1)
    {
        if (Program.DaemonSession?.Client is null)
            return false;

        var req = new MemTempFanSetRequest { GpuId = DevicePciAddress, TempSource = (uint)tempSource };
        if (tempSource2 >= 0) req.TempSource2 = (uint)tempSource2;
        foreach (var (tempC, fanPct) in points)
            req.CurvePoints.Add(new MemTempFanPoint { TempC = tempC, FanPct = fanPct });

        var reply = Program.DaemonSession.Client.GpuApplyMemTempFan(req);

        Log.Information("Sent mem-temp fan curve request to daemon: GPU: {gpuId} points: {n}",
            DevicePciAddress, req.CurvePoints.Count);
        if (reply is not null && reply.StatusCode != 0)
        {
            Log.Error("Error reply from daemon (mem-temp fan curve): {replyMsg}", reply.Message);
            return false;
        }

        return reply is not null && reply.StatusCode == 0;
    }

    // T15: reset the memory (MCLK) offset back to 0 via the tuner knob bridge (NVAPI domain).
    public bool ResetMclkOffset()
    {
        // Only MCLK is set; every other knob stays null so the daemon applies just MCLK=0.
        return ApplyTunerKnobs(null, null, 0, null, null, null, false, false);
    }

    public bool ApplyAutoSpeedToAllFans()
    {
        if (Program.DaemonSession is null)
            return false;
        
        var reply = Program.DaemonSession.Client?.GpuResetFan(new FanResetRequest()
        {
            GpuId = DevicePciAddress,
        });
        
        Log.Information("Sent fan reset request to daemon: GPU: {gpuId}",DevicePciAddress);
        if (reply is not null && reply.StatusCode != 0)
        {
            Log.Error("Error reply from daemon! : {replyMsg}",reply.Message);
            return false;
        }

        return true;
    }
    
    public bool ApplySpeedToAllFans(uint speed) =>
        SnvctlCliTool.RunSudoCliCommand($"-fs {speed}", DevicePciAddress) is not null;

    public bool ApplyCoreClockTune(GpuClockTune tune)
    {
        if (Program.DaemonSession is null)
            return false;
        
        if (IsTuneValid(tune, Capabilities.CoreClockTuningMode))
        {
            var reply = Program.DaemonSession.Client?.GpuApplyCoreTune(new ClockSetRequest()
            {
                GpuId = DevicePciAddress,
                Tune = ToProto(tune)
            });
            
            Log.Information("Sent core tune request to daemon: GPU: {gpuId} Tune: {tuneInfo}",DevicePciAddress,tune);
            if (reply is not null && reply.StatusCode != 0)
            {
                Log.Error("Error reply from daemon! : {replyMsg}",reply.Message);
                return false;
            }

            return true;
        }

        return false;
    }
    
    public bool ApplyMemClockTune(GpuClockTune tune)
    {
        if (Program.DaemonSession is null)
            return false;
        
        if (IsTuneValid(tune, Capabilities.MemoryClockTuningMode))
        {
            var reply = Program.DaemonSession.Client?.GpuApplyMemoryTune(new ClockSetRequest()
            {
                GpuId = DevicePciAddress,
                Tune = ToProto(tune)
            });
            
            Log.Information("Sent memory tune request to daemon: GPU: {gpuId} Tune: {tuneInfo}",DevicePciAddress,tune);
            if (reply is not null && reply.StatusCode != 0)
            {
                Log.Error("Error reply from daemon! : {replyMsg}",reply.Message);
                return false;
            }

            return true;
        }

        return false;
    }
    
    private static bool IsTuneValid(
        GpuClockTune tune,
        GpuClockTuningMode supportedMode)
    {
        ArgumentNullException.ThrowIfNull(tune);

        var requestedMode = tune switch
        {
            GpuClockTune.Offset    => GpuClockTuningMode.Offset,
            GpuClockTune.Overdrive => GpuClockTuningMode.Overdrive,
            GpuClockTune.ClockRange => GpuClockTuningMode.ClockRange,

            _ => throw new NotSupportedException(
                $"Tipo di tuning sconosciuto: {tune.GetType().Name}")
        };

        if (requestedMode != supportedMode)
            return false;
        return true;
    }


    public void ApplyFanCurve(FanCurve fanCurve)
    {
        if (Program.DaemonSession?.Client is null)
            return;
        
        var reply = Program.DaemonSession.Client.GpuApplyFanCurve(new FancurveSetRequest()
        {
            GpuId = DevicePciAddress,
            CurveJson = fanCurve.ToJson()
        });
        
        Log.Information("Sent fan curve apply request to daemon: GPU: {gpuId}",DevicePciAddress);
        if (reply is not null && reply.StatusCode != 0)
            Log.Error("Error reply from daemon! : {replyMsg}",reply.Message);
            
        

        
        
    }
    
    #endregion
    

    public GpuViewModel(IGpu nvmlGpu)
    {
        _gpu = nvmlGpu;
        _displayName = nvmlGpu.Name;
        switch (Vendor)
        {
            case GpuVendor.Nvidia:
                _vendorColor = SolidColorBrush.Parse("Green");
                break;
            case GpuVendor.Amd:
                _vendorColor = SolidColorBrush.Parse("DarkRed");
                break;
            case GpuVendor.Intel:
                _vendorColor = SolidColorBrush.Parse("DarkBlue");
                break;
            
            default:
                _vendorColor = SolidColorBrush.Parse("White");
                break;
        }
    }

    public void SetShortDisplayNameMode()
    {
        DisplayName = GetShortName();
        ShortDisplayNameMode = true;
    }
    
    public void SetLongDisplayNameMode()
    {
        ShortDisplayNameMode = false;
        DisplayName = Name;
    }

    private string GetShortName()
    {
        switch (Vendor)
        {
            case GpuVendor.Nvidia:
                return Name.Replace("NVIDIA",String.Empty).Replace("GeForce",String.Empty).Replace("RTX",String.Empty).Replace("GTX",String.Empty).Trim();
            
            case GpuVendor.Amd:
                break;
            
            case GpuVendor.Intel:
                break;
        }

        return Name;
    }
    
    
    public void StartUpdating()
    {
        _updateCts = new CancellationTokenSource();
        
        _runningUpdateTask = Task.Run(async () => await UpdateLoopAsync(_updateCts.Token));
    }

    public void StopUpdating()
    {
        _updateCts?.Cancel();
        Log.Information("Stopped update thread for GPU: {gpuName}",Name);
        
    }

    private async Task UpdateLoopAsync(CancellationToken cancellationToken)
    {
        Log.Information("Starting update thread for GPU: {gpuName}, poll delay: {pollDelay}s",Name,Program.LoadedSettings.SelectedUpdateTimeoutSeconds);
        using var timer = new PeriodicTimer(
            TimeSpan.FromSeconds(Program.LoadedSettings.SelectedUpdateTimeoutSeconds));
        
        

        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            var metrics = await Task.Run(() => _gpu.GetMetrics(), cancellationToken);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                LatestGpuMetrics = metrics;
                GpuMetricsUpdatedEvent?.Invoke(this,new GpuMetricsUpdatedEventArgs(LatestGpuMetrics));
            }); 
        }
    }

    private static ClockTuneMessage ToProto(GpuClockTune tune) =>
        tune switch
        {
            GpuClockTune.Offset x => new ClockTuneMessage
            {
                Offset = new OffsetTune
                {
                    OffsetMhz = x.OffsetMhz,
                    PState = (int)x.PState
                }
            },

            GpuClockTune.Overdrive x => new ClockTuneMessage
            {
                Overdrive = new OverdriveTune
                {
                    Percent = x.Percent
                }
            },

            GpuClockTune.ClockRange x => new ClockTuneMessage
            {
                ClockRange = new ClockRangeTune
                {
                    MinMhz = x.MinMhz,
                    MaxMhz = x.MaxMhz
                }
            },

            _ => throw new ArgumentException(
                "Unknown tuning type", nameof(tune))
        };
    

    public void Dispose()
    {
        _updateCts?.Dispose();
        _runningUpdateTask?.Dispose();
        GC.SuppressFinalize(this);
    }
}

public class GpuMetricsUpdatedEventArgs(GpuMetrics metrics) : EventArgs
{
    public GpuMetrics NewMetrics { get; private set; } = metrics;
}