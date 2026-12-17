namespace Siropx.Core;

/// <summary>All timeline edit operations. Pure logic, no UI types.</summary>
public sealed class TimelineEditor
{
    public const double MinClip = 0.1;
    public Project Project { get; }
    public TimelineEditor(Project p) => Project = p;

    public bool CanPlace(Track t, double start, double dur, Clip? ignore)
    {
        if (start < -1e-6) return false;
        foreach (var c in t.Clips)
        {
            if (ReferenceEquals(c, ignore)) continue;
            if (start < c.End - 1e-6 && start + dur > c.Start + 1e-6) return false;
        }
        return true;
    }

    /// <summary>First start >= desired where a clip of <paramref name="dur"/> fits on the track.</summary>
    public double FindFreeStart(Track t, double desired, double dur)
    {
        double s = Math.Max(0, desired);
        bool moved = true;
        while (moved)
        {
            moved = false;
            foreach (var c in t.Clips.OrderBy(c => c.Start))
            {
                if (s < c.End - 1e-6 && s + dur > c.Start + 1e-6) { s = c.End; moved = true; }
            }
        }
        return s;
    }

    public Track AddTrack(TrackKind kind)
    {
        int n = Project.Tracks.Count(t => t.Kind == kind) + 1;
        var t = new Track { Kind = kind, Name = (kind == TrackKind.Video ? "V" : "A") + n };
        if (kind == TrackKind.Video) Project.Tracks.Insert(0, t);
        else Project.Tracks.Add(t);
        return t;
    }

    public bool RemoveTrack(Track t)
    {
        if (t.Clips.Count > 0) return false;
        if (Project.Tracks.Count(x => x.Kind == t.Kind) <= 1) return false;
        return Project.Tracks.Remove(t);
    }

    public Clip AddMediaClip(MediaItem m, Track track, double start, double? inPoint = null, double? outPoint = null)
    {
        double i = Math.Clamp(inPoint ?? 0, 0, Math.Max(0, m.Duration - MinClip));
        double o = Math.Clamp(outPoint ?? m.Duration, i + MinClip, Math.Max(i + MinClip, m.Duration));
        var c = new Clip
        {
            Kind = ClipKind.Media, MediaId = m.Id, Name = m.Name,
            In = i, SourceLength = o - i,
            Start = FindFreeStart(track, start, o - i)
        };
        track.Clips.Add(c);
        return c;
    }

    public Clip AddTextClip(Track track, double start, string text = "Your text", double dur = 4)
    {
        var c = new Clip
        {
            Kind = ClipKind.Text, Name = "Text", Text = text, TextDuration = dur,
            TransitionIn = TransitionType.Fade, TransitionOut = TransitionType.Fade,
            Start = FindFreeStart(track, start, dur)
        };
        track.Clips.Add(c);
        return c;
    }

    public bool MoveClip(Clip c, Track target, double newStart)
    {
        var from = Project.TrackOf(c);
        if (from == null || from.Locked || target.Locked) return false;
        if (c.Kind == ClipKind.Text && target.Kind != TrackKind.Video) return false;
        newStart = Math.Max(0, newStart);
        if (!CanPlace(target, newStart, c.Duration, c)) return false;
        if (!ReferenceEquals(from, target)) { from.Clips.Remove(c); target.Clips.Add(c); }
        c.Start = newStart;
        return true;
    }

    public bool TrimLeft(Clip c, double newStart)
    {
        var t = Project.TrackOf(c);
        if (t == null || t.Locked) return false;
        newStart = Math.Min(newStart, c.End - MinClip);
        newStart = Math.Max(0, newStart);
        double delta = newStart - c.Start;

        if (c.Kind == ClipKind.Text)
        {
            if (!CanPlace(t, newStart, c.End - newStart, c)) return false;
            c.TextDuration = c.End - newStart; c.Start = newStart;
            return true;
        }
        double newIn = c.In + delta * c.Speed;
        if (newIn < 0) { delta = -c.In / c.Speed; newIn = 0; newStart = c.Start + delta; }
        double newDur = c.End - newStart;
        if (!CanPlace(t, newStart, newDur, c)) return false;
        c.SourceLength = newDur * c.Speed;
        c.In = newIn;
        c.Start = newStart;
        return true;
    }

    public bool TrimRight(Clip c, double newEnd)
    {
        var t = Project.TrackOf(c);
        if (t == null || t.Locked) return false;
        double newDur = Math.Max(MinClip, newEnd - c.Start);
        if (c.Kind == ClipKind.Text)
        {
            if (!CanPlace(t, c.Start, newDur, c)) return false;
            c.TextDuration = newDur; return true;
        }
        var m = Project.FindMedia(c.MediaId);
        double srcLen = newDur * c.Speed;
        if (m != null && !m.IsImage) srcLen = Math.Min(srcLen, Math.Max(MinClip, m.Duration - c.In));
        newDur = srcLen / c.Speed;
        if (!CanPlace(t, c.Start, newDur, c)) return false;
        c.SourceLength = srcLen;
        return true;
    }

    /// <summary>Changes speed keeping the clip start; refuses if it would overlap a neighbour.</summary>
    public bool SetSpeed(Clip c, double speed)
    {
        var t = Project.TrackOf(c);
        if (t == null || c.Kind == ClipKind.Text) return false;
        speed = Math.Clamp(speed, 0.1, 8);
        double newDur = c.SourceLength / speed;
        if (!CanPlace(t, c.Start, newDur, c)) return false;
        c.Speed = speed;
        return true;
    }

    public Clip? Split(Clip c, double time)
    {
        var t = Project.TrackOf(c);
        if (t == null || t.Locked) return null;
        if (time <= c.Start + MinClip / 2 || time >= c.End - MinClip / 2) return null;

        var right = Clone(c);
        right.Id = Guid.NewGuid();
        double leftDur = time - c.Start;
        if (c.Kind == ClipKind.Text)
        {
            right.TextDuration = c.End - time;
            c.TextDuration = leftDur;
        }
        else
        {
            double used = leftDur * c.Speed;
            right.In = c.In + used;
            right.SourceLength = c.SourceLength - used;
            c.SourceLength = used;
        }
        right.Start = time;
        right.TransitionIn = TransitionType.None;
        c.TransitionOut = TransitionType.None;
        right.AudioFadeIn = 0; c.AudioFadeOut = 0;
        t.Clips.Add(right);
        return right;
    }

    public void Delete(Clip c) => Project.TrackOf(c)?.Clips.Remove(c);

    /// <summary>Deletes the clip and closes the gap on the same track.</summary>
    public void RippleDelete(Clip c)
    {
        var t = Project.TrackOf(c);
        if (t == null || t.Locked) return;
        double gap = c.Duration, end = c.End;
        t.Clips.Remove(c);
        foreach (var o in t.Clips.Where(o => o.Start >= end - 1e-6)) o.Start -= gap;
    }

    public static Clip Clone(Clip c)
    {
        var n = (Clip)typeof(Clip).GetMethod("MemberwiseClone",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(c, null)!;
        n.Effects = c.Effects.Select(e => new ClipEffect { Type = e.Type, Amount = e.Amount }).ToList();
        return n;
    }
}

public sealed class UndoManager
{
    readonly List<string> _undo = new();
    readonly List<string> _redo = new();
    string? _lastKey;
    DateTime _lastTime;
    const int Max = 100;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Clear() { _undo.Clear(); _redo.Clear(); _lastKey = null; }

    /// <summary>Always stores a restore point (call BEFORE mutating).</summary>
    public void Checkpoint(Project p)
    {
        _undo.Add(ProjectSerializer.Serialize(p));
        if (_undo.Count > Max) _undo.RemoveAt(0);
        _redo.Clear();
        _lastKey = null;
    }

    /// <summary>For slider drags: one restore point per burst of changes with the same key.</summary>
    public void Coalesced(Project p, string key)
    {
        if (key == _lastKey && (DateTime.UtcNow - _lastTime).TotalSeconds < 1.0) { _lastTime = DateTime.UtcNow; return; }
        Checkpoint(p);
        _lastKey = key;
        _lastTime = DateTime.UtcNow;
    }

    public Project? Undo(Project current)
    {
        if (_undo.Count == 0) return null;
        _redo.Add(ProjectSerializer.Serialize(current));
        var s = _undo[^1]; _undo.RemoveAt(_undo.Count - 1);
        _lastKey = null;
        return ProjectSerializer.Deserialize(s);
    }

    public Project? Redo(Project current)
    {
        if (_redo.Count == 0) return null;
        _undo.Add(ProjectSerializer.Serialize(current));
        var s = _redo[^1]; _redo.RemoveAt(_redo.Count - 1);
        _lastKey = null;
        return ProjectSerializer.Deserialize(s);
    }
}
