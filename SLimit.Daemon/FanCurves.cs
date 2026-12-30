using System;
using System.Collections.Concurrent;
using GpuSSharp.Libs.AmdSmi;
using GpuSSharp.Libs.Nvml;
using GpuSSharp.Libs.Nvml.NvmlTypes;
using GpuSSharp.Types;
using Serilog;

namespace SLimit.Daemon;

public static class FanCurves
{
    public static readonly ConcurrentDictionary<string,Task> RunningFanProfilesTasks = new();
    public static readonly ConcurrentDictionary<string,CancellationTokenSource> RunningFanProfilesCancelTokens = new();

    public static bool StartNewFanThread(int updateDelayMilliseconds,IGpu targetGpu, FanCurve fanCurve,int tempSource = 2,int tempSource2 = -1)
    {
        if (RunningFanProfilesCancelTokens.ContainsKey(targetGpu.DevicePciAddress))
            StopFanThread(targetGpu.DevicePciAddress);
        
        var cts = new CancellationTokenSource();
        
        var task = Task.Run(async () => await FanCurves.FanSpeedProfileThread(updateDelayMilliseconds,targetGpu,fanCurve,cts.Token,tempSource,tempSource2),  cts.Token);

        var success = true;
        
        success &= RunningFanProfilesTasks.TryAdd(targetGpu.DevicePciAddress, task);
        success &= RunningFanProfilesCancelTokens.TryAdd(targetGpu.DevicePciAddress, cts);

        if (success)
            Log.Information("Successfully started fan thread for GPU: {gpuId} (temp source: {src})", targetGpu.DevicePciAddress, FanTempSourceName(tempSource, tempSource2));
        else
        {
            Log.Error("Error while starting fan thread for GPU: {gpuId}",targetGpu.DevicePciAddress);
        }
        
        return success;
    }

    public static bool StopFanThread(string gpuId)
    {
        if (RunningFanProfilesCancelTokens.TryGetValue(gpuId, out var cts))
        {
            cts.Cancel();
            RunningFanProfilesCancelTokens.TryRemove(gpuId, out _);
            RunningFanProfilesTasks.TryRemove(gpuId, out _);
            Log.Information("Fan curve thread stopped for gpu {gpuId}.", gpuId);
            return true;
        }
        Log.Error("Cannot stop fan curve thread for gpu {gpuId}. Is it running?", gpuId);
        return false;
    }

    // T19: resolve a fan temp source to a temperature (C). 0=GDDR6X/mem, 1=highest (max
    // core/hotspot/GDDR6X), 2=Core (NVML), 3=Hotspot. Telemetry sources fall back to core.
    private static double FanPickTemp(IGpu gpu, int source)
    {
        double core = gpu.GetMetrics().GpuTemperature;
        switch (source)
        {
            case 0:
            {
                var m = GpuControlService.TryGetMemTempC();
                return m ?? core;
            }
            case 1:
            {
                double mx = core;
                var m = GpuControlService.TryGetMemTempC();
                if (m.HasValue) mx = Math.Max(mx, m.Value);
                var h = GpuControlService.TryGetHotspotTempC();
                if (h.HasValue) mx = Math.Max(mx, h.Value);
                return mx;
            }
            case 3:
            {
                var h = GpuControlService.TryGetHotspotTempC();
                return h ?? core;
            }
            default:
                return core;
        }
    }

    private static string FanTempSourceName(int tempSource, int tempSource2)
    {
        string N(int s) => s switch
        {
            0 => "mem (GDDR6X)",
            1 => "highest (max core/hotspot/GDDR6X)",
            2 => "core (NVML)",
            3 => "hotspot",
            _ => "core"
        };
        return tempSource2 >= 0 ? $"{N(tempSource)} + {N(tempSource2)}" : N(tempSource);
    }
    
    public static async Task FanSpeedProfileThread(int updateDelayMilliseconds,IGpu targetGpu, FanCurve fanCurve,CancellationToken cancelToken,int tempSource = 2,int tempSource2 = -1)
    {
        int errorCounter = 0;
        int errorQuitThreshold = 50;
        uint lastFanTemp = 0;

        if (targetGpu.Vendor == GpuVendor.Amd)
        {
            Log.Information("Selected GPU {gpuId} is AmdGpu, fan curve thread not required.",targetGpu.DevicePciAddress);
            var amdGpu = (AmdSmiGpu)targetGpu;
            var points = fanCurve.CurvePoints.Select(x => (x.Temperature, x.FanSpeed));
            amdGpu.ApplyFirmwareFanCurve(points.ToList());
            Log.Information("Successfully loaded fan curve to GPU firmware: {fanCurveName}. Exiting.",amdGpu.Name);
            
            return;
        }

        // T14/T18/T19: MANUAL policy so nvmlDeviceSetFanSpeed takes effect whenever a
        // non-core (mem/hotspot/highest/2nd) source drives the fan. Pure-core keeps NVML auto.
        bool manualPolicy = (tempSource != 2) || (tempSource2 >= 0);
        if (manualPolicy && targetGpu is NvmlGpu nvmlGpu)
        {
            nvmlGpu.ApplyPolicyToAllFans(NvmlFanControlPolicy.NVML_FAN_POLICY_MANUAL);
            Log.Information("Fan control policy set to MANUAL for temp-source fan on GPU: {gpuId}", targetGpu.DevicePciAddress);
        }

        Log.Information("Starting fan curve thread for GPU: {gpuName}, update delay: {pollDelay}ms, temp source: {src}",
            targetGpu.Name, updateDelayMilliseconds, FanTempSourceName(tempSource, tempSource2));
        using var timer = new PeriodicTimer(
            TimeSpan.FromMilliseconds(updateDelayMilliseconds));
        
        while (await timer.WaitForNextTickAsync(cancelToken))
        {
            try
            {
                // T19: pick the selected temp source; with a 2nd source, follow the max of both.
                uint currentTemp;
                double picked = FanPickTemp(targetGpu, tempSource);
                if (tempSource2 >= 0) picked = Math.Max(picked, FanPickTemp(targetGpu, tempSource2));
                currentTemp = (uint)Math.Clamp((int)Math.Round(picked), 0, 100);

                //get temperature
                if (currentTemp == lastFanTemp)
                {
                    Log.Debug("No temp change since last update. skipping");
                    continue;
                }

                Log.Debug("Temp ({src}): {temp} C -> Fan Speed: {fanSpeed} %", FanTempSourceName(tempSource, tempSource2), currentTemp,
                    fanCurve.GpuTempToFanSpeedMap[currentTemp]);
                if (!targetGpu.ApplySpeedToAllFans(fanCurve.GpuTempToFanSpeedMap[currentTemp]))
                {
                    errorCounter++;
                    Log.Error("({errorCount}) Error while applying fan speed.", errorCounter);
                }
                else
                    errorCounter = 0;


                if (errorCounter > errorQuitThreshold)
                {
                    Log.Fatal("More than {quitThreshold} errors when applying fan curve. Stopping thread.",
                        errorQuitThreshold);
                    return;
                }

                lastFanTemp = currentTemp;
            }
            catch (Exception ex)
            {
                Log.Error("Error while running fan profile thread on GPU {gpuId}: {ex}", targetGpu.DevicePciAddress, ex);
            }
        }
    }
}