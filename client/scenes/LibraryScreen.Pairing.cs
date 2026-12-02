using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

public partial class LibraryScreen
{
    private ColorRect _pairingPrompt = null!;
    private Label _promptAddress = null!;
    private Label _promptCode = null!;
    private Label _promptStatus = null!;
    private ulong _promptUntil;
    private int _promptPairingCount;

    private void BuildPairingPrompt()
    {
        _pairingPrompt = new ColorRect { Color = new Color(0, 0, 0, 0.62f) };
        AddChild(_pairingPrompt);
        _pairingPrompt.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var center = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        _pairingPrompt.AddChild(center);
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var contents = Stack(14);
        var title = Text("A browser wants to add games", 27, bold: true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        contents.AddChild(title);
        _promptAddress = Text(string.Empty, 23, bold: true);
        _promptAddress.HorizontalAlignment = HorizontalAlignment.Center;
        contents.AddChild(Box(_promptAddress, 14, 9));
        _promptCode = Text(string.Empty, 36, bold: true);
        _promptCode.HorizontalAlignment = HorizontalAlignment.Center;
        contents.AddChild(Box(_promptCode, 14, 7));
        _promptStatus = Text(string.Empty, 16, QuietColor);
        _promptStatus.HorizontalAlignment = HorizontalAlignment.Center;
        contents.AddChild(_promptStatus);
        center.AddChild(Box(contents, 64, 30));

        var close = Action("Ⓑ  CLOSE", ClosePairingPrompt, 13, 118, 40);
        close.FocusMode = FocusModeEnum.None;
        _pairingPrompt.AddChild(close);
        close.SetAnchorsPreset(LayoutPreset.BottomRight);
        close.OffsetLeft = -140;
        close.OffsetRight = -22;
        close.OffsetTop = -52;
        close.OffsetBottom = -12;
        _pairingPrompt.Hide();
    }

    private void UpdatePairingPrompt(LanGameImportSession session)
    {
        if (!_library.Visible)
            return;

        ulong now = Time.GetTicksMsec();
        if (_pairingPrompt.Visible)
        {
            if (_promptPairingCount != session.PairingCount)
            {
                _promptPairingCount = session.PairingCount;
                _promptStatus.Text = "Connected";
                _promptUntil = now + 1_000;
            }
            else if (session.IsPairingLocked)
            {
                _promptStatus.Text = "Too many attempts. Open Add games to end the session.";
            }

            if (now >= _promptUntil)
                ClosePairingPrompt();
            return;
        }

        if (!session.TakePairingRequest())
            return;

        _promptAddress.Text = _address.Text;
        _promptCode.Text = _code.Text;
        _promptStatus.Text = "Waiting for the code…";
        _promptPairingCount = session.PairingCount;
        _promptUntil = now + 120_000;
        GetViewport().GuiGetFocusOwner()?.ReleaseFocus();
        _pairingPrompt.Show();
        session.SetPairingOpen(true);
    }

    private void ClosePairingPrompt()
    {
        _session?.SetPairingOpen(false);
        _pairingPrompt.Hide();
        FocusLibrary();
    }
}
