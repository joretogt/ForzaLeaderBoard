using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ForzaLeaderBoard.App.Compare;
using ForzaLeaderBoard.App.Dialogs;
using ForzaLeaderBoard.App.Infrastructure;
using ForzaLeaderBoard.App.ViewModels;
using ForzaLeaderBoard.Core.Catalog;
using Microsoft.Win32;

namespace ForzaLeaderBoard.App;

public partial class MainWindow : Window, IDialogService
{
    public MainWindow() => InitializeComponent();

    private MainViewModel Vm => (MainViewModel)DataContext;

    private void OnTreeSelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        // Venue rows just group layouts; selecting one expands it instead of clearing the board.
        if (e.NewValue is LayoutNode layout)
            Vm.SelectedLayout = layout;
        else if (e.NewValue is VenueNode venue)
            venue.IsExpanded = true;
    }

    private void OnEntryDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement((DataGrid)sender, d) is DataGridRow row)
            Vm.ShowEntryInOtherViewCommand.Execute(row.Item);
    }

    private void OnLapHistorySelectionChanged(object sender, SelectionChangedEventArgs e) =>
        Vm.SetSelectedLaps(((DataGrid)sender).SelectedItems.OfType<LapHistoryItem>());

    private void OnRenameEntryCar(object sender, RoutedEventArgs e)
    {
        if (Vm.SelectedEntry is { } entry)
            Vm.RenameCarOrdinal(entry.CarOrdinal);
    }

    // ───────────── IDialogService ─────────────

    public (string Venue, string Layout)? EditTrackName(TrackInfo track)
    {
        var v = AskFields($"Name track ordinal {track.Ordinal}",
            ("Venue", track.IsKnown ? track.Venue : ""), ("Layout", track.IsKnown ? track.Layout : ""));
        if (v == null || string.IsNullOrWhiteSpace(v[0]) || string.IsNullOrWhiteSpace(v[1])) return null;
        return (v[0], v[1]);
    }

    public (int? Year, string Make, string Model)? EditCarName(CarInfo car)
    {
        var v = AskFields($"Name car ordinal {car.Ordinal}",
            ("Year", car.Year?.ToString(CultureInfo.InvariantCulture) ?? ""),
            ("Make", car.IsKnown ? car.Make : ""),
            ("Model", car.IsKnown ? car.Model : ""));
        if (v == null || (v[1].Length == 0 && v[2].Length == 0)) return null;
        return (int.TryParse(v[0], out var y) ? y : null, v[1], v[2]);
    }

    /// <summary>Shows a name dialog; returns the trimmed values, or null if cancelled.</summary>
    private string[]? AskFields(string title, params (string Label, string Value)[] fields)
    {
        var dlg = new FieldsDialog(title, "Names are stored locally and override the built-in list.", fields) { Owner = this };
        return dlg.ShowDialog() == true ? dlg.Values.Select(s => s.Trim()).ToArray() : null;
    }

    public bool Confirm(string message) =>
        Show(message, MessageBoxImage.Question, MessageBoxButton.YesNo) == MessageBoxResult.Yes;

    public void ShowInfo(string message) => Show(message, MessageBoxImage.Information);

    public void ShowError(string message) => Show(message, MessageBoxImage.Warning);

    private MessageBoxResult Show(string message, MessageBoxImage icon, MessageBoxButton buttons = MessageBoxButton.OK) =>
        MessageBox.Show(this, message, "Forza Leaderboard", buttons, icon);

    public string? PickSaveFile(string defaultName, string filter)
    {
        var dlg = new SaveFileDialog { FileName = defaultName, Filter = filter };
        return dlg.ShowDialog(this) == true ? dlg.FileName : null;
    }

    public string? PickFolder(string title, string initialFolder)
    {
        var dlg = new OpenFolderDialog { Title = title };
        if (Directory.Exists(initialFolder)) dlg.InitialDirectory = initialFolder;
        return dlg.ShowDialog(this) == true ? dlg.FolderName : null;
    }

    public bool EditSettings(AppSettings settings) =>
        new SettingsDialog(settings) { Owner = this }.ShowDialog() == true;

    public void ShowCompare(CompareRequest request) =>
        new CompareWindow(request) { Owner = this }.Show();

    public void OpenFolder(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
}
