using Arcadary.Core;
using Godot;

namespace Arcadary.Client;

/// <summary>A dim floppy outline in the black bar beside the picture that flickers while a disk loads.</summary>
internal sealed partial class DiskActivityIcon : TextureRect
{
    // A 3.5-inch disk with its shutter, as the Amiga used.
    private static readonly Texture2D? SmallDisk = Load("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="#fff" stroke-width="1.4" stroke-linejoin="round" stroke-linecap="round">
        <path d="M1.5 2.4a.9.9 0 0 1 .9-.9h15.8l4.3 4.3v15.8a.9.9 0 0 1-.9.9H2.4a.9.9 0 0 1-.9-.9z"/>
        <path d="M6.6 1.5v7.2a.6.6 0 0 0 .6.6h8.2a.6.6 0 0 0 .6-.6V1.5M13.2 4.2v2.4"/>
        <path d="M5.4 22.5v-8.4a.6.6 0 0 1 .6-.6h12a.6.6 0 0 1 .6.6v8.4M8.6 16.8h6.8M8.6 19.5h4.4"/>
        </svg>
        """);
    // A 5.25-inch disk with its write notch, hub, index hole and head slot, as the 1541 used.
    private static readonly Texture2D? LargeDisk = Load("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="#fff" stroke-width="1.4" stroke-linejoin="round" stroke-linecap="round">
        <path d="M1.5 2a.5.5 0 0 1 .5-.5h20a.5.5 0 0 1 .5.5v3.3h-1.7v2.9h1.7V22a.5.5 0 0 1-.5.5H2a.5.5 0 0 1-.5-.5z"/>
        <circle cx="12" cy="11.8" r="3.2"/>
        <rect x="10.7" y="17.2" width="2.6" height="3.6" rx="1.3"/>
        <path d="M16.9 9.6v.01M4.6 4.7h9.6"/>
        </svg>
        """);
    private const float Dim = 0.16f, Bright = 0.38f;
    // Short reads stay invisible, and a pause between two reads does not blink the icon off.
    private const double Delay = 0.4, Linger = 0.5;

    private double _busy, _idle = Linger, _flicker;
    private float _target;

    internal DiskActivityIcon()
    {
        ExpandMode = ExpandModeEnum.IgnoreSize;
        StretchMode = StretchModeEnum.KeepAspectCentered;
        MouseFilter = MouseFilterEnum.Ignore;
        Modulate = new Color(1, 1, 1, 0);
    }

    private static ImageTexture? Load(string svg)
    {
        using var image = new Image();
        return image.LoadSvgFromString(svg, 8f) == Error.Ok ? ImageTexture.CreateFromImage(image) : null;
    }

    /// <summary>Stay centred near the bottom of the right bar. Without room beside the picture the icon stays hidden.</summary>
    internal void Place(Vector2 screen, float pictureAspect)
    {
        float bar = (screen.X - Mathf.Min(screen.X, screen.Y * pictureAspect)) / 2;
        float size = Mathf.Min(bar * 0.5f, screen.Y * 0.07f);
        Visible = size >= 20;
        Size = new Vector2(size, size);
        Position = new Vector2(screen.X - bar / 2 - size / 2, screen.Y * 0.92f - size);
    }

    internal void Advance(bool active, double delta)
    {
        // Only time the drive runs counts towards the delay, so a short read never shows the icon late.
        _idle = active ? 0 : _idle + delta;
        _busy = active ? _busy + delta : _idle < Linger ? _busy : 0;
        bool shown = _busy >= Delay;
        _flicker -= delta;
        if (!shown)
            _target = 0;
        else if (_flicker <= 0)
        {
            _flicker = GD.RandRange(0.06, 0.22);
            _target = (float)GD.RandRange(Dim, Bright);
        }
        float alpha = Mathf.MoveToward(Modulate.A, _target, (float)delta * (shown ? 2.5f : 1.2f));
        Modulate = new Color(1, 1, 1, alpha);
    }

    internal void Reset(GameSystem system)
    {
        Texture = system == GameSystem.C64 ? LargeDisk : SmallDisk;
        (_busy, _idle, _flicker, _target) = (0, Linger, 0, 0);
        Modulate = new Color(1, 1, 1, 0);
    }
}
