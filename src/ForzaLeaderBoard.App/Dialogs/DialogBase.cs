using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ForzaLeaderBoard.App.Infrastructure;

namespace ForzaLeaderBoard.App.Dialogs;

/// <summary>Small themed modal window with a title, body and OK/Cancel.</summary>
public abstract class DialogBase : Window
{
    private readonly StackPanel _body = new();

    protected DialogBase(string title, string? subtitle)
    {
        Title = title;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Icon = Application.Current.MainWindow?.Icon;
        Background = (Brush)Application.Current.FindResource("Panel");
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;

        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold });
        if (subtitle != null)
            root.Children.Add(new TextBlock
            {
                Text = subtitle, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
                Style = (Style)Application.Current.FindResource("MutedText"),
            });
        _body.Margin = new Thickness(0, 14, 0, 0);
        root.Children.Add(_body);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var ok = new Button { Content = "Save", IsDefault = true, Style = (Style)Application.Current.FindResource("PrimaryButton"), MinWidth = 80 };
        ok.Click += (_, _) => { if (Validate()) DialogResult = true; };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, Margin = new Thickness(0, 0, 8, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        Content = root;
    }

    protected virtual bool Validate() => true;

    protected TextBox AddField(string label, string value)
    {
        _body.Children.Add(new TextBlock { Text = label.ToUpperInvariant(), Style = (Style)Application.Current.FindResource("Label"), Margin = new Thickness(0, 6, 0, 4) });
        var tb = new TextBox { Text = value };
        _body.Children.Add(tb);
        return tb;
    }

    protected CheckBox AddCheck(string label, bool value)
    {
        var cb = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(0, 12, 0, 0), Foreground = (Brush)Application.Current.FindResource("Text") };
        _body.Children.Add(cb);
        return cb;
    }

    protected void AddNote(string text) =>
        _body.Children.Add(new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0),
            Style = (Style)Application.Current.FindResource("MutedText"),
        });

    protected void AddElement(UIElement element) => _body.Children.Add(element);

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
    private readonly List<TextBox> _boxes = [];

    public FieldsDialog(string title, string subtitle, IEnumerable<(string Label, string Value)> fields) : base(title, subtitle)
    {
        foreach (var (label, value) in fields) _boxes.Add(AddField(label, value));
        Loaded += (_, _) => { _boxes.FirstOrDefault()?.Focus(); _boxes.FirstOrDefault()?.SelectAll(); };
    }

    public string[] Values => _boxes.Select(b => b.Text).ToArray();
}

public sealed class SettingsDialog : DialogBase
{
    private readonly AppSettings _settings;
    private readonly TextBox _port, _fwdHost, _fwdPort;
    private readonly CheckBox _fwd;

    public SettingsDialog(AppSettings settings)
        : base("Settings", "In Forza Motorsport go to Settings → Gameplay & HUD → scroll to UDP Race Telemetry. Turn Data Out on, set the IP address to 127.0.0.1 and the port to the one below.")
    {
        _settings = settings;
        _port = AddField("Listen port (Data Out IP Port in game)", settings.ListenPort.ToString(CultureInfo.InvariantCulture));
        _fwd = AddCheck("Forward packets to another app (e.g. SimHub, a dashboard)", settings.ForwardEnabled);
        _fwdHost = AddField("Forward to IP", settings.ForwardHost);
        _fwdPort = AddField("Forward to port", settings.ForwardPort.ToString(CultureInfo.InvariantCulture));
        AddSteamLaunchSection();
        AddNote($"Data is stored in {AppSettings.DataFolder}");
    }

    private void AddSteamLaunchSection()
    {
        var option = App.SteamLaunchOption;
        var box = AddField("Auto start with Forza (Steam launch option)", option);
        box.IsReadOnly = true;
        box.TextWrapping = TextWrapping.Wrap;
        box.FontFamily = (FontFamily)Application.Current.FindResource("MonoFont");
        box.FontSize = 11.5;

        var copy = new Button { Content = "Copy", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(12, 3, 12, 3) };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(option); copy.Content = "Copied ✓"; }
            catch (System.Runtime.InteropServices.ExternalException) { copy.Content = "Clipboard busy – try again"; }
        };
        AddElement(copy);

        AddNote("In Steam: right-click Forza Motorsport → Properties → General → Launch Options, and paste this. " +
                "The leaderboard then opens (minimized) when the game starts and closes when it exits. Clear the field to undo.");

        var path = Environment.ProcessPath ?? "";
        if (path.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase) || path.Contains(@"\bin\Release\", StringComparison.OrdinalIgnoreCase))
            AddNote("⚠ This copy runs from a build folder that gets overwritten on rebuild. Use the published " +
                    "ForzaLeaderBoard.exe (or wherever you keep it) and copy the option from there.");
    }

    protected override bool Validate()
    {
        if (!TryPort(_port, "Listen port", out var port)) return false;
        int fwdPort = _settings.ForwardPort;
        if (_fwd.IsChecked == true && !TryPort(_fwdPort, "Forward port", out fwdPort)) return false;
        _settings.ListenPort = port;
        _settings.ForwardEnabled = _fwd.IsChecked == true;
        _settings.ForwardHost = _fwdHost.Text.Trim();
        _settings.ForwardPort = fwdPort;
        return true;
    }
}
