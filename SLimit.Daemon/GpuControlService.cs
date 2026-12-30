using System.Diagnostics;
using System.Globalization;
using GpuSSharp.Libs.AmdSmi;
using GpuSSharp.Types;
using Grpc.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using GpuSSharp.Libs.Nvml;
using Serilog;
using SLimit.Contracts;
using SLimit.Daemon.Types;
using SLimit.Daemon.Types.Converters;
using FanCurve = GpuSSharp.Libs.Nvml.FanCurve;

namespace SLimit.Daemon;

public class GpuControlService : GpuControl.GpuControlBase
{
    public override Task<DaemonStatusReply> GpuApplyFanCurve(
        FancurveSetRequest request,
        ServerCallContext context)
    {
        Log.Information("Received Fan Curve Apply Request for GPU: {gpuId}", request.GpuId);
        
        var gpu = Program.GpuService?.GetGpuByPcieId(request.GpuId);

        if (gpu is null)
        {
            Log.Error("Could not find GPU with ID {gpuId}", request.GpuId);
            return Task.FromResult(new DaemonStatusReply
            {
                StatusCode = 1,
                Message = $"Requested GPU ID {request.GpuId} does not exist."
            });
        }

        var fanCurve = JsonConvert.DeserializeObject<FanCurve>(request.CurveJson,
            new JsonSerializerSettings() { Converters = [new GpuClockTuneConverter()] });

        if (fanCurve is null)
        {
            Log.Error("Error while reading requested fan curve on GPU ID {gpuId}", request.GpuId);
            return Task.FromResult(new DaemonStatusReply
            {
                StatusCode = 2,
                Message = $"Error while reading requested fan curve."
            });
        }

        var success = FanCurves.StartNewFanThread(500, gpu, fanCurve);
        
        
        return Task.FromResult(new DaemonStatusReply
        {
            StatusCode = success ? 0 : 2,
            Message = success ? $"Fan curve successfully set" : "Error while applying fan curve"
        });
    }
    
    public override Task<DaemonStatusReply> GpuResetClocks(
        GpuIdMessage request,
        ServerCallContext context)
    {
        Log.Information("Received GPU Clocks Reset Request for GPU: {gpuId}", request.GpuId);
        
        var gpu = Program.GpuService?.GetGpuByPcieId(request.GpuId);

        if (gpu is null)
        {
            Log.Error("Could not find GPU with ID {gpuId}", request.GpuId);
            return Task.FromResult(new DaemonStatusReply
            {
                StatusCode = 1,
                Message = $"Requested GPU ID {request.GpuId} does not exist."
            });
        }

        var success = false;
        var message = "Error while resetting GPU clocks.";
        
        
        if (gpu is AmdSmiGpu amdGpu)
        {
            success = amdGpu.ResetGpuPerformanceLevel();
            if (success)
                message = "GPU clocks successfully reset";
        }
        else
        {
            message = "Only AMD GPUs support this action.";
        }
        
        if (!success)
            Log.Error("Error while applying power limit");
            
        
        return Task.FromResult(new DaemonStatusReply
        {
            
            StatusCode = success ? 0 : 2,
            Message = message
        });
    }
    
    
    public override Task<DaemonStatusReply> GpuApplyPowerLimit(
        PowerLimitSetRequest request,
        ServerCallContext context)
    {
        Log.Information("Received Power Limit Set Request for GPU: {gpuId} PL: {powerLimitMw} mW", request.GpuId, request.PowerLimitMw);
        
        var gpu = Program.GpuService?.GetGpuByPcieId(request.GpuId);

        if (gpu is null)
        {
            Log.Error("Could not find GPU with ID {gpuId}", request.GpuId);
            return Task.FromResult(new DaemonStatusReply
            {
                StatusCode = 1,
                Message = $"Requested GPU ID {request.GpuId} does not exist."
            });
        }
        
        var success = gpu.SetGpuPowerLimit(request.PowerLimitMw);
        
        if (!success)
            Log.Error("Error while applying power limit");
            
        
        return Task.FromResult(new DaemonStatusReply
        {
            
            StatusCode = success ? 0 : 2,
            Message = success ? $"Power limit successfully set" : "Error while applying power limit"
        });
    }

    public override Task<StartupProfileStatusReply> SystemGetStartupProfileInfo(GpuIdMessage request,
        ServerCallContext context)
    {
        Log.Information("Received Get Startup Profile Info Request for GPU: {gpuId}", request.GpuId);

        var profile = StartupProfiles.GetStartupProfileById(request.GpuId);

        if (profile is null)
        {
            Log.Error("Could not find startup profile with GPU ID {gpuId}", request.GpuId);
            return Task.FromResult(new StartupProfileStatusReply
            {
                Status = new DaemonStatusReply() {StatusCode = 1, Message = "Startup profile not found"},
                Exists = false,
                GpuId = "",
                ProfileName = ""
            });
        }
        
        Log.Information("Found startup profile with GPU ID {gpuId}", request.GpuId);
        return Task.FromResult(new StartupProfileStatusReply
        {
            Status = new DaemonStatusReply() {StatusCode = 0, Message = "Startup profile found"},
            Exists = true,
            GpuId = request.GpuId,
            ProfileName = profile.Name
        });
    }
    
    public override Task<DaemonStatusReply> SystemDeleteStartupProfile(GpuIdMessage request, ServerCallContext context)
    {
        Log.Information("Received Remove Startup Profile Request for GPU: {gpuId}", request.GpuId);
        
        StartupProfiles.DeleteStartupProfile(request.GpuId);
        
        return Task.FromResult(new DaemonStatusReply
        {
            
            StatusCode = 0,
            Message = "Startup profile successfully removed"
        });
    }

    public override Task<DaemonStatusReply> SystemSaveStartupProfile(StartupProfileSaveMessage request, ServerCallContext context)
    {
        Log.Information("Received Save Startup Profile Request for GPU: {gpuId}", request.GpuId);
        
        var gpu = Program.GpuService?.GetGpuByPcieId(request.GpuId);

        if (gpu is null)
        {
            Log.Error("Could not find GPU with ID {gpuId}", request.GpuId);
            return Task.FromResult(new DaemonStatusReply
            {
                StatusCode = 1,
                Message = $"Requested GPU ID {request.GpuId} does not exist."
            });
        }
        
        
        

        
        if (string.IsNullOrEmpty(request.ProfileJson))
        {
            Log.Error("Invalid json profile in startup profile save request for GPU {gpuId}", request.GpuId);
        
            return Task.FromResult(new DaemonStatusReply
            {
                StatusCode = 2,
                Message = $"Invalid request profile json."
            });
        }
        
        
        
        
        
        var success = StartupProfiles.SaveStartupProfile(gpu.DevicePciAddress,request.ProfileJson,request.CurveJson == "" ? null : request.CurveJson, out var profileOverwritten );
            
        
        return Task.FromResult(new DaemonStatusReply
        {
            
            StatusCode = success ? 0 : 2,
            Message = success ? (profileOverwritten ? "Startup profile already exists, profile was updated." : $"Startup profile successfully saved") : "Error while saving startup profile"
        });
    }
    
    public override Task<DaemonStatusReply> GpuApplyVoltageOffset(
        VoltageOffsetSetRequest request,
        ServerCallContext context)
    {
        Log.Information("Received Voltage Offset Set Request for GPU: {gpuId} Voff: {powerLimitMw} mV", request.GpuId, request.VoltOffsetMv);
        
        var gpu = Program.GpuService?.GetGpuByPcieId(request.GpuId);

        if (gpu is null)
        {
            Log.Error("Could not find GPU with ID {gpuId}", request.GpuId);
            return Task.FromResult(new DaemonStatusReply
            {
                StatusCode = 1,
                Message = $"Requested GPU ID {request.GpuId} does not exist."
            });
        }
        
        var success = gpu.SetCoreVoltageOffset(request.VoltOffsetMv);
        
        return Task.FromResult(new DaemonStatusReply
        {
            StatusCode = success ? 0 : 2,
            Message = success ? $"Voltage offset successfully set" : "Error while applying voltage offset"
        });
    }
    
    public override Task<DaemonStatusReply> GpuApplyCoreTune(
        ClockSetRequest request,
        ServerCallContext context)
    {
        
        GpuClockTune tune = ToDomain(request.Tune);
        Log.Information("Received Core Tune Apply Request for GPU: {gpuId} \nTune: {tuneInfo}", request.GpuId, tune);

        var gpu = Program.GpuService?.GetGpuByPcieId(request.GpuId);

        if (gpu is null)
        {
            Log.Error("Could not find GPU with ID {gpuId}", request.GpuId);
            return Task.FromResult(new DaemonStatusReply
            {
                StatusCode = 1,
                Message = $"Requested GPU ID {request.GpuId} does not exist."
            });
        }
        
        var success = gpu.SetCoreTuning(tune);

        return Task.FromResult(new DaemonStatusReply
        {
            StatusCode = success ? 0 : 2,
            Message = success ? $"Core tuning successfully set" : "Error while applying core tuning"
        });
    }
    
    public override Task<DaemonStatusReply> GpuApplyMemoryTune(
        ClockSetRequest request,
        ServerCallContext context)
    {
        
        GpuClockTune tune = ToDomain(request.Tune);
        Log.Information("Received Memory Tune Apply Request for GPU: {gpuId} \nTune: {tuneInfo}", request.GpuId, tune);

        var gpu = Program.GpuService?.GetGpuByPcieId(request.GpuId);

        if (gpu is null)
        {
            Log.Error("Could not find GPU with ID {gpuId}", request.GpuId);
            return Task.FromResult(new DaemonStatusReply
            {
                StatusCode = 1,
                Message = $"Requested GPU ID {request.GpuId} does not exist."
            });
        }
        
        var success = gpu.SetMemTuning(tune);

        return Task.FromResult(new DaemonStatusReply
        {
            StatusCode = success ? 0 : 2,
            Message = success ? $"Memory tuning successfully set" : "Memory while applying core tuning"
        });
    }
    
    
    private static GpuClockTune ToDomain(ClockTuneMessage? message)
    {
        if (message is null)
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "Missing tune message."));
        }

        return message.ValueCase switch
        {
            ClockTuneMessage.ValueOneofCase.Offset =>
                new GpuClockTune.Offset(
                    message.Offset.OffsetMhz,
                    (GpuPState)message.Offset.PState),

            ClockTuneMessage.ValueOneofCase.Overdrive =>
                new GpuClockTune.Overdrive(
                    message.Overdrive.Percent),

            ClockTuneMessage.ValueOneofCase.ClockRange =>
                new GpuClockTune.ClockRange(
                    message.ClockRange.MinMhz,
                    message.ClockRange.MaxMhz),

            _ => throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "Unknown tune message type."))
        };
    }

    // ---------------------------------------------------------------------
    // Tuner-knob bridge (NVAPI domain): subprocess to ga102_tuner_linux.py.
    // The daemon runs as root, so the tuner NVAPI setters need no pkexec here.
    // ---------------------------------------------------------------------
    // Resolved at startup: SLIMIT_TUNER_SCRIPT override first, then standard
    // install locations, then the in-repo development checkout. No hardcoded
    // user paths (portable repo / fresh-clone install).
    private static string ResolveTunerScriptPath()
    {
        var fromEnv = Environment.GetEnvironmentVariable("SLIMIT_TUNER_SCRIPT");
        if (!string.IsNullOrWhiteSpace(fromEnv) && File.Exists(fromEnv))
            return fromEnv;
        string[] candidates =
        {
            "/usr/local/lib/nv-tdp-unlocker/tuner-port/ga102_tuner_linux.py",
            Path.Combine(Environment.GetEnvironmentVariable("HOME") ?? string.Empty,
                         "nv-tdp-unlocker-linux", "tuner-port", "ga102_tuner_linux.py"),
        };
        foreach (var candidate in candidates)
            if (File.Exists(candidate))
                return candidate;
        return candidates[0];
    }
    private static readonly string TunerScriptPath = ResolveTunerScriptPath();
    internal static readonly string TunerScriptPathForFan = TunerScriptPath;
    private static readonly object TunerTelemetryLock = new();
    private static string? _cachedTelemetryJson;
    private static DateTime _cachedTelemetryAt = DateTime.MinValue;
    private static readonly TimeSpan TelemetryCacheTtl = TimeSpan.FromSeconds(1.0);

    internal static (int ExitCode, string Stdout, string Stderr) RunTuner(params string[] extraArgs)
    {
        var psi = new ProcessStartInfo("python3")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add(TunerScriptPath);
        foreach (var a in extraArgs) psi.ArgumentList.Add(a);
        using var proc = Process.Start(psi)!;
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        return (proc.ExitCode, stdout, stderr);
    }

    // T14: GDDR6X/memory temperature (C) from tuner telemetry (NVAPI domain). null on failure.
    internal static double? TryGetMemTempC()
    {
        var (exitCode, stdout, stderr) = RunTuner("--status", "--json");
        if (exitCode != 0 || string.IsNullOrWhiteSpace(stdout)) return null;
        try
        {
            var d = JObject.Parse(stdout);
            return (double?)d["telemetry"]?["gddr6x_c"];
        }
        catch
        {
            return null;
        }
    }

    // T18: hotspot temperature (C) from tuner telemetry. null on failure.
    internal static double? TryGetHotspotTempC()
    {
        var (exitCode, stdout, stderr) = RunTuner("--status", "--json");
        if (exitCode != 0 || string.IsNullOrWhiteSpace(stdout)) return null;
        try
        {
            var d = JObject.Parse(stdout);
            return (double?)d["telemetry"]?["hotspot_c"];
        }
        catch
        {
            return null;
        }
    }

    public override Task<DaemonStatusReply> GpuApplyTunerKnobs(
        TunerKnobSetRequest request,
        ServerCallContext context)
    {
        var args = new List<string> { "--no-watchdog" };
        if (request.HasXbarOffsetMhz) args.AddRange(new[] { "--xbar", request.XbarOffsetMhz.ToString(CultureInfo.InvariantCulture) });
        if (request.HasXbarRatio)     args.AddRange(new[] { "--xbar-ratio", request.XbarRatio.ToString("R", CultureInfo.InvariantCulture) });
        if (request.HasMclkOffsetMhz) args.AddRange(new[] { "--mclk", request.MclkOffsetMhz.ToString(CultureInfo.InvariantCulture) });
        if (request.HasThermTargetC)  args.AddRange(new[] { "--therm", request.ThermTargetC.ToString("R", CultureInfo.InvariantCulture) });
        if (request.HasNvvddTargetMv) args.AddRange(new[] { "--nvdd-mv", request.NvvddTargetMv.ToString("R", CultureInfo.InvariantCulture) });
        if (request.HasMsvddTargetMv) args.AddRange(new[] { "--msdd-mv", request.MsvddTargetMv.ToString("R", CultureInfo.InvariantCulture) });
        if (request.HasAllowStockOcp && request.AllowStockOcp) args.Add("--allow-stock-ocp");
        if (request.HasAllowUndervolt && request.AllowUndervolt) args.Add("--allow-undervolt");

        Log.Information("Received Tuner Knob Apply Request for GPU: {gpuId} args: {args}", request.GpuId, string.Join(" ", args));

        var (exitCode, stdout, stderr) = RunTuner(args.ToArray());
        bool ok = exitCode == 0;
        if (!ok) Log.Error("Tuner knob apply failed (rc={rc}): {err}", exitCode, stderr);

        lock (TunerTelemetryLock) { _cachedTelemetryJson = null; }

        return Task.FromResult(new DaemonStatusReply
        {
            StatusCode = ok ? 0 : 2,
            Message = ok ? "Tuner knobs successfully applied" : $"Tuner apply failed (rc={exitCode}): {stderr.Trim()}"
        });
    }

    public override Task<TunerTelemetryReply> GpuGetTunerTelemetry(
        GpuIdMessage request,
        ServerCallContext context)
    {
        lock (TunerTelemetryLock)
        {
            if (_cachedTelemetryJson != null && DateTime.UtcNow - _cachedTelemetryAt < TelemetryCacheTtl)
            {
                return Task.FromResult(new TunerTelemetryReply
                {
                    StatusCode = 0,
                    Message = "cached",
                    TelemetryJson = _cachedTelemetryJson
                });
            }
        }

        var (exitCode, stdout, stderr) = RunTuner("--status", "--json");
        if (exitCode == 0 && !string.IsNullOrWhiteSpace(stdout))
        {
            lock (TunerTelemetryLock) { _cachedTelemetryJson = stdout; _cachedTelemetryAt = DateTime.UtcNow; }
            return Task.FromResult(new TunerTelemetryReply
            {
                StatusCode = 0,
                Message = "ok",
                TelemetryJson = stdout
            });
        }

        return Task.FromResult(new TunerTelemetryReply
        {
            StatusCode = 2,
            Message = $"Tuner telemetry failed (rc={exitCode}): {stderr.Trim()}",
            TelemetryJson = ""
        });
    }

    // T14: fan speed controlled by GDDR6X/memory temperature. The daemon fan thread
    // reads the mem temp from tuner telemetry (TryGetMemTempC) each tick and maps it
    // through an auto curve: 0% below ramp_start_c, linear ramp to target_speed_pct at
    // ramp_end_c, held above ramp_end_c.
    public override Task<DaemonStatusReply> GpuApplyMemTempFan(
        MemTempFanSetRequest request,
        ServerCallContext context)
    {
        Log.Information("Received Mem-Temp Fan Apply Request for GPU: {gpuId} target: {pct}% ramp: {start}..{end} C points: {n}",
            request.GpuId, request.TargetSpeedPct, request.RampStartC, request.RampEndC, request.CurvePoints.Count);

        var gpu = Program.GpuService?.GetGpuByPcieId(request.GpuId);

        if (gpu is null)
        {
            Log.Error("Could not find GPU with ID {gpuId}", request.GpuId);
            return Task.FromResult(new DaemonStatusReply
            {
                StatusCode = 1,
                Message = $"Requested GPU ID {request.GpuId} does not exist."
            });
        }

        FanCurve fanCurve;

        if (request.CurvePoints.Count > 0)
        {
            // T15: explicit temp->fan% curve points (user-friendly editor). Sort by temp,
            // anchor 0% at/below the lowest point and hold the top speed above the highest.
            var pts = request.CurvePoints
                .OrderBy(p => p.TempC)
                .ToList();
            foreach (var p in pts)
            {
                if (p.TempC > 100 || p.FanPct > 100)
                    return Task.FromResult(new DaemonStatusReply
                    {
                        StatusCode = 2,
                        Message = "Invalid mem-temp fan curve point (temp/fan must be 0..100)."
                    });
            }

            var curvePoints = new List<GpuSSharp.Libs.Nvml.FanCurvePoint>
            {
                new GpuSSharp.Libs.Nvml.FanCurvePoint(0, 0),
            };
            foreach (var p in pts)
                curvePoints.Add(new GpuSSharp.Libs.Nvml.FanCurvePoint(p.TempC, p.FanPct));
            // Hold the top fan speed for temps above the highest curve point.
            var top = pts[pts.Count - 1];
            if (top.TempC < 100)
                curvePoints.Add(new GpuSSharp.Libs.Nvml.FanCurvePoint(100, top.FanPct));

            fanCurve = new FanCurve(curvePoints.ToArray());
            fanCurve.GenerateGpuTempToFanSpeedMap();
        }
        else
        {
            if (request.TargetSpeedPct > 100 || request.RampEndC > 100 || request.RampStartC >= request.RampEndC)
            {
                return Task.FromResult(new DaemonStatusReply
                {
                    StatusCode = 2,
                    Message = "Invalid mem-temp fan params (target 0..100 %, ramp_start_c < ramp_end_c <= 100)."
                });
            }

            // Auto curve on the mem-temp axis. The extra (100, target) point keeps the
            // target speed for temps above the ramp end (the fan-curve map only fills
            // between curve points).
            fanCurve = new FanCurve(
                new GpuSSharp.Libs.Nvml.FanCurvePoint(0, 0),
                new GpuSSharp.Libs.Nvml.FanCurvePoint(request.RampStartC, 0),
                new GpuSSharp.Libs.Nvml.FanCurvePoint(request.RampEndC, request.TargetSpeedPct),
                new GpuSSharp.Libs.Nvml.FanCurvePoint(100, request.TargetSpeedPct));
            fanCurve.GenerateGpuTempToFanSpeedMap();
        }

        // T19: temp_source — 0=GDDR6X/mem, 1=highest, 2=Core, 3=Hotspot; temp_source2 (optional) => max of both.
        int tempSource = (int)request.TempSource;
        int tempSource2 = request.HasTempSource2 ? (int)request.TempSource2 : -1;
        var success = FanCurves.StartNewFanThread(1000, gpu, fanCurve, tempSource, tempSource2);

        return Task.FromResult(new DaemonStatusReply
        {
            StatusCode = success ? 0 : 2,
            Message = success ? "Mem-temp fan curve applied" : "Error while applying mem-temp fan curve"
        });
    }

    // T14: stop the (mem-temp) fan thread and restore automatic fan control.
    public override Task<DaemonStatusReply> GpuResetFan(
        FanResetRequest request,
        ServerCallContext context)
    {
        Log.Information("Received Fan Reset Request for GPU: {gpuId}", request.GpuId);

        var gpu = Program.GpuService?.GetGpuByPcieId(request.GpuId);

        if (gpu is null)
        {
            Log.Error("Could not find GPU with ID {gpuId}", request.GpuId);
            return Task.FromResult(new DaemonStatusReply
            {
                StatusCode = 1,
                Message = $"Requested GPU ID {request.GpuId} does not exist."
            });
        }

        FanCurves.StopFanThread(gpu.DevicePciAddress);
        var ok = gpu.ApplyAutoSpeedToAllFans();

        return Task.FromResult(new DaemonStatusReply
        {
            StatusCode = ok ? 0 : 2,
            Message = ok ? "Fan thread stopped + automatic fan control restored" : "Error while resetting fan"
        });
    }
}