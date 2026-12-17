using System.Text.Json;
using System.Text.Json.Serialization;

namespace Siropx.Core;

public enum TrackKind { Video, Audio }
public enum ClipKind { Media, Text }

public enum TransitionType
{
    None, Fade, DipToBlack, DipToWhite,
    SlideLeft, SlideRight, SlideUp, SlideDown, ZoomIn,
    WipeLeft, WipeRight, WipeUp, WipeDown, Iris
}

public enum EffectType { Blur, Grayscale, Sepia, Negative, Vignette, Sharpen, FlipH, FlipV, Noise, Pixelate, RgbSplit, Warm, Cool, Vintage }

public sealed class ClipEffect
{
    public EffectType Type { get; set; }
    /// <summary>Strength 0..10 (only used by Blur, Sharpen, Noise, Pixelate, RgbSplit).</summary>
    public double Amount { get; set; } = 3;
}

public sealed class MediaItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public double Duration { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double Fps { get; set; }
    public bool HasVideo { get; set; }
    public bool HasAudio { get; set; }
    public bool IsImage { get; set; }
    public string? ThumbPath { get; set; }
    public string? WaveformPath { get; set; }
    public string? ProxyPath { get; set; }

    [JsonIgnore] public bool Missing => !File.Exists(Path);
}

public sealed class Clip
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public ClipKind Kind { get; set; } = ClipKind.Media;
    public Guid MediaId { get; set; }
    public string Name { get; set; } = "";

    /// <summary>Position on the timeline (seconds).</summary>
    public double Start { get; set; }
    /// <summary>In point inside the source (seconds).</summary>
    public double In { get; set; }
    /// <summary>How many source seconds are used (before speed).</summary>
    public double SourceLength { get; set; } = 1;
    public double Speed { get; set; } = 1;

    public double Volume { get; set; } = 1;
    public double AudioFadeIn { get; set; }
    public double AudioFadeOut { get; set; }

    public double Opacity { get; set; } = 1;
    public double Scale { get; set; } = 1;
    public double PosX { get; set; }
    public double PosY { get; set; }
    public double Rotation { get; set; }

    public double Brightness { get; set; }       // -1..1
    public double Contrast { get; set; } = 1;    // 0..2
    public double Saturation { get; set; } = 1;  // 0..3

    public List<ClipEffect> Effects { get; set; } = new();

    public TransitionType TransitionIn { get; set; }
    public TransitionType TransitionOut { get; set; }
    public double TransitionDuration { get; set; } = 0.6;

    // text clips
    public string Text { get; set; } = "";
    public string FontName { get; set; } = "arial";
    public double FontSize { get; set; } = 72;
    public string Color { get; set; } = "#FFFFFF";
    public bool TextBox { get; set; }
    public bool TextShadow { get; set; } = true;
    /// <summary>Text clips keep their own length here (timeline seconds).</summary>
    public double TextDuration { get; set; } = 4;

    [JsonIgnore]
    public double Duration => Kind == ClipKind.Text ? TextDuration : SourceLength / Math.Max(0.05, Speed);
    [JsonIgnore] public double End => Start + Duration;
}

public sealed class Track
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public TrackKind Kind { get; set; }
    public bool Muted { get; set; }
    public bool Hidden { get; set; }
    public bool Locked { get; set; }
    public double Volume { get; set; } = 1;
    public List<Clip> Clips { get; set; } = new();
}

public sealed class Project
{
    public string Name { get; set; } = "Untitled";
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public double Fps { get; set; } = 30;
    public double MasterVolume { get; set; } = 1;
    public List<MediaItem> Media { get; set; } = new();
    /// <summary>Display order, top to bottom. Video tracks first (top = highest layer).</summary>
    public List<Track> Tracks { get; set; } = new();

    public static Project CreateDefault()
    {
        var p = new Project();
        p.Tracks.Add(new Track { Name = "V2", Kind = TrackKind.Video });
        p.Tracks.Add(new Track { Name = "V1", Kind = TrackKind.Video });
        p.Tracks.Add(new Track { Name = "A1", Kind = TrackKind.Audio });
        p.Tracks.Add(new Track { Name = "A2", Kind = TrackKind.Audio });
        return p;
    }

    public MediaItem? FindMedia(Guid id) => Media.FirstOrDefault(m => m.Id == id);
    public IEnumerable<Clip> AllClips => Tracks.SelectMany(t => t.Clips);
    public Track? TrackOf(Clip c) => Tracks.FirstOrDefault(t => t.Clips.Contains(c));

    [JsonIgnore]
    public double TotalDuration => AllClips.Any() ? AllClips.Max(c => c.End) : 0;
}

public static class ProjectSerializer
{
    static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() }
    };

    public static string Serialize(Project p) => JsonSerializer.Serialize(p, Opts);
    public static Project Deserialize(string json) =>
        JsonSerializer.Deserialize<Project>(json, Opts) ?? throw new InvalidDataException("Invalid project file.");
}
