using Godot;

namespace Arcadary.Client;

public partial class LibraryScreen
{
    private const double DirectionRepeatDelay = 0.35;
    private const double DirectionRepeatInterval = 0.10;
    private const float StickPressThreshold = 0.50f;
    private const float StickReleaseThreshold = 0.35f;

    private readonly Dictionary<int, (Vector2 Axes, Side? Direction)> _librarySticks = [];
    private (int Device, Side Direction, bool FromStick)? _heldLibraryDirection;
    private double _directionRepeatRemaining;

    private bool CanNavigateLibrary => _library.IsVisibleInTree() && !_pairingPrompt.Visible;

    private bool HandleLibraryDirection(InputEvent input)
    {
        bool canNavigate = CanNavigateLibrary;
        if (input is InputEventJoypadButton button && DpadDirection(button.ButtonIndex) is { } dpad)
        {
            if (canNavigate)
                SetLibraryDirection(button.Device, dpad, fromStick: false, button.Pressed);
            return canNavigate;
        }

        if (input is not InputEventJoypadMotion { Axis: JoyAxis.LeftX or JoyAxis.LeftY } motion)
            return false;

        // Observe both axes outside the Library too, so returning mid-gesture doesn't start a hold.
        var (axes, previous) = _librarySticks.GetValueOrDefault(motion.Device);
        if (motion.Axis == JoyAxis.LeftX)
            axes.X = motion.AxisValue;
        else
            axes.Y = motion.AxisValue;

        var direction = StickDirection(axes, previous);
        _librarySticks[motion.Device] = (axes, direction);
        if (canNavigate && direction != previous)
        {
            if (previous is { } released)
                SetLibraryDirection(motion.Device, released, fromStick: true, pressed: false);
            if (direction is { } pressed)
                SetLibraryDirection(motion.Device, pressed, fromStick: true, pressed: true);
        }
        return canNavigate;
    }

    private static Side? DpadDirection(JoyButton button) => button switch
    {
        JoyButton.DpadLeft => Side.Left,
        JoyButton.DpadUp => Side.Top,
        JoyButton.DpadRight => Side.Right,
        JoyButton.DpadDown => Side.Bottom,
        _ => null,
    };

    private static Side? StickDirection(Vector2 axes, Side? previous)
    {
        bool horizontal = Mathf.Abs(axes.X) >= Mathf.Abs(axes.Y);
        float value = horizontal ? axes.X : axes.Y;
        Side direction = horizontal
            ? (value < 0 ? Side.Left : Side.Right)
            : (value < 0 ? Side.Top : Side.Bottom);
        float threshold = direction == previous ? StickReleaseThreshold : StickPressThreshold;
        return Mathf.Abs(value) >= threshold ? direction : null;
    }

    private void SetLibraryDirection(int device, Side direction, bool fromStick, bool pressed)
    {
        var input = (device, direction, fromStick);
        if (_heldLibraryDirection == input)
        {
            if (!pressed)
                _heldLibraryDirection = null;
        }
        else if (pressed)
        {
            _heldLibraryDirection = input;
            _directionRepeatRemaining = DirectionRepeatDelay;
            MoveLibraryFocus(direction);
        }
    }

    private void RepeatLibraryDirection(double delta)
    {
        if (_heldLibraryDirection is not { } held || !CanNavigateLibrary)
            return;

        _directionRepeatRemaining -= delta;
        if (_directionRepeatRemaining > 0)
            return;

        _directionRepeatRemaining = DirectionRepeatInterval;
        MoveLibraryFocus(held.Direction);
    }

    private void MoveLibraryFocus(Side direction)
    {
        var focused = GetViewport().GuiGetFocusOwner();
        if (focused?.FindValidFocusNeighbor(direction) is { } next && _library.IsAncestorOf(next))
            next.GrabFocus();
    }

    private void OnLibraryJoyConnectionChanged(long device, bool connected)
    {
        if (connected)
            return;
        _librarySticks.Remove((int)device);
        if (_heldLibraryDirection is { } held && held.Device == device)
            _heldLibraryDirection = null;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusOut)
            _heldLibraryDirection = null;
    }
}
