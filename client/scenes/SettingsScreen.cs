using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class SettingsScreen(NesCore core, System.Action back) : Control
{
    private static readonly (string Title, string Description, string Action)[] Items =
    [
        ("Arcadary service", "Brings pictures and videos for your games. Your device looks each game up by a checksum of its data, never the file or its name. There is no account. The service and its CDN see your IP address with each lookup, but the service does not log it. Without it, games still play.", "Switch"),
        ("Share anonymous usage data", "Helps us see which features are used and where the launcher fails: counts and error reports only, with no account, IP address, file names or checksums. Off unless you turn it on.", "Switch"),
        ("Compress game files", "Saves space on new cartridge imports. Use Disk usage to compress games already in your library.", "Switch"),
        ("Disk usage", "Shows where Arcadary's space goes: games per system, saves, and the videos and pictures downloaded from the Arcadary service, which you can clear.", "Open"),
        ("Licences", "Read the licences for Arcadary and the software it includes.", "Open"),
        ("Exit Arcadary", "Closes Arcadary immediately.", "Exit"),
    ];

    private readonly VBoxContainer _settings = Stack(0);
    private readonly Button[] _rows = new Button[Items.Length];
    private readonly ToggleIndicator _service = new();
    private readonly ToggleIndicator _usage = new();
    private readonly ToggleIndicator _compression = new();
    private DiskUsageScreen _diskUsage = null!;
    private Button _diskUsageRow = null!;
    private LicencesScreen? _licences;
    private Button _licencesRow = null!;
    private readonly HBoxContainer _hint = Hints();
    private Label _heading = null!, _description = null!, _error = null!;
    private bool _saving;
    private const string ReadFailed = "Could not read settings.";

    public override void _Ready()
    {
        AddChild(_settings);
        _settings.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _settings.AddChild(Panel(Text("Settings", 39, bold: true), new StyleBoxEmpty(), PageSideInset, 21));

        var inset = Inset(PageSideInset, 0);
        inset.SizeFlagsVertical = SizeFlags.ExpandFill;
        _settings.AddChild(inset);
        var body = Row(34);
        inset.AddChild(body);
        var list = Stack(6);
        list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        list.SizeFlagsStretchRatio = 1.65f;
        body.AddChild(list);
        var explanation = Stack(8);
        var help = Panel(explanation, new StyleBoxFlat { DrawCenter = false, BorderWidthLeft = 1, BorderColor = LineColor }, 27, 8);
        help.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        help.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        body.AddChild(help);
        _heading = Paragraph("", 17, bold: true);
        _description = Paragraph("", 15, QuietColor);
        explanation.AddChild(_heading);
        explanation.AddChild(_description);

        _rows[0] = AddRow(list, 0, () => _ = ToggleServiceAsync(), _service.Track);
        _rows[1] = AddRow(list, 1, ToggleUsage, _usage.Track);
        var diskTotal = Text("—", 16, bold: true);
        diskTotal.VerticalAlignment = VerticalAlignment.Center;
        diskTotal.HorizontalAlignment = HorizontalAlignment.Right;
        _rows[2] = AddRow(list, 2, ToggleCompression, _compression.Track);
        _rows[3] = _diskUsageRow = AddRow(list, 3, OpenDiskUsage, diskTotal);
        _rows[4] = _licencesRow = AddRow(list, 4, OpenLicences);
        _rows[5] = AddRow(list, 5, () => GetTree().Quit());
        SetVerticalFocus(_rows);

        _error = Text("", 16, ErrorColor);
        _settings.AddChild(HintBar(_hint, _error));

        _diskUsage = new DiskUsageScreen(core, total => diskTotal.Text = DiskUsageScreen.FormatSize(total),
            () => ShowSettings(_diskUsageRow)) { Name = "DiskUsageScreen" };
        _diskUsage.Hide();
        AddChild(_diskUsage);
        _diskUsage.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
    }

    internal void Open()
    {
        // A save that failed after the player left Settings stays shown until a save succeeds.
        if (_error.Text == ReadFailed)
            _error.Text = "";
        try
        {
            _service.Set(core.CatalogConsent is true);
            _usage.Set(core.ShareAnonymousUsageData);
            _compression.Set(core.CompressGameFiles);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning(error.Message);
            _error.Text = ReadFailed;
        }
        Show();
        _rows[0].GrabFocus();
        _diskUsage.Refresh();
    }

    internal bool HandleInput(InputEvent input)
    {
        if (_diskUsage.Visible)
            return _diskUsage.HandleInput(input);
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
        var title = Text(Items[index].Title, 16, bold: true);
        title.VerticalAlignment = VerticalAlignment.Center;
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        content.AddChild(title);
        if (indicator is not null)
            content.AddChild(indicator);
        var button = ListButton(content, 55, pressed);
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
        SetHints(_hint, ("A", item.Action), ("B", "Back"));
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

    private void ToggleCompression()
    {
        try
        {
            bool enabled = !core.CompressGameFiles;
            if (enabled && !core.CanCompressGameFiles)
            {
                _error.Text = "Game compression is unavailable on this device.";
                return;
            }
            core.CompressGameFiles = enabled;
            _compression.Set(enabled);
            _error.Text = "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { SaveFailed(error); }
    }

    private void SaveFailed(Exception error)
    {
        GD.PushWarning(error.Message);
        _error.Text = "Could not save settings.";
    }

    private void OpenDiskUsage()
    {
        _settings.Hide();
        _diskUsage.Open();
    }

    private void OpenLicences()
    {
        // Built on first use: the licence texts are large and most players never open them.
        if (_licences is null)
        {
            var version = Engine.GetVersionInfo()["string"].AsString();
            _licences = new LicencesScreen(core.GetLicences(version, EngineNotice()),
                () => ShowSettings(_licencesRow)) { Name = "LicencesScreen" };
            AddChild(_licences);
            _licences.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        }
        _settings.Hide();
        _licences.Open();
    }

    private void ShowSettings(Button row)
    {
        _settings.Show();
        row.GrabFocus();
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
        private readonly StyleBoxFlat _style = Surface(LineColor, 0, 13);
        private readonly Panel _knob = new() { Size = new Vector2(20, 20), MouseFilter = MouseFilterEnum.Ignore };
        internal Panel Track { get; } = new()
        {
            CustomMinimumSize = new Vector2(46, 26),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            MouseFilter = MouseFilterEnum.Ignore,
        };

        internal ToggleIndicator()
        {
            Track.AddThemeStyleboxOverride("panel", _style);
            _knob.AddThemeStyleboxOverride("panel", Surface(Colors.White, 0, 10));
            Track.AddChild(_knob);
            Set(false);
        }

        internal void Set(bool enabled)
        {
            _style.BgColor = enabled ? FocusColor : LineColor;
            _knob.Position = new Vector2(enabled ? 23 : 3, 3);
        }
    }
}
