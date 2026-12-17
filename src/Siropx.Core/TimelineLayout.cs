namespace Siropx.Core;

public readonly record struct RectD(double X, double Y, double W, double H)
{
    public double Right => X + W;
    public double Bottom => Y + H;
    public bool Contains(double x, double y) => x >= X && x <= Right && y >= Y && y <= Bottom;
}

public enum HitPart { None, Ruler, Header, Body, LeftEdge, RightEdge, EmptyTrack }

public readonly record struct Hit(HitPart Part, Clip? Clip, Track? Track, int TrackIndex);

/// <summary>Coordinate math for the timeline (no WPF types so it can be tested anywhere).</summary>
public sealed class TimelineLayout
{
    public double PxPerSec { get; set; } = 80;
    public double ScrollSec { get; set; }
    public double HeaderWidth { get; set; } = 130;
    public double RulerHeight { get; set; } = 26;
    public double TrackHeight { get; set; } = 54;
    public double EdgePx { get; set; } = 7;
    public double SnapPx { get; set; } = 9;

    public double XOfTime(double t) => HeaderWidth + (t - ScrollSec) * PxPerSec;
    public double TimeOfX(double x) => (x - HeaderWidth) / PxPerSec + ScrollSec;
    public double YOfTrack(int i) => RulerHeight + i * TrackHeight;
    public double ContentHeight(Project p) => RulerHeight + p.Tracks.Count * TrackHeight;

    public int TrackIndexAtY(Project p, double y)
    {
        if (y < RulerHeight) return -1;
        int i = (int)((y - RulerHeight) / TrackHeight);
        return i >= 0 && i < p.Tracks.Count ? i : -1;
    }

    public RectD ClipRect(Clip c, int trackIndex) =>
        new(XOfTime(c.Start), YOfTrack(trackIndex) + 3, Math.Max(2, c.Duration * PxPerSec), TrackHeight - 6);

    public Hit HitTest(Project p, double x, double y)
    {
        if (y < RulerHeight) return new Hit(HitPart.Ruler, null, null, -1);
        int ti = TrackIndexAtY(p, y);
        if (ti < 0) return new Hit(HitPart.None, null, null, -1);
        var track = p.Tracks[ti];
        if (x < HeaderWidth) return new Hit(HitPart.Header, null, track, ti);
        foreach (var c in track.Clips)
        {
            var r = ClipRect(c, ti);
            if (!r.Contains(x, y)) continue;
            double edge = Math.Min(EdgePx, r.W / 3);
            if (x - r.X <= edge) return new Hit(HitPart.LeftEdge, c, track, ti);
            if (r.Right - x <= edge) return new Hit(HitPart.RightEdge, c, track, ti);
            return new Hit(HitPart.Body, c, track, ti);
        }
        return new Hit(HitPart.EmptyTrack, null, track, ti);
    }

    /// <summary>Snaps a single time to 0, the playhead and other clip edges.</summary>
    public double Snap(Project p, double t, Clip? exclude, double playhead, bool enabled)
    {
        if (!enabled) return t;
        double tol = SnapPx / PxPerSec, best = t, bestD = tol;
        void Try(double cand) { var d = Math.Abs(cand - t); if (d < bestD) { bestD = d; best = cand; } }
        Try(0); Try(playhead);
        foreach (var c in p.AllClips)
        {
            if (ReferenceEquals(c, exclude)) continue;
            Try(c.Start); Try(c.End);
        }
        return best;
    }

    /// <summary>Snaps a moving clip by its start or its end, whichever is closer.</summary>
    public double SnapMove(Project p, double start, double dur, Clip? exclude, double playhead, bool enabled)
    {
        if (!enabled) return start;
        double s1 = Snap(p, start, exclude, playhead, true);
        double s2 = Snap(p, start + dur, exclude, playhead, true) - dur;
        bool snapped1 = Math.Abs(s1 - start) > 1e-9, snapped2 = Math.Abs(s2 - start) > 1e-9;
        if (snapped1 && snapped2) return Math.Abs(s1 - start) <= Math.Abs(s2 - start) ? s1 : s2;
        return snapped1 ? s1 : snapped2 ? s2 : start;
    }

    public void ZoomAt(double factor, double anchorX)
    {
        double anchorT = TimeOfX(anchorX);
        PxPerSec = Math.Clamp(PxPerSec * factor, 4, 800);
        ScrollSec = Math.Max(0, anchorT - (anchorX - HeaderWidth) / PxPerSec);
    }

    /// <summary>Tick spacing in seconds for the ruler at the current zoom.</summary>
    public double TickStep()
    {
        foreach (var s in new[] { 0.1, 0.5, 1, 2, 5, 10, 30, 60, 300, 600 })
            if (s * PxPerSec >= 70) return s;
        return 1800;
    }

    public static string Timecode(double t, double fps)
    {
        if (t < 0) t = 0;
        int total = (int)t;
        int f = (int)Math.Round((t - total) * fps);
        if (f >= (int)Math.Round(fps)) { f = 0; total++; }
        return $"{total / 3600:00}:{total / 60 % 60:00}:{total % 60:00}:{f:00}";
    }
}
