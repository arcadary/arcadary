using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal static class DeviceBadge
{
    internal static readonly bool IsDeck = System.Environment.GetEnvironmentVariable("SteamDeck") == "1";
    internal static readonly string Name = Arcadary.Core.NesCore.DeviceName(IsDeck);

    // The launcher also runs directly from clean checkouts, before the editor imports textures.
    private const string WorksSvg = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><circle cx="12" cy="12" r="11" fill="#5cb83c"/><path d="M6.4 12.4l3.7 3.7 7.6-8" fill="none" stroke="#10151c" stroke-width="3"/></svg>
        """;
    private const string AttentionSvg = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><circle cx="12" cy="12" r="11" fill="#fbc531"/><circle cx="12" cy="7" r="1.9" fill="#10151c"/><rect x="10.5" y="10.2" width="3" height="8" fill="#10151c"/></svg>
        """;
    private const string BrokenSvg = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><circle cx="12" cy="12" r="9.6" fill="none" stroke="#9aa3ad" stroke-width="2.8"/><path d="M5.3 5.3l13.4 13.4" stroke="#9aa3ad" stroke-width="2.8"/></svg>
        """;
    private const string UnknownSvg = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><circle cx="12" cy="12" r="10.2" fill="none" stroke="#9aa3ad" stroke-width="2" stroke-dasharray="2.6 2.4"/><path d="M9 8.5a3 3 0 1 1 4.7 2.5c-1.2.9-1.7 1.4-1.7 2.5M12 16.8h.1" fill="none" stroke="#9aa3ad" stroke-width="1.8" stroke-linecap="round"/></svg>
        """;
    private const string DeckSvg = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="1 1 18 22"><circle cx="7" cy="12" r="5.5" fill="#eef2f7"/><path d="M7 1A11 11 0 0 1 7 23V19.5A7.5 7.5 0 0 0 7 4.5Z" fill="#eef2f7"/></svg>
        """;
    private const string MachineSvg = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><rect x="2" y="2" width="20" height="20" rx="3.6" fill="#eef2f7"/><circle cx="12" cy="12" r="5.4" fill="none" stroke="#10151c" stroke-width="2.6"/></svg>
        """;
    private static readonly Texture2D DeviceTexture = LoadIcon(IsDeck ? DeckSvg : MachineSvg);
    private static readonly Texture2D Works = LoadIcon(WorksSvg);
    private static readonly Texture2D Attention = LoadIcon(AttentionSvg);
    private static readonly Texture2D Broken = LoadIcon(BrokenSvg);
    private static readonly Texture2D Unknown = LoadIcon(UnknownSvg);

    internal static string StatusText(string? status) => status switch
    {
        "works" => "Works",
        "attention" => "Needs attention",
        "does_not_work" => "Does not work",
        _ => "Untested",
    };

    internal static Control Pair(string? status)
    {
        var row = Row(4);
        row.AddChild(DeviceIcon());
        row.AddChild(StatusIcon(status));
        return row;
    }

    internal static TextureRect DeviceIcon() => Icon(DeviceTexture);

    internal static TextureRect StatusIcon(string? status) => Icon(status switch
    {
        "works" => Works,
        "attention" => Attention,
        "does_not_work" => Broken,
        _ => Unknown,
    });

    private static TextureRect Icon(Texture2D texture) => new()
    {
        Texture = texture,
        CustomMinimumSize = new Vector2(17, 17),
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        MouseFilter = Control.MouseFilterEnum.Ignore,
    };

    private static ImageTexture LoadIcon(string svg)
    {
        using var image = new Image();
        image.LoadSvgFromString(svg, 3f);
        return ImageTexture.CreateFromImage(image);
    }
}
