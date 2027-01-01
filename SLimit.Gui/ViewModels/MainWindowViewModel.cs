using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DynamicData;
using GpuSSharp.Libs.AmdSmi;
using GpuSSharp.Types;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using LiveChartsCore.Themes;
using MsBox.Avalonia;
using MsBox.Avalonia.Enums;
using Newtonsoft.Json.Linq;
using ReactiveUI;
using Serilog;
using SkiaSharp;
using SLimit.Contracts;
using SLimit.Gui.Lang;
using SLimit.Gui.Models;
using SLimit.Gui.Utils;



namespace SLimit.Gui.ViewModels;

public partial class MainWindowViewModel : ViewModelBase, IDisposable

{
    private const int gpuSelectorCompactModeBreakpointPx = 730;
    
    #region Interaction Definitions
    public Interaction<NewOcProfileWindowViewModel, OcProfile?> ShowOcProfileDialog { get; }
    public Interaction<FanCurveEditorWindowViewModel, FanCurveViewModel?> ShowFanCurveEditorDialog { get; }
    public Interaction<SudoPasswordRequestWindowViewModel, SudoPassword?> ShowSudoPasswordRequestDialog { get; }
    public Interaction<SettingsMainWindowViewModel, object?> ShowSettingsDialog { get; }
    public Interaction<UsageGraphsWindowViewModel, object?> ShowUsageGraphsDialog { get; }
    #endregion
    
    
    #region ICommand definitions
    public ICommand OpenNewProfileWindowCommand { get; private set; }
    public ReactiveCommand<FanCurveViewModel?,Unit> OpenFanCurveEditorCommand { get; private set; }
    public ICommand OpenSudoPasswordPromptCommand { get; private set; }
    public ICommand OpenSettingsWindowCommand { get; private set; }
    public ICommand OpenUsageGraphsWindowCommand { get; private set; }

    #endregion
    
    #region Observable Properties
    [ObservableProperty] private GpuViewModel? _selectedGpu;
    // [ObservableProperty] private NvmlGpuFan? _selectedGpuFan;
    [ObservableProperty] private OcProfile? _selectedOcProfile;
    [ObservableProperty] private OcProfile? _selectedAutoApplyOcProfile;
    [ObservableProperty] private FanCurveViewModel? _selectedFanCurve;
    [ObservableProperty] private bool _isAutoApplyProfileChecked ;
    [ObservableProperty] private OcProfile? _selectedStartupProfile;
    [ObservableProperty] private bool _isStartupProfileChecked ;
    [ObservableProperty] private string _currentNvidiaDriverVersion = "Unknown";
    [ObservableProperty] private bool _isFanCurveIncludedInProfileChecked = true;
    // [ObservableProperty] private OcProfile? _tunerCurrentEditingProfile;
    // T18: int (not ulong) — NumericUpDown feeds double?; null-safe via EmptyNumericConverter.
    [ObservableProperty] private int _tunerCurrentCoreOffset;
    [ObservableProperty] private ulong _tunerCurrentCoreMinClock;
    [ObservableProperty] private int _tunerCurrentMemoryOffset;
    [ObservableProperty] private ulong _tunerCurrentMemoryMinClock;
    [ObservableProperty] private uint _tunerCurrentPowerLimitMw;
    [ObservableProperty] private int _tunerCurrentVoltageOffsetMv;
    [ObservableProperty] private string _tunerCurrentProfileName = "";

    // Tuner-knob bridge (NVAPI domain via daemon -> ga102_tuner_linux.py).
    [ObservableProperty] private int _tunerXbarOffsetMhz;
    [ObservableProperty] private double _tunerXbarRatio = 0.95;
    [ObservableProperty] private int _tunerMclkOffsetMhz;
    [ObservableProperty] private double _tunerThermTargetC = 83.0;
    [ObservableProperty] private double _tunerNvvddTargetMv = 1081.25;
    [ObservableProperty] private bool _tunerAllowStockOcp;
    [ObservableProperty] private bool _tunerAllowUndervolt;
    // T14: MSVDD rail target (daemon -> tuner --msdd-mv; undervolt shares TunerAllowUndervolt).
    [ObservableProperty] private double _tunerMsvddTargetMv = 1081.25;
    // T19: undervolt lowers the knob floor to the rail vmin (NVVDD 712.5 / MSVDD 731.25);
    // stock = 1081. Bound to the NumericUpDown Minimum so <1081 becomes reachable with UV on.
    [ObservableProperty] private double _tunerNvvddMinMv = 1081.0;
    [ObservableProperty] private double _tunerMsvddMinMv = 1081.0;

    partial void OnTunerAllowUndervoltChanged(bool value)
    {
        TunerNvvddMinMv = value ? 712.5 : 1081.0;
        TunerMsvddMinMv = value ? 731.25 : 1081.0;
    }

    // T14: fan speed by mem temp (daemon reads GDDR6X temp via tuner telemetry).
    [ObservableProperty] private uint _fanMemTempTargetPct = 40;
    [ObservableProperty] private uint _fanMemTempRampStartC = 55;
    [ObservableProperty] private uint _fanMemTempRampEndC = 90;

    // T18: fan policy — follow the HIGHEST temp (max of core/hotspot/GDDR6X).
    // T19: fan temp-source selection — 3 checkboxes; 1=single, 2=max(2), 3=auto→highest.
    [ObservableProperty] private bool _fanSourceCore = true;
    [ObservableProperty] private bool _fanSourceHotspot = true;
    [ObservableProperty] private bool _fanSourceMem = true;

    // Startup-sync flags: knob inputs get seeded from live values once per session.
    private bool _knobsSyncedFromTelemetry;
    private bool _powerLimitSynced;

    // Tuner live telemetry (parsed from daemon GpuGetTunerTelemetry).
    [ObservableProperty] private double _telemGpcMhz;
    [ObservableProperty] private double _telemXbarMhz;
    [ObservableProperty] private double _telemSysMhz;
    [ObservableProperty] private double _telemDramMhz;
    [ObservableProperty] private double _telemNvvddMv;
    // T18: actual rail voltage (curr_mv) — reporting vs. target (rel_mv).
    [ObservableProperty] private double _telemNvvddCurrMv;
    [ObservableProperty] private double _telemNvvddMaxMv;
    [ObservableProperty] private double _telemMsvddMv;
    // T18: actual rail voltage (curr_mv) — reporting vs. target (rel_mv).
    [ObservableProperty] private double _telemMsvddCurrMv;
    [ObservableProperty] private double _telemMsvddMaxMv;
    [ObservableProperty] private double _telemGddr6xC;
    [ObservableProperty] private double _telemTgpW;
    [ObservableProperty] private double _telemNvvddA;
    [ObservableProperty] private double _telemMsvddA;
    // T19: live readout of tuner knobs the expert tab adjusts (actual set values, telemetry poll).
    [ObservableProperty] private double _telemXbarOffsetMhz;
    [ObservableProperty] private double _telemXbarRatio;
    [ObservableProperty] private double _telemMclkOffsetMhz;
    [ObservableProperty] private double _telemThermTargetC;
    [ObservableProperty] private bool _telemAvailable;
    // T23: every NVAPI thermal sensor slot, live ("Name: XX °C" lines).
    [ObservableProperty] private ObservableCollection<string> _telemThermalSensorLines = new();

    // T18: status page — power limit in W and fan speed % (live, Afterburner-style).
    [ObservableProperty] private double _telemPowerLimitW;
    [ObservableProperty] private uint _telemFanPct;

    // T15: expert mode toggle (deep raw controls) + GPU hotspot telemetry.
    [ObservableProperty] private bool _isExpertMode;
    [ObservableProperty] private double _telemHotspotC;

    // T16: main tab navigation (Übersicht/Tuning/Fan/Telemetrie/Experte).
    [ObservableProperty] private int _selectedMainTab;

    partial void OnIsExpertModeChanged(bool value)
    {
        // T18: Experte tab = index 3 (Status/Tuning/Fan/Experte); keep the selection valid.
        if (!value && SelectedMainTab >= 3)
            SelectedMainTab = 0;
    }

    // T15: user-friendly mem-temp fan curve editor (temp C -> fan % points).
    // Sensible default curve; user edits points in the GUI.
    [ObservableProperty] private ObservableCollection<MemTempFanPointViewModel> _memTempFanPoints = new()
    {
        new MemTempFanPointViewModel(40, 30),
        new MemTempFanPointViewModel(60, 50),
        new MemTempFanPointViewModel(75, 75),
        new MemTempFanPointViewModel(85, 100),
    };

    // T15: currently selected curve point (for the remove button in the editor).
    [ObservableProperty] private MemTempFanPointViewModel? _selectedMemTempFanPoint;

    [ObservableProperty] private string _currentlyLoadedGuiName = "Default";
    [ObservableProperty] private string _selectedLocalizerLang = "it";
    [ObservableProperty] private ObservableCollection<string> _localizerLangs = new (["it","en"]);
    [ObservableProperty] private ObservableCollection<ObservablePoint> _selectedFanCurveGraphPoints = new();
    [ObservableProperty] private MaxSizeObservableCollection<ObservablePoint> _currentFanSpeedGraphPoints = new(1);
    [ObservableProperty] private bool _flashingAnimationRunning;
    
    //graph series
    [ObservableProperty] private ObservableCollection<ISeries> _fanCurveGraphSeries = new();
    
    #endregion
    
    public ObservableCollection<GpuViewModel> AvailableGpus { get; private set; } = new();
    
    private uint _selectedFanRadioButton;
    private bool FanSpeedSliderVisible => _selectedFanRadioButton == 1;

    

    
    [ObservableProperty] private bool _isTunerCoreOffset;

    [ObservableProperty] private bool _isTunerCoreOverdrive;
    
    [ObservableProperty] private bool _isTunerCoreRange;

    
    [ObservableProperty] private bool _isTunerMemOffset;

    [ObservableProperty] private bool _isTunerMemOverdrive;
    
    [ObservableProperty] private bool _isTunerMemRange;

    
    //graph sync object
    public object GraphSyncObject { get; } = new object();
    
    //Axes styles for fan curve graph graph
    // [ObservableProperty] private SolidColorPaint _graphTooltipTextPaint = new SolidColorPaint(SKColors.Black) {SKTypeface = _fanCurveGraphTypeface};
    // private static readonly SKTypeface _fanCurveGraphTypeface = SKTypeface.FromFamilyName("Noto Sans Mono",SKFontStyleWeight.Normal,SKFontStyleWidth.Normal,SKFontStyleSlant.Upright);
    // private static readonly SKTypeface _fanCurveGraphTypeface =
    //     SKTypeface.FromStream(AssetLoader.Open(new Uri("avares://SLimit.Gui/Assets/Fonts/NotoSans/NotoSans-Light.ttf")));

    private static readonly SKColor ThemeTextColor = SKColor.Parse("#F1F0F5");
    
    public Axis[] FanCurveGraphXAxes { get; set; } =
        [
            new Axis
            {
                Name = "Temperature (°C)",
                NamePaint = new SolidColorPaint(ThemeTextColor) , 
                NameTextSize = 10,

                LabelsPaint = new SolidColorPaint(ThemeTextColor), 
                TextSize = 10,
                

                SeparatorsPaint = new SolidColorPaint(SKColors.LightSlateGray.WithAlpha(60)) { StrokeThickness = 2 }  
            }
        ];

    
    
    public Axis[] FanCurveGraphYAxes { get; set; } =
        [
            new Axis
                {
                    Name = "Fan Speed (%)",
                    NamePaint = new SolidColorPaint(ThemeTextColor) , 
                    NameTextSize = 10,

                    LabelsPaint = new SolidColorPaint(ThemeTextColor)  , 
                    TextSize = 10,

                    SeparatorsPaint = new SolidColorPaint(SKColors.LightSlateGray.WithAlpha(60)) 
                    { 
                        StrokeThickness = 2, 
                        PathEffect = new DashEffect([ 3, 3 ]) 
                    } 
                }
        ];
    
    
    
    
    
    public uint TunerCurrentPowerLimitW {
        get => TunerCurrentPowerLimitMw / 1000;
        set
        {
            TunerCurrentPowerLimitMw = (uint)(value * 1000);

        }
            
    }

    

    partial void OnTunerCurrentPowerLimitMwChanged(uint oldValue, uint newValue)
    {
        OnPropertyChanged(nameof(TunerCurrentPowerLimitW));
    }

    // partial void OnTunerCurrentCoreOffsetChanged(ulong oldValue, ulong newValue)
    // {
    //     Console.WriteLine(oldValue +"   " + newValue);
    //     Console.WriteLine(Environment.StackTrace);
    // }
    

    

    //private ObservableCollection<ISeries> _fanCurveGraphSeries = new();

    private AutoResetEvent _sudoPasswordDialogClosed = new(false);

    
    private bool _autoApplyProfileLoaded;

    public MainWindowViewModel()
    {
        Lockfile.CheckAndUpdateLockfile();
        
        Program.ThemesService ??= new ThemeService();
        Program.ThemesService.LoadUserThemesFromJson();
        
        Program.ThemesService.Apply(Program.LoadedSettings.SelectedTheme);
        
        InitGpus();
        
        
        if (!Directory.Exists(Program.DefaultDataPath))
            Directory.CreateDirectory(Program.DefaultDataPath);
        
        if (!Directory.Exists(Program.DefaultDataPath+"/temp"))
            Directory.CreateDirectory(Program.DefaultDataPath+"/temp");
        
        foreach(var f in Directory.GetFiles(Program.DefaultDataPath+"/temp"))
            File.Delete(f);
        
        LoadFanCurvesFromFile();
        
        
            
        
        ShowOcProfileDialog = new Interaction<NewOcProfileWindowViewModel, OcProfile?>();
        OpenNewProfileWindowCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            if (SelectedGpu is null) return;
            
            var ocProfileWindowViewModel = new NewOcProfileWindowViewModel(SelectedGpu);

            var result = await ShowOcProfileDialog.Handle(ocProfileWindowViewModel);
            
            if (result !=null)
                OcProfilesList.Add(result);

            await _profilesFileManager.UpdateProfilesFileAsync();
        });
        
        
        ShowFanCurveEditorDialog = new Interaction<FanCurveEditorWindowViewModel, FanCurveViewModel?>();
        OpenFanCurveEditorCommand = ReactiveCommand.CreateFromTask<FanCurveViewModel?>(async (toEdit) =>
        {
            var fanCurveEditorWindowViewModel = new FanCurveEditorWindowViewModel(toEdit?.CloneInstance(), SelectedGpu?.Vendor ?? GpuVendor.Nvidia);

            var result = await ShowFanCurveEditorDialog.Handle(fanCurveEditorWindowViewModel);

            if (result == null)
                return;
            
            if (FanCurvesList.Any(x => x.Name == result.Name))
            {
                //c'è già una curve con lo stesso nome, aggiorna quella
                FanCurveViewModel existingCurve = FanCurvesList.First(x => x.Name == result.Name);
                existingCurve.BaseFanCurve.CurvePoints = result.BaseFanCurve.CurvePoints;
            }
            else
            {
                //sennò aggiungila
                FanCurvesList.Add(result);
            }

            SelectedFanCurve = FanCurvesList.First(x => x.Name == result.Name);
            UpdateFanCurveGraphSeriesValues(SelectedFanCurve);
            SelectedFanCurve?.UpdateSeries();
            
            // OnPropertyChanged(nameof(SelectedFanCurve));
            await FanCurvesFileManager.SaveFanCurvesAsync(Program.DefaultDataPath+"/fan_curves.json", FanCurvesList.Select(x => x.BaseFanCurve));

            
            
            //UpdateProfilesFile("profiles.json");
        });
        
        ShowSudoPasswordRequestDialog = new Interaction<SudoPasswordRequestWindowViewModel, SudoPassword?>();
        OpenSudoPasswordPromptCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            var sudoPasswordRequestWindowViewModel = new SudoPasswordRequestWindowViewModel();

            var result = await ShowSudoPasswordRequestDialog.Handle(sudoPasswordRequestWindowViewModel);



            if (result != null)
            {
                SudoPasswordManager.CurrentPassword = result;
            }
            _sudoPasswordDialogClosed.Set();

        });
        
        
        
        ShowSettingsDialog = new Interaction<SettingsMainWindowViewModel, object?>();
        OpenSettingsWindowCommand = ReactiveCommand.CreateFromTask(async () =>
        {
            var settingsWindowViewModel = new SettingsMainWindowViewModel();

            var result = await ShowSettingsDialog.Handle(settingsWindowViewModel);
            
            
            
        });
        
        ShowUsageGraphsDialog = new Interaction<UsageGraphsWindowViewModel, object?>();
        OpenUsageGraphsWindowCommand = ReactiveCommand.CreateFromTask<GpuViewModel>(async (targetGpu) =>
        {
            var usageGraphsViewModel = new UsageGraphsWindowViewModel(targetGpu);

            var result = await ShowUsageGraphsDialog.Handle(usageGraphsViewModel);
            
            
        });
        
        

        var accentColor = SKColor.Parse("#505BE6");
        var strongAccentColor = SKColor.Parse("#9C1FE8");
        
        FanCurveGraphSeries.Add(new LineSeries<ObservablePoint>()
        {
            Values=SelectedFanCurveGraphPoints,
            GeometryStroke=new SolidColorPaint(accentColor) {StrokeThickness = 3},
            Stroke= new SolidColorPaint(accentColor) {StrokeThickness = 3},
            Fill = new SolidColorPaint(accentColor.WithAlpha(50)),
            YToolTipLabelFormatter = point => $"{point.Model?.Y}%",
            XToolTipLabelFormatter = point => $"Temp: {point.Model?.X}°C",
            LineSmoothness = 0
        });
        
        FanCurveGraphSeries.Add(new LineSeries<ObservablePoint>(CurrentFanSpeedGraphPoints)
        {
            GeometryStroke=new SolidColorPaint(strongAccentColor) {StrokeThickness = 3},
            Stroke= new SolidColorPaint(strongAccentColor) {StrokeThickness = 3},
            YToolTipLabelFormatter = point => $"{point.Model?.Y}%",
            XToolTipLabelFormatter = point => $"{Lang.Resources.TextCurrentTemp} {point.Model?.X}°C",
            LineSmoothness = 0
        });
        
        
    }

    partial void OnSelectedGpuChanging(GpuViewModel? oldValue, GpuViewModel? newValue)
    {
        if (oldValue is not null)
            oldValue.StopUpdating();

        if (newValue is not null)
        {
            newValue.StartUpdating();
            //update to gpu's startup profile
            CheckAndLoadStartupProfile(newValue).Wait();
            //should only run on first run
            if (oldValue is null)
            {
                if (!IsStartupProfileChecked)
                    LoadOcProfileToTuner(new OcProfile("",GetDefaultTune(newValue.Capabilities.CoreClockTuningMode,newValue.ClockCoreMinMhz,newValue.ClockCoreMaxMhz) ,GetDefaultTune(newValue.Capabilities.MemoryClockTuningMode,newValue.ClockMemMinMhz,newValue.ClockMemMaxMhz),SelectedGpu?.LatestGpuMetrics?.PowerLimitCurrentMilliW ?? 100000,0,0, (FanCurve?)null));
                ;
                
            }
                
        }
        
            
    }
    
    partial void OnSelectedGpuChanged(GpuViewModel? value)
    {
        if (value is null || value.GpuFansCount <= 0)
            return;
        
        //update tuner checks
        
        IsTunerCoreOffset = SelectedGpu?.Capabilities.CoreClockTuningMode == GpuClockTuningMode.Offset;
        
        IsTunerCoreOverdrive = SelectedGpu?.Capabilities.CoreClockTuningMode == GpuClockTuningMode.Overdrive;
        
        IsTunerCoreRange = SelectedGpu?.Capabilities.CoreClockTuningMode == GpuClockTuningMode.ClockRange;

        IsTunerMemOffset = SelectedGpu?.Capabilities.MemoryClockTuningMode == GpuClockTuningMode.Offset;

        IsTunerMemOverdrive = SelectedGpu?.Capabilities.MemoryClockTuningMode == GpuClockTuningMode.Overdrive;
        
        IsTunerMemRange = SelectedGpu?.Capabilities.MemoryClockTuningMode == GpuClockTuningMode.ClockRange;

        // Start live tuner telemetry polling (clocks/voltages/temps/power via daemon -> tuner).
        StartTunerTelemetryPolling(value);
        
        
        
        
        
        
        value.GpuMetricsUpdatedEvent += (s, args) =>
        {
            if (args is not GpuMetricsUpdatedEventArgs gpuMetricsArgs) return;

            var gpuMetrics = gpuMetricsArgs.NewMetrics;

            // T18: status-page live values — power limit in W, fan speed in %.
            TelemPowerLimitW = gpuMetrics.PowerLimitCurrentMilliW / 1000.0;
            TelemFanPct = gpuMetrics.FansSpeedPercent.Fan0Speed;

            // T14 startup sync: power-limit knob reflects the LIVE NVML power limit once.
            if (!_powerLimitSynced && gpuMetrics.PowerLimitCurrentMilliW > 0)
            {
                _powerLimitSynced = true;
                TunerCurrentPowerLimitMw = gpuMetrics.PowerLimitCurrentMilliW;
            }

            lock (GraphSyncObject)
            {
                
                if (SelectedFanCurve?.CurrentFanSpeedPoints.Count > 0 &&
                    ((int?)SelectedFanCurve?.CurrentFanSpeedPoints.First().X ?? 0) == (int)gpuMetrics.GpuTemperature &&
                    ((int?)SelectedFanCurve?.CurrentFanSpeedPoints.First().Y ?? 0) == (int)gpuMetrics.FansSpeedPercent.Fan0Speed)
                    return;
                    
                CurrentFanSpeedGraphPoints.Add(new ObservablePoint((int)gpuMetrics.GpuTemperature,(int)gpuMetrics.FansSpeedPercent.Fan0Speed));
            
            }
            
        };
    }
    
    
    [RelayCommand]
    public static async Task ShowComingSoonPopupAsync(string featureName)
    {
        await MessageBoxManager.GetMessageBoxStandard("Coming soon!", $"{featureName}: Coming Soon!",ButtonEnum.Ok,Icon.Forbidden).ShowAsync();
    }
    
    [RelayCommand]
    public void ResetTunerOptions()
    {
        if (SelectedGpu is null)
            return;


        if (IsTunerCoreRange || IsTunerMemRange)
        {
            //reset gpu and read default values
            SelectedGpu.ResetGpuClocks();
        }
        
        
        LoadOcProfileToTuner(new OcProfile("",GetDefaultTune(SelectedGpu.Capabilities.CoreClockTuningMode,SelectedGpu.LatestGpuMetrics?.AppliedCoreMinClockMhz ?? 0,SelectedGpu.LatestGpuMetrics?.AppliedCoreOverclockMhz ?? 0) ,GetDefaultTune(SelectedGpu.Capabilities.MemoryClockTuningMode,SelectedGpu.LatestGpuMetrics?.AppliedMemoryMinClockMhz ?? 0,SelectedGpu.LatestGpuMetrics?.AppliedMemoryOverclockMhz ?? 0),SelectedGpu?.GpuPowerLimitDefaultMilliW ?? 100000,0,0, (FanCurve?)null));

    }
    
    
    [RelayCommand]
    public async Task DeleteSelectedFanProfile()
    {
        if (SelectedFanCurve is null)
        {
            await MessageBoxManager.GetMessageBoxStandard(Resources.MsgBoxTitleError,Resources.MsgBoxBodyNoFancurveSelected,ButtonEnum.Ok,Icon.Warning).ShowAsync();
            return;
        }

        var boxResult = await MessageBoxManager.GetMessageBoxStandard(Resources.MsgBoxTitleAreYouSure,
            $"{Resources.MsgBoxBodyAreYouSureDelete} \"{SelectedFanCurve.Name}\"?", ButtonEnum.YesNo,
            Icon.Question).ShowAsync();

        if (boxResult == ButtonResult.Yes)
        {
            FanCurvesList.Remove(SelectedFanCurve);
            if (FanCurvesList.Any())
                SelectedFanCurve = FanCurvesList.First();
            await FanCurvesFileManager.SaveFanCurvesAsync(Program.DefaultDataPath+"/fan_curves.json", FanCurvesList.Select(x => x.BaseFanCurve));
            
        }
        
        
    }

    public async Task SaveProfileAndUpdateFileAsync(OcProfile? profile)
    {
        if (profile != null)
        {
            if (!IsFanCurveIncludedInProfileChecked)
                profile.FanCurveName = "";
            if (OcProfilesList.Any(x => x.Name == profile.Name))
            {
                OcProfilesList.First(x => x.Name == profile.Name).UpdateProfile(profile);
            }
            else
                OcProfilesList.Add(profile);
        }
            
        
        await _profilesFileManager.UpdateProfilesFileAsync();
    }

    
    
    [RelayCommand]
    public async Task SaveTempTunerSettingsToProfileAndUpdateFileAsync()
    {
        if (string.IsNullOrEmpty(TunerCurrentProfileName) || string.IsNullOrWhiteSpace(TunerCurrentProfileName))
        {
            await MessageBoxManager.GetMessageBoxStandard(Resources.MsgBoxTitleWarning,Resources.MsgBoxBodyNewProfileMissingName,ButtonEnum.Ok,Icon.Warning).ShowAsync();
            return;
        }

        var newProfile = new OcProfile(TunerCurrentProfileName, TunerCoreValueToClockTune(),
            TunerMemoryValueToClockTune(), TunerCurrentPowerLimitMw, TunerCurrentVoltageOffsetMv, 0,
            SelectedFanCurve?.BaseFanCurve);
        
        await SaveProfileAndUpdateFileAsync(newProfile);
        
        
        //if saved profile is the same as startup profile, update profile on daemon too
        if (newProfile.Name == SelectedStartupProfile?.Name)
        {
            await SaveStartupProfile(newProfile);
        }
    }
    
    
    
    private void LoadOcProfileToTuner(OcProfile? ocProfile)
    {
        
        if (ocProfile is null)
            return;

        if (ocProfile.Clone() is not OcProfile tunerCurrentEditingProfile)
            return;
        
        
        if (tunerCurrentEditingProfile.GpuClockTune is GpuClockTune.ClockRange range)
            TunerCurrentCoreOffset = (int)range.MaxMhz;
        if (tunerCurrentEditingProfile.GpuClockTune is GpuClockTune.Offset offset)
            TunerCurrentCoreOffset = (int)offset.OffsetMhz;
        
        if (tunerCurrentEditingProfile.MemClockTune is GpuClockTune.ClockRange rangem)
            TunerCurrentMemoryOffset = (int)rangem.MaxMhz;
        if (tunerCurrentEditingProfile.MemClockTune is GpuClockTune.Offset offsetm)
            TunerCurrentMemoryOffset = (int)offsetm.OffsetMhz;
        
        TunerCurrentVoltageOffsetMv = tunerCurrentEditingProfile.CoreVoltageOffsetMv;
        
        TunerCurrentPowerLimitMw = tunerCurrentEditingProfile.PowerLimitMw;
        TunerCurrentProfileName = tunerCurrentEditingProfile.Name;
        
        
        if (FanCurvesList.Any(x => x.Name == tunerCurrentEditingProfile.FanCurveName))
            SelectedFanCurve = FanCurvesList.First(x => x.Name == tunerCurrentEditingProfile.FanCurveName);


    }


    // private async Task TunerSaveAsButtonClicked()
    // {
    //     
    // }
    
    // partial void OnTunerCurrentCoreOffsetChanged(ulong value)
    // {
    //     Console.WriteLine(value);
    //     
    //     var off = TunerCurrentEditingProfile?.GpuClockTune as  GpuClockTune.Offset;
    //     
    //     Console.WriteLine(off?.ToString() ?? "null");
    // }

    private static bool IsOcProfileCompatibleWithGpu(OcProfile profile, GpuViewModel gpu)
    {
        
        
        switch (profile.GpuClockTune)
        {
            case GpuClockTune.ClockRange:
                if (gpu.Capabilities.CoreClockTuningMode != GpuClockTuningMode.ClockRange)
                    return false;
                break;
                
            case GpuClockTune.Offset:
                if (gpu.Capabilities.CoreClockTuningMode != GpuClockTuningMode.Offset)
                    return false;
                break;
            
            case GpuClockTune.Overdrive:
                if (gpu.Capabilities.CoreClockTuningMode != GpuClockTuningMode.Overdrive)
                    return false;
                break;
        }
        
        switch (profile.MemClockTune)
        {
            case GpuClockTune.ClockRange:
                if (gpu.Capabilities.MemoryClockTuningMode != GpuClockTuningMode.ClockRange)
                    return false;
                break;
                
            case GpuClockTune.Offset:
                if (gpu.Capabilities.MemoryClockTuningMode != GpuClockTuningMode.Offset)
                    return false;
                break;
            
            case GpuClockTune.Overdrive:
                if (gpu.Capabilities.MemoryClockTuningMode != GpuClockTuningMode.Overdrive)
                    return false;
                break;
        }

        return true;
    }
    

    [RelayCommand]
    public async Task OnLoadProfileButtonClicked()
    {
        if (SelectedGpu is null)
            return;
        
        await LoadSelectedOcProfileToTuner(SelectedGpu);
        await RunFlashingAnimationForSeconds(2);
    }
    
    private async Task RunFlashingAnimationForSeconds(int seconds)
    {
        FlashingAnimationRunning = true;
        await Task.Delay(seconds * 1000);
        FlashingAnimationRunning = false;
    }
    
    public async Task LoadSelectedOcProfileToTuner(GpuViewModel gpu)
    {
        if (SelectedOcProfile is null)
        {
            await MessageBoxManager.GetMessageBoxStandard(Resources.MsgBoxTitleError,Resources.MsgBoxBodyNoProfileSelected,ButtonEnum.Ok,Icon.Warning).ShowAsync();
            return;
        }
        
        
        if (!IsOcProfileCompatibleWithGpu(SelectedOcProfile,gpu))
        {
            _= MessageBoxManager.GetMessageBoxStandard(Resources.MsgBoxTitleError,Resources.MsgBoxBodyIncompatibleProfile,ButtonEnum.Ok,Icon.Error).ShowAsync();
            return;
        }
        
        LoadOcProfileToTuner(SelectedOcProfile);


    }

    
    
    
    
    private async Task CheckAndLoadStartupProfile(GpuViewModel gpu)
    {
        if (Program.DaemonSession is null || Program.DaemonSession.Client is null)
            return;
        
        //check startup profile

        var resp = Program.DaemonSession.Client.SystemGetStartupProfileInfo(new GpuIdMessage()
            { GpuId = gpu.DevicePciAddress });

        if (resp is null)
            return;
        
        IsStartupProfileChecked = resp.Exists;
        if (IsStartupProfileChecked)
        {
            var startupProfileName = resp.ProfileName;
            
            SelectedStartupProfile = OcProfilesList.FirstOrDefault(x => x.Name == startupProfileName);

            //check if startup profile sent by daemon actually exists in gui profile list
            if (SelectedStartupProfile is null)
            {
                _ = MessageBoxManager.GetMessageBoxStandard(Resources.MsgBoxTitleError,
                    $"Profile '{startupProfileName}' {Resources.MsgBoxBodyCorruptedStartupProfile}", ButtonEnum.Ok,Icon.Error).ShowAsync();
                return;
            }
                
            SelectedOcProfile = SelectedStartupProfile;
            
            await LoadSelectedOcProfileToTuner(gpu);
        }
        
        
    }

    
//     private async Task<bool> RequestSudoPasswordDialogIfNeededAsync()
//     {
// #if WINDOWS
//         return true;
// #else
//         if (SudoPasswordManager.CurrentPassword is null)
//         {
//             OpenSudoPasswordPromptCommand.Execute(null);
//             await Task.Run(() => _sudoPasswordDialogClosed.WaitOne());
//         }
//         return SudoPasswordManager.CurrentPassword is not null;
// #endif
//     }
    
    
    [SuppressMessage("ReSharper", "ConvertTypeCheckPatternToNullCheck")]
    public async Task CheckAndApplyAutoApplyProfile()
    {
        //check default profile
        if (!_autoApplyProfileLoaded && File.Exists(Program.DefaultDataPath + "/AutoApplyProfile.json"))
        {
            var jobj = JObject.Parse(await File.ReadAllTextAsync(Program.DefaultDataPath + "/AutoApplyProfile.json"));
            

            if (jobj["gpu"]?.Value<uint?>() is not uint gpuid || jobj["profile"]?.Value<string>() is not string profile)
            {
                return;
            }
            
                
            
                
            //apply profile
            SelectedGpu = AvailableGpus.FirstOrDefault(x => x.DeviceIndex == gpuid);
            SelectedOcProfile = OcProfilesList.FirstOrDefault(x => x.Name == profile);
            SelectedAutoApplyOcProfile = SelectedOcProfile;
            IsAutoApplyProfileChecked = true;
            
            await OcProfileApplyCommand();
            
            
        }  
    }
    
    partial void OnSelectedFanCurveChanged(FanCurveViewModel? value)
    {
        if (value is null)
            return;

        UpdateFanCurveGraphSeriesValues(value);
    }

    private void UpdateFanCurveGraphSeriesValues(FanCurveViewModel value)
    {
        lock (GraphSyncObject)
        {
            SelectedFanCurveGraphPoints.Clear();
            SelectedFanCurveGraphPoints.AddRange(value.BaseFanCurve.CurvePoints.Select(x => new ObservablePoint(x.Temperature, x.FanSpeed)).ToArray());
            
        }
    }

    [RelayCommand]
    public async Task SaveAutoApplyProfile(OcProfile? profile)
    {
        //File.WriteAllText(Program.DefaultDataPath + "/AutoApplyProfile.json", JsonSerializer.Serialize(GpuProfilePairString));

        
        
        
        //show warning before applying

        var warnMsgResp = await MessageBoxManager.GetMessageBoxStandard("Warning!",
            "The default profile will be applied every time the GUI app is opened, NOT when the PC boots! Do not enable both together as it will cause a conflict. \n" +
            "If you use the startup profile, your profile will be loaded in the GUI automatically anyways, this option is for some special use cases.\n\n" +
            "If you are unsure, press \"No\" and enable the Startup profile instead of this.\n\n" +
            "Do you really want to save the default profile?",
            ButtonEnum.YesNo,Icon.Warning).ShowAsync();

        if (warnMsgResp == ButtonResult.No)
        {
            IsAutoApplyProfileChecked = false;
            return;
        }

        if (IsStartupProfileChecked)
        {
            await MessageBoxManager.GetMessageBoxStandard("Warning!",
                "You are already using the startup profile, if it works you don't need this option. \n" +
                "If you want to enable this, disable the startup profile first.",
                ButtonEnum.Ok,Icon.Warning).ShowAsync();
            
            IsAutoApplyProfileChecked = false;
            return;
        }
        
        if (!IsAutoApplyProfileChecked)
        {
            File.Delete(Program.DefaultDataPath + "/AutoApplyProfile.json");
            Log.Information("No default profile selected, disabled auto apply.");
            return;
        }
        
        if (profile is null)
        {
            MessageBoxManager.GetMessageBoxStandard("Warning", "No profile selected!", ButtonEnum.Ok, Icon.Warning);
            return;
        }
        
        if (SelectedGpu == null)
        {
            MessageBoxManager.GetMessageBoxStandard("Warning", "No gpu selected!", ButtonEnum.Ok, Icon.Warning);
            return;
        }
        
        await File.WriteAllTextAsync(Program.DefaultDataPath + "/AutoApplyProfile.json", $"{{\"profile\":\"{profile.Name}\",\"gpu\":\"{SelectedGpu.DeviceIndex}\"}}");
    }
    
    
    
    [RelayCommand]
    public async Task SaveStartupProfile(OcProfile? profile)
    {
        
        if (IsAutoApplyProfileChecked)
        {
            await MessageBoxManager.GetMessageBoxStandard(Resources.MsgBoxTitleWarning,
                Resources.MsgBoxBodyDefaultProfileEnabled,
                ButtonEnum.Ok,Icon.Warning).ShowAsync();
            IsStartupProfileChecked = false;
            return;

        }

        if (Program.DaemonSession is null || Program.DaemonSession.Client is null)
            return;
        
        
        
        

        if (profile is null)
        {
            MessageBoxManager.GetMessageBoxStandard(Resources.MsgBoxTitleWarning, Resources.MsgBoxBodyNoProfileSelected, ButtonEnum.Ok, Icon.Warning);
            IsStartupProfileChecked = false;
            
            return;
        }
        
        
        
        if (SelectedGpu == null)
        {
            MessageBoxManager.GetMessageBoxStandard(Resources.MsgBoxTitleWarning, Resources.MsgBoxBodyNoGpuSelected, ButtonEnum.Ok, Icon.Warning);
            IsStartupProfileChecked = false;
            
            return;
        }
        
        if (!IsOcProfileCompatibleWithGpu(profile, SelectedGpu))
        {
            await MessageBoxManager.GetMessageBoxStandard(Resources.MsgBoxTitleWarning,Resources.MsgBoxBodyIncompatibleProfile,ButtonEnum.Ok,Icon.Error).ShowAsync();
            IsStartupProfileChecked = false;
            
            return;
        }
        
        //if the checkbox is disabled, disable startup profile
        if (!IsStartupProfileChecked)
        {
            await Program.DaemonSession.Client.SystemDeleteStartupProfileAsync(new GpuIdMessage() { GpuId = SelectedGpu.DevicePciAddress });
            
            // Log.Information("No startup profile selected, stopped {serviceName}.", _profilesServiceName);
            SelectedStartupProfile = null;
            return;
        }
        
        
        var resp = await Program.DaemonSession.Client.SystemSaveStartupProfileAsync(
            new StartupProfileSaveMessage()
                {
                    GpuId = SelectedGpu.DevicePciAddress,
                    ProfileJson = profile.ToJson(),
                    CurveJson = profile.FanCurve is not null ? profile.FanCurve.ToJson() : ""
                });
        
        if (resp.StatusCode < 0)
        {
            Log.Error("Error response from daemon while saving startup profile: {msg}", resp.Message);
            SelectedStartupProfile = null;
            return;
        }
        
        
        Log.Information("Sent save startup request to daemon successful. Response: {msg}",resp.Message);
        SelectedStartupProfile = profile;

        // //check if directory exists
        // if (!Directory.Exists(DEFAULT_SERVICE_DATA_PATH ))
        //     Files.MakeDirectorySudo(DEFAULT_SERVICE_DATA_PATH);
        //
        //
        // //save profile and copy to service data path
        // await File.WriteAllTextAsync(Program.DefaultDataPath + "/temp/deviceidx.txt", SelectedGpu.DeviceIndex.ToString(CultureInfo.InvariantCulture));
        // Files.CopySudo(Program.DefaultDataPath + "/temp/deviceidx.txt", DEFAULT_SERVICE_DATA_PATH+"/deviceidx.txt");
        //
        // await File.WriteAllTextAsync(Program.DefaultDataPath + "/temp/profile.json", profile.ToJson());
        // Files.CopySudo(Program.DefaultDataPath + "/temp/profile.json", DEFAULT_SERVICE_DATA_PATH+"/profile.json");
        //
        //
        // if (profile.FanCurve is not null)
        // {
        //     //save fan curve and copy to service data path
        //     await File.WriteAllTextAsync(Program.DefaultDataPath + "/temp/curve.json", profile.FanCurve.ToJson());
        //     Files.CopySudo(Program.DefaultDataPath + "/temp/curve.json", DEFAULT_SERVICE_DATA_PATH+"/curve.json");
        //
        // }
        //
        //
        // //enable service
        // Systemd.EnableSystemdService(_profilesServiceName);
        // if (Systemd.StartSystemdService(_profilesServiceName))
        // {
        //     SelectedStartupProfile = SelectedOcProfile;
        //     //kill gui fan curve process if running
        //     Program.KillFanCurveProcess();
        // }
    }
    
    //private readonly FanCurvesFileManager _fanCurvesFileManager = new("fan_curves.json");
    private readonly ProfilesFileManager _profilesFileManager=new(Program.DefaultDataPath+"/profiles.json");

    public ObservableCollection<OcProfile> OcProfilesList => _profilesFileManager.LoadedProfiles;


    public static ObservableCollection<FanCurveViewModel> FanCurvesList { get; private set; } = new();


    private static void LoadFanCurvesFromFile()
    {
        foreach (var fanCurve in FanCurvesFileManager.GetFanCurves(Program.DefaultDataPath+"/fan_curves.json"))
        {
            FanCurvesList.Add(new FanCurveViewModel(fanCurve));
        }
    }

    public static void KillFanCurveProcessCommand( )
    {
        Program.KillFanCurveProcess();
    }

    
    [RelayCommand]
    public static void OpenDefaultBrowserToUrl(string destUrl)
    {
#if LINUX
        Process.Start(new ProcessStartInfo("xdg-open", destUrl));
#else
        Process.Start(destUrl);
#endif
    }
    

    [RelayCommand]
    public async Task DeleteOcProfile()
    {
        if (SelectedOcProfile is null)
        {
            await MessageBoxManager.GetMessageBoxStandard(Resources.MsgBoxTitleError, Resources.MsgBoxBodyNoProfileSelected, ButtonEnum.Ok, Icon.Warning).ShowAsync();
            return;
        }
        
        var boxResult = await MessageBoxManager.GetMessageBoxStandard(Resources.MsgBoxTitleAreYouSure, $"{Resources.MsgBoxBodyAreYouSureDelete} \"{SelectedOcProfile.Name}\"?", ButtonEnum.YesNo, Icon.Question).ShowAsync();

        if (boxResult == ButtonResult.Yes)
        {
            OcProfilesList.Remove(SelectedOcProfile);
            await _profilesFileManager.UpdateProfilesFileAsync();
        }
        
    }

    
    
    public async Task OcProfileApplyCommand()
    {
        await OcProfileParameterApplyCommand(SelectedOcProfile);
    }

    [RelayCommand]
    public async Task ApplyTempTunerSettings()
    {
        
        await OcProfileParameterApplyCommand(new OcProfile(TunerCurrentProfileName, TunerCoreValueToClockTune(),
            TunerMemoryValueToClockTune(), TunerCurrentPowerLimitMw,TunerCurrentVoltageOffsetMv,0, IsFanCurveIncludedInProfileChecked ? SelectedFanCurve?.BaseFanCurve : null));
        // T20: Mem-OC (MCLK offset) folded into the main apply — the unified "Anwenden"
        // applies all pending tuning changes (incl. Speichertakt/MCLK); no separate button.
        // Tuner MCLK domain (rail write), consistent with the working Mem-OC path.
        if (SelectedGpu is not null)
        {
            var gpu = SelectedGpu;
            await Task.Run(() => gpu.ApplyTunerKnobs(null, null, TunerMclkOffsetMhz, null, null, null, false, false));
        }
    }

    // Tuner-knob bridge apply (NVAPI domain via daemon -> ga102_tuner_linux.py).
    [RelayCommand]
    public async Task ApplyTunerKnobs()
    {
        if (SelectedGpu is null) return;

        var gpu = SelectedGpu;
        // T20: clamp XBAR ratio to the tuner hard-clamp [0.95, 1.05]. Telemetry readback can
        // seed 0.94995 (real register value) which the tuner REFUSES -> whole apply dies and
        // the XBAR offset never applies ("nichts passiert").
        double ratio = Math.Clamp(TunerXbarRatio, 0.95, 1.05);
        await Task.Run(() => gpu.ApplyTunerKnobs(
            TunerXbarOffsetMhz, ratio, TunerMclkOffsetMhz,
            TunerThermTargetC, TunerNvvddTargetMv, TunerMsvddTargetMv,
            TunerAllowStockOcp, TunerAllowUndervolt));
    }

    // T17: apply ONLY the MCLK (memory clock) offset knob — from the main Tuning
    // tab, so MemClock is a regular tuning control (not expert-gated).
    [RelayCommand]
    public async Task ApplyMemClockOffset()
    {
        if (SelectedGpu is null) return;
        var gpu = SelectedGpu;
        await Task.Run(() => gpu.ApplyTunerKnobs(null, null, TunerMclkOffsetMhz, null, null, null, false, false));
    }

    // T18: "Alles auf Stock" — reset ALL tuner knobs to stock (tuner --reset values:
    // XBAR=0, XBAR-ratio=0.95, MCLK=0, NVVDD/MSVDD=1081.25 mV, therm=83 °C).
    // Power-limit stays in the VBIOS/NVML domain (not a tuner knob) — documented.
    [RelayCommand]
    public async Task ResetAllToStock()
    {
        if (SelectedGpu is null) return;
        var gpu = SelectedGpu;
        await Task.Run(() => gpu.ApplyTunerKnobs(0, 0.95, 0, 83.0, 1081.25, 1081.25, false, false));
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            TunerXbarOffsetMhz = 0;
            TunerXbarRatio = 0.95;
            TunerMclkOffsetMhz = 0;
            TunerThermTargetC = 83.0;
            TunerNvvddTargetMv = 1081.25;
            TunerMsvddTargetMv = 1081.25;
        });
    }

    // T14: mem-temp fan apply/reset.
    [RelayCommand]
    public async Task ApplyMemTempFan()
    {
        if (SelectedGpu is null) return;
        var gpu = SelectedGpu;
        await Task.Run(() => gpu.ApplyMemTempFan(FanMemTempTargetPct, FanMemTempRampStartC, FanMemTempRampEndC));
    }

    [RelayCommand]
    public async Task ResetMemTempFan()
    {
        if (SelectedGpu is null) return;
        var gpu = SelectedGpu;
        await Task.Run(() => gpu.ApplyAutoSpeedToAllFans());
    }

    // T15: user-friendly mem-temp fan curve editor (temp C -> fan % points).
    [RelayCommand]
    public void AddMemTempFanPoint()
    {
        uint maxTemp = MemTempFanPoints.Count > 0 ? MemTempFanPoints.Max(p => p.TempC) : 0;
        uint newTemp = Math.Min(100, maxTemp + 5);
        MemTempFanPoints.Add(new MemTempFanPointViewModel(newTemp, 50));
    }

    [RelayCommand]
    public void RemoveMemTempFanPoint(MemTempFanPointViewModel? point)
    {
        if (point is not null)
            MemTempFanPoints.Remove(point);
    }

    [RelayCommand]
    public async Task ApplyMemTempFanCurve()
    {
        if (SelectedGpu is null) return;
        var gpu = SelectedGpu;
        var points = MemTempFanPoints
            .OrderBy(p => p.TempC)
            .Select(p => (p.TempC, p.FanPct))
            .ToList();
        if (points.Count == 0) return;
        // T19: source selection — 1=single, 2=max(2), 3=auto→highest (temp_source=1).
        var picked = new List<int>();
        if (FanSourceCore) picked.Add(2);
        if (FanSourceHotspot) picked.Add(3);
        if (FanSourceMem) picked.Add(0);
        int tempSource, tempSource2 = -1;
        if (picked.Count == 0) tempSource = 1;                       // fallback: highest
        else if (picked.Count == 1) tempSource = picked[0];          // single source
        else if (picked.Count == 2) { tempSource = picked[0]; tempSource2 = picked[1]; }  // max of 2
        else tempSource = 1;                                         // 3 sources → auto-switch highest
        await Task.Run(() => gpu.ApplyMemTempFanCurve(points, tempSource, tempSource2));
    }

    // T15: reset the memory (MCLK) offset back to 0 (NVAPI tuner domain).
    [RelayCommand]
    public async Task ResetMemClockOffset()
    {
        if (SelectedGpu is null) return;
        var gpu = SelectedGpu;
        await Task.Run(() => gpu.ResetMclkOffset());
    }

    private CancellationTokenSource? _telemetryCts;

    private void StartTunerTelemetryPolling(GpuViewModel gpu)
    {
        _telemetryCts?.Cancel();
        _telemetryCts = new CancellationTokenSource();
        var ct = _telemetryCts.Token;

        _ = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1.0));
            while (await timer.WaitForNextTickAsync(ct))
            {
                string? json;
                try { json = await Task.Run(() => gpu.GetTunerTelemetryJson(), ct); }
                catch { json = null; }

                if (json is null)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => TelemAvailable = false);
                    continue;
                }

                try
                {
                    var d = JObject.Parse(json);
                    var clocks = d["clocks"];
                    var volt = d["volt_status"];
                    var tele = d["telemetry"];

                    double gpc = (double?)clocks?["GPC"]?["prog_mhz"] ?? 0;
                    double xbar = (double?)clocks?["XBAR"]?["prog_mhz"] ?? 0;
                    double sys = (double?)clocks?["SYS"]?["prog_mhz"] ?? 0;
                    double dram = (double?)clocks?["DRAM"]?["prog_mhz"] ?? 0;
                    double nvvdd = (double?)volt?["NVVDD"]?["rel_mv"] ?? 0;
                    double nvvddCurr = (double?)volt?["NVVDD"]?["curr_mv"] ?? 0;
                    double nvvddMax = (double?)volt?["NVVDD"]?["max_mv"] ?? 0;
                    double msvdd = (double?)volt?["MSVDD"]?["rel_mv"] ?? 0;
                    double msvddCurr = (double?)volt?["MSVDD"]?["curr_mv"] ?? 0;
                    double msvddMax = (double?)volt?["MSVDD"]?["max_mv"] ?? 0;
                    double gddr6x = (double?)tele?["gddr6x_c"] ?? 0;
                    double hotspot = (double?)tele?["hotspot_c"] ?? 0;
                    double tgp = (double?)tele?["tgp_w"] ?? 0;
                    double nvvddA = (double?)tele?["ch19_nvvdd_a"] ?? 0;
                    double msvddA = (double?)tele?["ch20_msvdd_a"] ?? 0;
                    // T19: live readout of tuner knob actuals (XBAR offset/ratio, MCLK offset, therm target).
                    double xbarOffKhz = (double?)d["clkdom_xbar"]?["freq_khz"] ?? 0;
                    double xbarRatioVal = (double?)d["clk_prop_xbar_ratio"]?["ratio"] ?? 0;
                    var memDeltasArr = d["client_vf"]?["mem_deltas_khz"] as JArray;
                    double mclkOffKhz = memDeltasArr is not null && memDeltasArr.Count > 0 ? (double?)memDeltasArr[memDeltasArr.Count - 1] ?? 0 : 0;
                    double thermC = (double?)d["therm_target_c"] ?? 0;
                    // T23: all thermal sensor slots (raw °C) — show every sensor found.
                    var sensorLines = new List<string>();
                    var rawArr = tele?["thermal_raw_c"] as JArray;
                    if (rawArr is not null)
                    {
                        for (int si = 0; si < rawArr.Count; si++)
                        {
                            double sv = (double?)rawArr[si] ?? 0;
                            if (sv <= 0) continue;
                            string sname = si switch
                            {
                                0 => "Kern",
                                1 => "Hotspot",
                                2 => "Kern (Alt-Sensor)",
                                3 => "Sensor #3",
                                4 => "Hotspot (Alt-Sensor)",
                                5 => "Sensor #5",
6 => "GDDR6X #1",
                                7 => "GDDR6X #2",
                                _ => $"Sensor #{si}",
                            };
                            sensorLines.Add($"{sname}: {sv:0.0} °C");
                        }
                    }

                    // T14 startup sync: seed the knob inputs from the LIVE values once,
                    // so the GUI starts from the actual current state (not defaults).
                    bool firstSync = !_knobsSyncedFromTelemetry;
                    double syncXbarOff = 0, syncMclkOff = 0, syncRatio = 0, syncTherm = 0;
                    uint syncPowerMw = 0;
                    if (firstSync)
                    {
                        syncXbarOff = (double?)d["clkdom_xbar"]?["freq_khz"] ?? 0;
                        var memDeltas = d["client_vf"]?["mem_deltas_khz"] as JArray;
                        // MCLK_vf = the LAST mem_deltas element (tuner's own readback, cf. print_status).
                        syncMclkOff = memDeltas is not null && memDeltas.Count > 0 ? (double?)memDeltas[memDeltas.Count - 1] ?? 0 : 0;
                        syncRatio = (double?)d["clk_prop_xbar_ratio"]?["ratio"] ?? 0;
                        syncTherm = (double?)d["therm_target_c"] ?? 0;
                        syncPowerMw = SelectedGpu?.LatestGpuMetrics?.PowerLimitCurrentMilliW ?? 0;
                    }

                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        TelemGpcMhz = gpc;
                        TelemXbarMhz = xbar;
                        TelemSysMhz = sys;
                        TelemDramMhz = dram;
                        TelemNvvddMv = nvvdd;
                        TelemNvvddCurrMv = nvvddCurr;
                        TelemNvvddMaxMv = nvvddMax;
                        TelemMsvddMv = msvdd;
                        TelemMsvddCurrMv = msvddCurr;
                        TelemMsvddMaxMv = msvddMax;
                        TelemGddr6xC = gddr6x;
                        TelemHotspotC = hotspot;
                        TelemTgpW = tgp;
                        TelemNvvddA = nvvddA;
                        TelemMsvddA = msvddA;
                        TelemXbarOffsetMhz = xbarOffKhz / 1000.0;
                        TelemXbarRatio = xbarRatioVal;
                        TelemMclkOffsetMhz = mclkOffKhz / 1000.0;
                        TelemThermTargetC = thermC;
                        TelemThermalSensorLines.Clear();
                        foreach (var sl in sensorLines) TelemThermalSensorLines.Add(sl);
                        TelemAvailable = true;

                        if (firstSync)
                        {
                            _knobsSyncedFromTelemetry = true;
                            if (syncXbarOff > 0) TunerXbarOffsetMhz = (int)(syncXbarOff / 1000.0);
                            if (syncMclkOff > 0) TunerMclkOffsetMhz = (int)(syncMclkOff / 1000.0);
                            if (syncRatio > 0) TunerXbarRatio = Math.Clamp(syncRatio, 0.95, 1.05);
                            if (syncTherm > 0) TunerThermTargetC = syncTherm;
                            if (nvvdd > 700) TunerNvvddTargetMv = nvvdd;
                            if (msvdd > 700) TunerMsvddTargetMv = msvdd;
                            if (syncPowerMw > 0 && !_powerLimitSynced)
                            {
                                _powerLimitSynced = true;
                                TunerCurrentPowerLimitMw = syncPowerMw;
                            }
                        }
                    });
                }
                catch
                {
                    await Dispatcher.UIThread.InvokeAsync(() => TelemAvailable = false);
                }
            }
        }, ct);
    }


    
    
    private GpuClockTune TunerCoreValueToClockTune()
    {
        GpuClockTune coreTune;
        switch (SelectedGpu?.Capabilities.CoreClockTuningMode)
        {
            case GpuClockTuningMode.ClockRange:
                coreTune = new GpuClockTune.ClockRange((uint)TunerCurrentCoreMinClock, (uint)TunerCurrentCoreOffset);
                break;
            
            case GpuClockTuningMode.Offset:
                coreTune = new GpuClockTune.Offset((int)TunerCurrentCoreOffset, GpuPState.GpuPstate0);
                break;
            
            default:
                throw new InvalidOperationException("Unknown clock tuning mode");
        }

        return coreTune;
    }
    
    private GpuClockTune TunerMemoryValueToClockTune()
    {
        GpuClockTune memTune;

        
        
        switch (SelectedGpu?.Capabilities.MemoryClockTuningMode)
        {
            case GpuClockTuningMode.ClockRange:
                memTune = new GpuClockTune.ClockRange((uint)TunerCurrentMemoryMinClock, (uint)TunerCurrentMemoryOffset);
                break;
            
            case GpuClockTuningMode.Offset:
                memTune = new GpuClockTune.Offset((int)TunerCurrentMemoryOffset, GpuPState.GpuPstate0);
                break;
            
            default:
                throw new InvalidOperationException("Unknown clock tuning mode");
        }
        return memTune;
    }
    
    private async Task OcProfileParameterApplyCommand(OcProfile? ocProfile)
    {
        if (SelectedGpu is null)
        {
            Log.Warning("No gpu selected!");
            return;
        }

        //check sudo password
        // if (!await RequestSudoPasswordDialogIfNeededAsync())
        //     return;
        
        // KillFanCurveProcessCommand();

        // if (Utils.Systemd.IsSystemdServiceRunning(_profilesServiceName))
        // {
        //     var box = MessageBoxManager.GetMessageBoxCustom(
        //         new MessageBoxCustomParams()
        //         {
        //             ButtonDefinitions = new List<ButtonDefinition>
        //             {
        //                 new ButtonDefinition { Name = "Cancel", IsDefault = true },
        //                 new ButtonDefinition { Name = "Apply and keep old fan profile" },
        //                 new ButtonDefinition { Name = "Stop service",  },
        //             },
        //             
        //             ContentTitle = $"{_profilesServiceName} detected!",
        //             ContentMessage = $"{_profilesServiceName} {Resources.MsgBoxBodyServiceConflict} 'sudo systemctl enable {_profilesServiceName}'",
        //             Topmost = true,
        //             CanResize = false,
        //             Icon = Icon.Warning,
        //             ShowInCenter = true,
        //             WindowDecorations = WindowDecorations.BorderOnly
        //         }
        //     );
        //
        //     var result = await box.ShowAsync();
        //
        //     switch (result)
        //     {
        //         case "Stop service":
        //             Utils.Systemd.StopSystemdService(_profilesServiceName);
        //             IsStartupProfileChecked = false;
        //             break;
        //         
        //         case "Apply and keep old fan profile":
        //             break;
        //         
        //         default:
        //             return;
        //
        //     }
        // }
        
        ocProfile?.Apply(SelectedGpu);
        _autoApplyProfileLoaded = true;
        
    }

    

    bool CanOcProfileApplyCommand()
    {
        return SelectedGpu != null;
    }
    
    public static async Task<bool> FanApplyButtonClick(uint speed)
    {
        // if (SelectedGpuFan is null || SelectedGpu is null) return false;
        //
        // //check sudo password
        // if (!await RequestSudoPasswordDialogIfNeededAsync())
        //     return false;
        //
        //
        // switch (_selectedFanRadioButton)
        // {
        //     case 0:
        //         return SelectedGpu.ApplyAutoSpeedToAllFans();
        //     case 1:
        //         return SelectedGpu.ApplySpeedToAllFans(speed);
        //     default:
        //         return false;
        // }
        return true;

    }

    public void FanRadioButtonClicked(uint id)
    {
        //0: auto, 1: manual, 2:curve

        _selectedFanRadioButton = id;
        
    }
    
    public static void SelectGpu(uint id)
    {
        
    }

    public async Task LoadedEvent(bool isDesignMode)
    {
        if (!isDesignMode)
            await ShowDependenciesMsgbox(await CheckDependencies());
        
        //convert loaded gpus to gpuviewmodel
        
        
        
        if (SelectedGpu is null && AvailableGpus.Any())
            SelectedGpu = AvailableGpus.First();
        
        await CheckAndApplyAutoApplyProfile();
    }

    private void InitGpus()
    {
        if (Program.GpuService?.GpuList is null)
            return;
        
        foreach (var gpu in Program.GpuService.GpuList)
        {
            AvailableGpus.Add(new GpuViewModel(gpu));
        }
    }
    


    /// <summary>
    /// Check nvidia drivers and cli tool
    /// </summary>
    /// <returns>0: success, 1: no compatible gpus found, 2: nvidia driver version less than 555, 3: daemon not running </returns>
    private async Task<ushort> CheckDependencies()
    {
        //check compatible gpus

        if (Program.GpuService is null || AvailableGpus.Count == 0)
        {
            return 1;
        }


        //check cli tool
        // var clicmd = Utils.General.RunCliCommand("snvctl", "-d", true,false,true);
        // if (clicmd is null || clicmd.ExitCode != 0)
        //     return 3;
        return !File.Exists("/run/slimit-grpc.sock") ? (ushort)3 : (ushort)0;
    }

    public static async Task ShowDependenciesMsgbox(ushort errCode)
    {
        
        switch (errCode)
        {
            case 0:
                return;
            case 1:

                var box = MessageBoxManager.GetMessageBoxStandard(Resources.MsgBoxTitleDependencyNoGpusFound,
                    Resources.MsgBoxBodyDependencyNoGpusFound, ButtonEnum.Ok, Icon.Error);
                
                await box.ShowAsync();
                // Environment.Exit(1);
                break;
            case 2:
                box = MessageBoxManager.GetMessageBoxStandard(Resources.MsgBoxTitleDependencyDriverOutdated,
                    Resources.MsgBoxBodyDependencyDriverOutdated, ButtonEnum.Ok, Icon.Warning);

                await box.ShowAsync();
                break;
            case 3:
                box = MessageBoxManager.GetMessageBoxStandard(Resources.MsgBoxTitleDependencyDaemonMissingOrNotRunning,
                    Resources.MsgBoxBodyDependencyDaemonMissingOrNotRunning, ButtonEnum.Ok, Icon.Warning);

                await box.ShowAsync();
                Environment.Exit(1);
                break;
        }
    }

    private static GpuClockTune GetDefaultTune(GpuClockTuningMode tuningMode,uint clockMinMhz = 0, uint clockMaxMhz = 0)
    {
        switch (tuningMode)
        {
            case GpuClockTuningMode.ClockRange:
                return new GpuClockTune.ClockRange(clockMinMhz, clockMaxMhz);
            default:
            case GpuClockTuningMode.Offset:
                return new GpuClockTune.Offset(0, GpuPState.GpuPstate0);
            case GpuClockTuningMode.Overdrive:
                return new GpuClockTune.Overdrive(0);
            
        }
    }

    public void Dispose()
    {
        SelectedGpu?.Dispose();
        _sudoPasswordDialogClosed.Dispose();
        OpenFanCurveEditorCommand.Dispose();
        GC.SuppressFinalize(this);
    }

    public async Task OnWindowSizeChanged(Size newSize)
    {
        if (SelectedGpu is null)
            return;
        
        if (!SelectedGpu.ShortDisplayNameMode && newSize.Width <= gpuSelectorCompactModeBreakpointPx)
            SelectedGpu.SetShortDisplayNameMode();
        
        if (SelectedGpu.ShortDisplayNameMode && newSize.Width > gpuSelectorCompactModeBreakpointPx)
            SelectedGpu.SetLongDisplayNameMode();
    }
}
