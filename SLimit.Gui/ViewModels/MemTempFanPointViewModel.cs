using CommunityToolkit.Mvvm.ComponentModel;

namespace SLimit.Gui.ViewModels;

/// <summary>
/// T15: one point of the memory-temperature fan curve (temp in C -> fan speed %).
/// Used by the user-friendly mem-temp fan editor in the main window.
/// </summary>
public partial class MemTempFanPointViewModel : ObservableObject
{
    [ObservableProperty] private uint _tempC;
    [ObservableProperty] private uint _fanPct;

    public MemTempFanPointViewModel(uint tempC = 0, uint fanPct = 0)
    {
        _tempC = tempC;
        _fanPct = fanPct;
    }
}