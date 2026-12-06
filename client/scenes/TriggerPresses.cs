using Godot;

namespace Arcadary.Client;

internal sealed class TriggerPresses
{
    private const float Press = 0.5f;
    private const float Release = 0.25f;
    private readonly HashSet<(int Device, JoyAxis Axis)> _held = [];

    internal void Sync()
    {
        _held.Clear();
        foreach (int device in Input.GetConnectedJoypads())
            foreach (var axis in new[] { JoyAxis.TriggerLeft, JoyAxis.TriggerRight })
                if (Input.GetJoyAxis(device, axis) >= Press)
                    _held.Add((device, axis));
    }

    internal int Step(InputEventJoypadMotion motion)
    {
        var trigger = (motion.Device, motion.Axis);
        if (motion.AxisValue >= Press && _held.Add(trigger))
            return motion.Axis == JoyAxis.TriggerLeft ? -1 : 1;
        if (motion.AxisValue <= Release)
            _held.Remove(trigger);
        return 0;
    }

    internal void Forget(int device) => _held.RemoveWhere(trigger => trigger.Device == device);
}
