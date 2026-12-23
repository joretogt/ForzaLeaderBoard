using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ForzaLeaderBoard.App.Dialogs;
using ForzaLeaderBoard.App.Infrastructure;
using ForzaLeaderBoard.App.ViewModels;
using ForzaLeaderBoard.Core.Catalog;
using Microsoft.Win32;

namespace ForzaLeaderBoard.App;

public partial class MainWindow : Window, IDialogService
{
    public MainWindow()
    {
        InitializeComponent();
    }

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
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement((DataGrid)sender, d) is DataGridRow row
            && row.Item is LeaderboardEntry entry)
            Vm.ShowEntryInOtherViewCommand.Execute(entry);
    }

    private void OnRenameEntryCar(object sender, RoutedEventArgs e)
    {
        if (Vm.SelectedEntry is { } entry)
            Vm.RenameCarOrdinal(entry.CarOrdinal);
    }

    // ───────────── IDialogService ─────────────

    public (string Venue, string Layout)? EditTrackName(TrackInfo track)
    {
        var dlg = new FieldsDialog($"Name track ordinal {track.Ordinal}",
            "Names are stored locally and override the built-in list.",
            [("Venue", track.IsKnown ? track.Venue : ""), ("Layout", track.IsKnown ? track.Layout : "")]) { Owner = this };
        if (dlg.ShowDialog() != true) return null;
        var v = dlg.Values;
        if (string.IsNullOrWhiteSpace(v[0]) || string.IsNullOrWhiteSpace(v[1])) return null;
        return (v[0].Trim(), v[1].Trim());
    }

    public (int? Year, string Make, string Model)? EditCarName(CarInfo car)
    {
        var dlg = new FieldsDialog($"Name car ordinal {car.Ordinal}",
            "Names are stored locally and override the built-in list.",
            [("Year", car.Year?.ToString(CultureInfo.InvariantCulture) ?? ""),
             ("Make", car.IsKnown ? car.Make : ""),
             ("Model", car.IsKnown ? car.Model : "")]) { Owner = this };
        if (dlg.ShowDialog() != true) return null;
        var v = dlg.Values;
        if (string.IsNullOrWhiteSpace(v[1]) && string.IsNullOrWhiteSpace(v[2])) return null;
        int? year = int.TryParse(v[0], out var y) ? y : null;
        return (year, v[1].Trim(), v[2].Trim());
    }

    public bool Confirm(string message) =>
        MessageBox.Show(this, message, "Forza Leaderboard", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public string? PickSaveFile(string defaultName, string filter)
    {
        var dlg = new SaveFileDialog { FileName = defaultName, Filter = filter };
        return dlg.ShowDialog(this) == true ? dlg.FileName : null;
    }

    public string? PickFolder(string title, string initialFolder)
    {
        var dlg = new OpenFolderDialog { Title = title };
        if (System.IO.Directory.Exists(initialFolder)) dlg.InitialDirectory = initialFolder;
        return dlg.ShowDialog(this) == true ? dlg.FolderName : null;
    }

    public void ShowInfo(string message) =>
        MessageBox.Show(this, message, "Forza Leaderboard", MessageBoxButton.OK, MessageBoxImage.Information);

    public bool EditSettings(AppSettings settings) =>
        new SettingsDialog(settings) { Owner = this }.ShowDialog() == true;

    public void ShowError(string message) =>
        MessageBox.Show(this, message, "Forza Leaderboard", MessageBoxButton.OK, MessageBoxImage.Warning);

    public void OpenFolder(string path) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
}
