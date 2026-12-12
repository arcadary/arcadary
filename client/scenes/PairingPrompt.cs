using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class PairingPrompt(System.Action closed) : ColorRect
{
    private LanGameImportSession? _session;
    private Label _address = null!;
    private Label _code = null!;
    private Label _status = null!;
    private ulong _until;
    private int _pairingCount;

    public override void _Ready()
    {
        Color = new Color(0, 0, 0, 0.62f);
        Hide();

        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        AddChild(center);
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var contents = Stack(14);
        var title = Text("A browser wants to add games", 27, bold: true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        contents.AddChild(title);
        _address = Text(string.Empty, 23, bold: true);
        _address.HorizontalAlignment = HorizontalAlignment.Center;
        contents.AddChild(Box(_address, 14, 9));
        _code = Text(string.Empty, 36, bold: true);
        _code.HorizontalAlignment = HorizontalAlignment.Center;
        contents.AddChild(Box(_code, 14, 7));
        _status = Text(string.Empty, 16, QuietColor);
        _status.HorizontalAlignment = HorizontalAlignment.Center;
        contents.AddChild(_status);
        center.AddChild(Box(contents, 64, 30));

        var close = Action("Ⓑ  CLOSE", Close, 13, 118, 40);
        close.FocusMode = FocusModeEnum.None;
        AddChild(close);
        close.SetAnchorsPreset(LayoutPreset.BottomRight);
        close.OffsetLeft = -140;
        close.OffsetRight = -22;
        close.OffsetTop = -52;
        close.OffsetBottom = -12;
    }

    internal void UpdateAddress(string address) => _address.Text = address;

    internal void Open(LanGameImportSession session, string address, string code)
    {
        _session = session;
        _pairingCount = session.PairingCount;
        _until = Time.GetTicksMsec() + 120_000;
        ShowRequest(address, code);
        session.SetPairingOpen(true);
    }

    private void ShowRequest(string address, string code)
    {
        _address.Text = address;
        _code.Text = code;
        _status.Text = "Waiting for the code…";
        GetViewport().GuiGetFocusOwner()?.ReleaseFocus();
        Show();
    }

    internal void HandleInput(InputEvent input)
    {
        if (IsShortcut(input, JoyButton.B, Key.Escape))
            Close();
        if (input is not InputEventMouse)
            GetViewport().SetInputAsHandled();
    }

    internal void UpdateStatus()
    {
        if (_session is not { } session)
            return;

        ulong now = Time.GetTicksMsec();
        if (_pairingCount != session.PairingCount)
        {
            _pairingCount = session.PairingCount;
            _status.Text = "Connected";
            _until = now + 1_000;
        }
        else if (session.IsPairingLocked)
        {
            _status.Text = "Too many attempts. Open Add games to end the session.";
        }

        if (now >= _until)
            Close();
    }

    private void Close()
    {
        _session?.SetPairingOpen(false);
        _session = null;
        Hide();
        closed();
    }
}
