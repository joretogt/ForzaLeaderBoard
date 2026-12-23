using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Input;

namespace ForzaLeaderBoard.App.Infrastructure;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

public sealed class RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null) : ICommand
{
    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute == null ? null : _ => canExecute()) { }

    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => execute(parameter);
}

public static class LapTimeFormat
{
    /// <summary>83.456 -> "1:23.456"</summary>
    public static string Format(double? seconds)
    {
        if (seconds is not { } s || s <= 0 || double.IsNaN(s)) return "–:––.–––";
        // Work in whole milliseconds: TimeSpan.FromSeconds truncates ticks, so
        // 8.883 (stored as 8.88299999…) would otherwise print as 8.882.
        long total = (long)Math.Round(s * 1000, MidpointRounding.AwayFromZero);
        long ms = total % 1000, sec = total / 1000 % 60, min = total / 60_000 % 60, hours = total / 3_600_000;
        return hours > 0
            ? $"{hours}:{min:00}:{sec:00}.{ms:000}"
            : $"{total / 60_000}:{sec:00}.{ms:000}";
    }

    public static string FormatGap(double gap) =>
        gap <= 0.0005 ? "" : $"+{gap.ToString("0.000", CultureInfo.InvariantCulture)}";
}

public sealed class LapTimeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        LapTimeFormat.Format(value as double? ?? (value is float f ? f : null));

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
