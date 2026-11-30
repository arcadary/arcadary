using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class LicencesScreen(IReadOnlyList<LauncherLicence> licences, System.Action back) : Control
{
    private const string Intro = """
        Arcadary is the easy part. The hard part was done long before it, by many volunteers and enthusiasts who spent decades of evenings and weekends taking these machines apart, timing every cycle and sharing what they learned, for free. Today tools and AI let a launcher like this come together quickly. That is only possible because of their patience, care and generosity, and we are deeply grateful for it.

        Below are their projects and the licences they chose. Arcadary itself is free software under the GNU General Public License, version 3.
        """;
    private const float StickDeadZone = 0.2f;
    private const double InitialScrollSpeed = 100;
    private const double MaximumScrollSpeed = 1400;
    private const double AccelerationTime = 1.25;

    private readonly VBoxContainer _list = Stack(0), _detail = Stack(0);
    private readonly List<Button> _rows = [];
    private ScrollContainer _textScroll = null!;
    private Label _title = null!, _metadata = null!;
    private VBoxContainer _text = null!;
    private Button? _opened;
    private int _stickDevice = -1;
    private int _stickDirection;
    private double _stickHoldTime;

    public override void _Ready()
    {
        AddChild(_list);
        _list.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _list.AddChild(Bar(Text("Licences", 30, bold: true), footer: false));

        var inset = Inset(48, 20);
        inset.SizeFlagsVertical = SizeFlags.ExpandFill;
        _list.AddChild(inset);
        var scroll = Scroll();
        scroll.FollowFocus = true;
        inset.AddChild(scroll);
        var content = Stack(16);
        content.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(content);
        content.AddChild(Paragraph(Intro, 19));
        var table = Stack(5);
        content.AddChild(table);
        table.AddChild(Panel(Columns("Name", "Version", "Licence", header: true), new StyleBoxEmpty(), 16, 4));
        foreach (var part in licences)
        {
            int index = _rows.Count;
            var button = ListButton(Columns(part.Name, part.Version, part.Licence), 48, () => OpenText(part, _rows[index]));
            button.AccessibilityName = part.Name;
            table.AddChild(button);
            _rows.Add(button);
        }
        SetVerticalFocus(_rows);
        _list.AddChild(HintBar(Text("A Open     B Back", 16, QuietColor)));

        AddChild(_detail);
        _detail.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var heading = Stack(4);
        _title = Text("", 30, bold: true);
        _metadata = Text("", 17, QuietColor);
        heading.AddChild(_title);
        heading.AddChild(_metadata);
        _detail.AddChild(Bar(heading, footer: false));

        var detailInset = Inset(48, 20);
        detailInset.SizeFlagsVertical = SizeFlags.ExpandFill;
        _detail.AddChild(detailInset);
        var frame = new StyleBoxFlat { BgColor = new Color("#efefef"), BorderColor = LineColor };
        frame.SetBorderWidthAll(1);
        _textScroll = Scroll();
        detailInset.AddChild(Panel(_textScroll, frame, 12, 8));
        var textInset = Inset(8, 4);
        textInset.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _textScroll.AddChild(textInset);
        _text = Stack(12);
        textInset.AddChild(_text);
        _detail.AddChild(HintBar(Text("L-Stick / ↑ ↓ Scroll     LB / RB Page     B Back", 16, QuietColor)));
        _detail.Hide();
    }

    internal void Open()
    {
        Show();
        _rows[0].GrabFocus();
    }

    public override void _Process(double delta)
    {
        if (_stickDevice < 0)
            return;

        float axis = Input.GetJoyAxis(_stickDevice, JoyAxis.LeftY);
        float strength = (Mathf.Abs(axis) - StickDeadZone) / (1 - StickDeadZone);
        if (!_detail.IsVisibleInTree() || strength <= 0)
        {
            StopStickScroll();
            return;
        }

        int direction = Math.Sign(axis);
        if (direction != _stickDirection)
        {
            _stickDirection = direction;
            _stickHoldTime = 0;
        }

        double speed = Mathf.Lerp(InitialScrollSpeed, MaximumScrollSpeed, _stickHoldTime / AccelerationTime);
        _textScroll.GetVScrollBar().Value += direction * speed * strength * delta;
        _stickHoldTime = Math.Min(_stickHoldTime + delta, AccelerationTime);
    }

    internal bool HandleInput(InputEvent input)
    {
        if (IsShortcut(input, JoyButton.B, Key.Escape))
        {
            if (_detail.Visible)
            {
                StopStickScroll();
                _detail.Hide();
                _list.Show();
                _opened?.GrabFocus();
            }
            else
            {
                Hide();
                back();
            }
            return true;
        }
        if (!_detail.Visible)
            return false;

        if (input is InputEventJoypadMotion motion)
        {
            if (motion.Axis != JoyAxis.LeftY)
                return false;

            if (Mathf.Abs(motion.AxisValue) <= StickDeadZone)
            {
                if (_stickDevice == motion.Device)
                    StopStickScroll();
            }
            else if (_stickDevice != motion.Device)
            {
                StopStickScroll();
                _stickDevice = motion.Device;
            }
            return true;
        }

        int page = Math.Max(40, (int)_textScroll.Size.Y - 40);
        if (IsShortcut(input, JoyButton.LeftShoulder, Key.Pageup))
            _textScroll.ScrollVertical -= page;
        else if (IsShortcut(input, JoyButton.RightShoulder, Key.Pagedown))
            _textScroll.ScrollVertical += page;
        else if (input.IsActionPressed("ui_up", allowEcho: true))
            _textScroll.ScrollVertical -= 40;
        else if (input.IsActionPressed("ui_down", allowEcho: true))
            _textScroll.ScrollVertical += 40;
        else
            return false;
        return true;
    }

    private void StopStickScroll()
    {
        _stickDevice = -1;
        _stickDirection = 0;
        _stickHoldTime = 0;
    }

    private void OpenText(LauncherLicence part, Button row)
    {
        _opened = row;
        _title.Text = part.Name;
        _metadata.Text = $"{part.Version} · {part.Licence}";
        // One label per paragraph: notices run to tens of kilobytes, too much to wrap in a single label.
        foreach (var child in _text.GetChildren())
            child.QueueFree();
        foreach (var paragraph in (part.Text ?? "Licence or notice text missing.").Split("\n\n"))
            _text.AddChild(Paragraph(paragraph.Trim('\n'), 18));
        _list.Hide();
        _detail.Show();
        _textScroll.ScrollVertical = 0;
    }

    private static Control Columns(string name, string version, string licence, bool header = false)
    {
        var row = Row(20);
        var title = Column(name, 0);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(title);
        row.AddChild(Column(version, 250));
        row.AddChild(Column(licence, 175));
        return row;

        Label Column(string value, int width)
        {
            var label = Text(value, header ? 15 : 20, header ? QuietColor : null, bold: header);
            label.VerticalAlignment = VerticalAlignment.Center;
            label.CustomMinimumSize = new Vector2(width, 0);
            label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            label.ClipText = true;
            return label;
        }
    }
}
