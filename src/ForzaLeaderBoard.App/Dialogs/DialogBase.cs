using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ForzaLeaderBoard.App.Infrastructure;

namespace ForzaLeaderBoard.App.Dialogs;

/// <summary>Small themed modal window with a title, body and Save/Cancel.</summary>
public abstract class DialogBase : Window
{
    private readonly StackPanel _body = new() { Margin = new Thickness(0, 14, 0, 0) };

    protected DialogBase(string title, string? subtitle)
    {
        Title = title;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Icon = Application.Current.MainWindow?.Icon;
        Background = Res<Brush>("Panel");
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;

        // Title on top, buttons at the bottom, the fields in between scroll if the screen is too small.
        MaxHeight = SystemParameters.WorkArea.Height;
        var root = new DockPanel { Margin = new Thickness(20), LastChildFill = true };
        var header = new StackPanel();
        header.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold });
        if (subtitle != null) header.Children.Add(MutedText(subtitle, top: 4));
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0) };
        var ok = new Button { Content = "Save", IsDefault = true, Style = Res<Style>("PrimaryButton"), MinWidth = 80 };
        ok.Click += (_, _) => { if (Validate()) DialogResult = true; };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0), Children = { cancel, ok },
        };
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(new ScrollViewer { Content = _body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;
    }

    protected static T Res<T>(string key) => (T)Application.Current.FindResource(key);

    private static TextBlock MutedText(string text, double top) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0), Style = Res<Style>("MutedText"),
    };

    protected virtual bool Validate() => true;

    protected TextBox AddField(string label, string value)
    {
        _body.Children.Add(new TextBlock { Text = label.ToUpperInvariant(), Style = Res<Style>("Label"), Margin = new Thickness(0, 6, 0, 4) });
        return AddElement(new TextBox { Text = value });
    }

    protected CheckBox AddCheck(string label, bool value) =>
        AddElement(new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(0, 12, 0, 0), Foreground = Res<Brush>("Text") });

    protected void AddNote(string text) => AddElement(MutedText(text, top: 12));

    protected T AddElement<T>(T element) where T : UIElement
    {
        _body.Children.Add(element);
        return element;
    }

    protected bool TryPort(TextBox tb, string what, out int port)
    {
        if (int.TryParse(tb.Text, NumberStyles.None, CultureInfo.InvariantCulture, out port) && port is > 0 and < 65536)
            return true;
        MessageBox.Show(this, $"{what} must be a number between 1 and 65535.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        tb.Focus();
        return false;
    }
}

public sealed class FieldsDialog : DialogBase
{
    private readonly List<TextBox> _boxes;

    public FieldsDialog(string title, string subtitle, IEnumerable<(string Label, string Value)> fields) : base(title, subtitle)
    {
        _boxes = fields.Select(f => AddField(f.Label, f.Value)).ToList();
        Loaded += (_, _) =>
        {
            if (_boxes.FirstOrDefault() is not { } first) return;
            first.Focus();
            first.SelectAll();
        };
    }

    public string[] Values => _boxes.Select(b => b.Text).ToArray();
}

public sealed class SettingsDialog : DialogBase
{
    private readonly AppSettings _settings;
    private readonly TextBox _port, _fwdHost, _fwdPort, _lapsToKeep;
    private readonly CheckBox _fwd, _closeWithGame;

    public SettingsDialog(AppSettings settings)
        : base("Settings", "In Forza Motorsport go to Settings → Gameplay & HUD → scroll to UDP Race Telemetry. Turn Data Out on, set the IP address to 127.0.0.1 and the port to the one below.")
    {
        _settings = settings;
        _port = AddField("Listen port (Data Out IP Port in game)", settings.ListenPort.ToString(CultureInfo.InvariantCulture));
        _fwd = AddCheck("Forward packets to another app (e.g. SimHub, a dashboard)", settings.ForwardEnabled);
        _fwdHost = AddField("Forward to IP", settings.ForwardHost);
        _fwdPort = AddField("Forward to port", settings.ForwardPort.ToString(CultureInfo.InvariantCulture));
        _lapsToKeep = AddField("Laps kept per car and track (0 = keep all)", settings.LapsToKeep.ToString(CultureInfo.InvariantCulture));
        AddNote("The fastest lap is always kept; beyond the limit the oldest laps (and their telemetry) are deleted.");
        AddSteamLaunchSection();
        _closeWithGame = AddCheck("Close the leaderboard when the game exits", settings.CloseWithGame);
        AddNote("If unticked, the leaderboard stays open after you quit the game. It reopens itself outside " +
                "Steam, so Steam shows the game as stopped.");
        AddNote($"Data is stored in {AppSettings.DataFolder}");
        AddNote($"Forza Leaderboard {App.Version}");
    }

    private void AddSteamLaunchSection()
    {
        var option = App.SteamLaunchOption;
        var box = AddField("Auto start with Forza (Steam launch option)", option);
        box.IsReadOnly = true;
        box.TextWrapping = TextWrapping.Wrap;
        box.FontFamily = Res<FontFamily>("MonoFont");
        box.FontSize = 11.5;

        var copy = AddElement(new Button { Content = "Copy", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(12, 3, 12, 3) });
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(option); copy.Content = "Copied ✓"; }
            catch (System.Runtime.InteropServices.ExternalException) { copy.Content = "Clipboard busy – try again"; }
        };

        AddNote("In Steam: right-click Forza Motorsport → Properties → General → Launch Options, and paste this. " +
                "The leaderboard then opens (minimized) when the game starts. Clear the field to undo.");

        var path = Environment.ProcessPath ?? "";
        if (path.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase) || path.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase))
            AddNote("⚠ This copy runs from a build folder that gets overwritten on rebuild. Use the published " +
                    "ForzaLeaderBoard.exe (or wherever you keep it) and copy the option from there.");
    }

    protected override bool Validate()
    {
        if (!TryPort(_port, "Listen port", out var port)) return false;
        int fwdPort = _settings.ForwardPort;
        bool forward = _fwd.IsChecked == true;
        if (forward && !TryPort(_fwdPort, "Forward port", out fwdPort)) return false;
        if (!int.TryParse(_lapsToKeep.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var keep) || keep > 100_000)
        {
            MessageBox.Show(this, "Laps kept must be a whole number (0 keeps all laps).", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            _lapsToKeep.Focus();
            return false;
        }
        _settings.LapsToKeep = keep;
        _settings.ListenPort = port;
        _settings.ForwardEnabled = forward;
        _settings.ForwardHost = _fwdHost.Text.Trim();
        _settings.ForwardPort = fwdPort;
        _settings.CloseWithGame = _closeWithGame.IsChecked == true;
        return true;
    }
}
