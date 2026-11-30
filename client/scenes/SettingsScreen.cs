using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class SettingsScreen(NesCore core, System.Action back) : Control
{
    private static readonly (string Title, string Description, string Action)[] Items =
    [
        ("Arcadary service", "Brings pictures and videos for your games. Your device looks each game up by a checksum of its data, never the file or its name. The service is anonymous: no account, and it does not store your IP address. Without it, games still play.", "Switch"),
        ("Share anonymous usage data", "Helps us see which features are used and where the launcher fails: counts and error reports only, with no account, IP address, file names or checksums. Off unless you turn it on.", "Switch"),
        ("Start automatically", "Start the Add games session when Arcadary launches so you can connect from a browser.", "Switch"),
        ("Licences", "Read the licences for Arcadary and the software it includes.", "Open"),
        ("Exit Arcadary", "Closes Arcadary immediately.", "Exit"),
    ];

    private readonly VBoxContainer _settings = Stack(0);
    private readonly Button[] _rows = new Button[Items.Length];
    private readonly ToggleIndicator _service = new();
    private readonly ToggleIndicator _usage = new();
    private readonly ToggleIndicator _autoStart = new();
    private LicencesScreen? _licences;
    private Button _licencesRow = null!;
    private Label _heading = null!, _description = null!, _hint = null!, _error = null!;
    private bool _saving;

    public override void _Ready()
    {
        AddChild(_settings);
        _settings.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _settings.AddChild(Bar(Text("Settings", 30, bold: true), footer: false));

        var inset = Inset(48, 24);
        inset.SizeFlagsVertical = SizeFlags.ExpandFill;
        _settings.AddChild(inset);
        var body = Row(24);
        inset.AddChild(body);
        var list = Stack(6);
        list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        body.AddChild(list);
        body.AddChild(new ColorRect { Color = LineColor, CustomMinimumSize = new Vector2(1, 0) });
        var explanation = Stack(8);
        explanation.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        body.AddChild(explanation);
        _heading = Paragraph("", 24, bold: true);
        _description = Paragraph("", 19, QuietColor);
        explanation.AddChild(_heading);
        explanation.AddChild(_description);

        _rows[0] = AddRow(list, 0, () => _ = ToggleServiceAsync(), _service.Track);
        _rows[1] = AddRow(list, 1, ToggleUsage, _usage.Track);
        _rows[2] = AddRow(list, 2, ToggleAutoStart, _autoStart.Track);
        _rows[3] = _licencesRow = AddRow(list, 3, OpenLicences);
        _rows[4] = AddRow(list, 4, () => GetTree().Quit());
        SetVerticalFocus(_rows);

        _error = Text("", 16, ErrorColor);
        _hint = Text("", 16, QuietColor);
        _settings.AddChild(HintBar(_hint, _error));
    }

    internal void Open()
    {
        _error.Text = "";
        RefreshSwitches();
        Show();
        _rows[0].GrabFocus();
    }

    internal void RefreshSwitches()
    {
        try
        {
            _service.Set(core.CatalogConsent is true);
            _usage.Set(core.ShareAnonymousUsageData);
            _autoStart.Set(core.StartAddGamesAutomatically);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning(error.Message);
            _error.Text = "Could not read settings.";
        }
    }

    internal bool HandleInput(InputEvent input)
    {
        if (_licences is { Visible: true })
            return _licences.HandleInput(input);
        if (!IsShortcut(input, JoyButton.B, Key.Escape))
            return false;

        Hide();
        back();
        return true;
    }

    private Button AddRow(VBoxContainer list, int index, System.Action pressed, Control? indicator = null)
    {
        var content = Row(16);
        var title = Text(Items[index].Title, 21);
        title.VerticalAlignment = VerticalAlignment.Center;
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        content.AddChild(title);
        if (indicator is not null)
            content.AddChild(indicator);
        var button = ListButton(content, 62, pressed);
        button.AccessibilityName = Items[index].Title;
        button.FocusEntered += () => DescribeRow(index);
        list.AddChild(button);
        return button;
    }

    private void DescribeRow(int index)
    {
        var item = Items[index];
        _heading.Text = item.Title;
        _description.Text = item.Description;
        _hint.Text = $"A {item.Action}     B Back";
    }

    private async Task ToggleServiceAsync()
    {
        if (_saving)
            return;
        _saving = true;
        try
        {
            bool enabled = core.CatalogConsent is not true;
            await core.SetCatalogConsentAsync(enabled);
            _service.Set(enabled);
            _error.Text = "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { SaveFailed(error); }
        finally { _saving = false; }
    }

    private void ToggleUsage()
    {
        try
        {
            bool enabled = !core.ShareAnonymousUsageData;
            core.ShareAnonymousUsageData = enabled;
            _usage.Set(enabled);
            _error.Text = "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { SaveFailed(error); }
    }

    private void ToggleAutoStart()
    {
        try
        {
            bool enabled = !core.StartAddGamesAutomatically;
            core.StartAddGamesAutomatically = enabled;
            _autoStart.Set(enabled);
            _error.Text = "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { SaveFailed(error); }
    }

    private void SaveFailed(Exception error)
    {
        GD.PushWarning(error.Message);
        _error.Text = "Could not save settings.";
    }

    private void OpenLicences()
    {
        // Built on first use: the licence texts are large and most players never open them.
        if (_licences is null)
        {
            var version = Engine.GetVersionInfo()["string"].AsString();
            _licences = new LicencesScreen(core.GetLicences(version, EngineNotice()), ShowSettings) { Name = "LicencesScreen" };
            AddChild(_licences);
            _licences.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        }
        _settings.Hide();
        _licences.Open();
    }

    private void ShowSettings()
    {
        _settings.Show();
        _licencesRow.GrabFocus();
    }

    // Godot's licence plus the copyright and licences of the third-party parts it embeds, such as its fonts.
    private static string EngineNotice()
    {
        var text = new System.Text.StringBuilder(Engine.GetLicenseText());
        foreach (var component in Engine.GetCopyrightInfo())
        {
            text.Append($"\n\n{component["name"]}");
            foreach (var part in component["parts"].AsGodotArray<Godot.Collections.Dictionary>())
                text.Append($"\n{string.Join("\n", part["copyright"].AsStringArray())}\nLicence: {part["license"]}");
        }
        foreach (var (name, licence) in Engine.GetLicenseInfo())
            text.Append($"\n\n{name}\n\n{licence}");
        return text.ToString();
    }

    private sealed class ToggleIndicator
    {
        private readonly StyleBoxFlat _style = Rounded(LineColor, 15);
        private readonly Panel _knob = new() { Size = new Vector2(22, 22), MouseFilter = MouseFilterEnum.Ignore };
        internal Panel Track { get; } = new()
        {
            CustomMinimumSize = new Vector2(54, 30),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            MouseFilter = MouseFilterEnum.Ignore,
        };

        internal ToggleIndicator()
        {
            Track.AddThemeStyleboxOverride("panel", _style);
            _knob.AddThemeStyleboxOverride("panel", Rounded(new Color("#f5f5f5"), 11));
            Track.AddChild(_knob);
            Set(false);
        }

        internal void Set(bool enabled)
        {
            _style.BgColor = enabled ? new Color("#515151") : LineColor;
            _knob.Position = new Vector2(enabled ? 28 : 4, 4);
        }

        private static StyleBoxFlat Rounded(Color color, int radius)
        {
            var style = new StyleBoxFlat { BgColor = color };
            style.SetCornerRadiusAll(radius);
            return style;
        }
    }
}
