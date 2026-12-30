using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace SLimit.Gui.Converters;

/// <summary>
/// T18: null-safe numeric binding for NumericUpDown. Empty text yields a null
/// Value; without this converter the null -> int/uint/double conversion fails
/// and the binding errors ("Fehler", everything vanishes). With it, empty
/// input becomes 0 and the UI stays alive — everything remains visible.
/// Type-aware: returns the zero of the target type (decimal for
/// NumericUpDown.Value, int/double for VM properties).
/// </summary>
public class EmptyNumericConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value ?? Zero(targetType);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value ?? Zero(targetType);

    private static object Zero(Type targetType)
    {
        if (targetType == typeof(decimal)) return 0m;
        if (targetType == typeof(double)) return 0.0;
        if (targetType == typeof(float)) return 0f;
        if (targetType == typeof(long)) return 0L;
        if (targetType == typeof(uint)) return 0u;
        if (targetType == typeof(ulong)) return 0ul;
        if (targetType == typeof(short)) return (short)0;
        if (targetType == typeof(ushort)) return (ushort)0;
        if (targetType == typeof(byte)) return (byte)0;
        if (targetType == typeof(sbyte)) return (sbyte)0;
        return 0; // int
    }
}