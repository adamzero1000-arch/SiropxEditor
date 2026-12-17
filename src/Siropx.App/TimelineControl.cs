using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Siropx.Core;
using Siropx.Core.ViewModels;

namespace Siropx.UI;

/// <summary>
/// The multitrack timeline. All geometry comes from <see cref="TimelineLayout"/> (tested in Core);
/// this class only draws and forwards mouse input to the view model.
/// </summary>
public sealed class TimelineControl : FrameworkElement
{
    enum Drag { None, Scrub, Move, TrimLeft, TrimRight }

    MainViewModel? _vm;
    Drag _drag;
    Clip? _dragClip;
    double _grabOffset;
    Point _downPos;
    bool _moved;
    readonly Dictionary<string, BitmapImage?> _images = new();

    static Brush B(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
    static readonly Brush BgBrush = B("#0B0B10");
    static readonly Brush RulerBrush = B("#12121C");
    static readonly Brush RowA = B("#14141E");
    static readonly Brush RowB = B("#10101A");
    static readonly Brush HeaderBrush = B("#1B1B2A");
    static readonly Brush VideoBrush = B("#7C3AED");
    static readonly Brush AudioBrush = B("#0F8F6F");
    static readonly Brush TextClipBrush = B("#C27A0E");
    static readonly Brush MissingBrush = B("#8B1A1A");
    static readonly Brush TextBrush = B("#ECECF4");
    static readonly Brush MutedBrush = B("#9A9AB5");
    static readonly Brush PlayheadBrush = B("#FF4D6D");
    static readonly Brush LineBrush = B("#2C2C40");
    // one colour per audio track so dialogue, effects and music are easy to tell apart
    static readonly Brush[] AudioBrushes = { AudioBrush, B("#1769AA"), B("#8E3A9D"), B("#A34B2A") };
    static readonly Pen FadePen = new(B("#FFFFFF"), 1.2);
    static readonly Pen SelectedPen = new(Brushes.White, 2);
    static readonly Pen LinePen = new(LineBrush, 1);
    static readonly Pen TickPen = new(B("#4A4A66"), 1);
    static readonly Pen PlayheadPen = new(PlayheadBrush, 2);
    static readonly Typeface Face = new("Segoe UI");

    public TimelineControl()
    {
        Focusable = true;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        AllowDrop = true;
    }

    public void Attach(MainViewModel vm)
    {
        _vm = vm;
        vm.TimelineChanged += (_, _) => InvalidateVisual();
    }

    protected override Size MeasureOverride(Size a) =>
        new(double.IsInfinity(a.Width) ? 900 : a.Width, double.IsInfinity(a.Height) ? 300 : a.Height);

    double Dpi => VisualTreeHelper.GetDpi(this).PixelsPerDip;

    FormattedText Text(string s, double size, Brush brush) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, size, brush, Dpi);

    BitmapImage? Img(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (_images.TryGetValue(path, out var bi)) return bi;
        try
        {
            if (!System.IO.File.Exists(path)) { _images[path] = null; return null; }
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.UriSource = new Uri(path);
            b.EndInit();
            b.Freeze();
            _images[path] = b;
            return b;
        }
        catch { _images[path] = null; return null; }
    }

    // ------------------------------------------------------------------ drawing
    protected override void OnRender(DrawingContext dc)
    {
        double W = ActualWidth, H = ActualHeight;
        dc.DrawRectangle(BgBrush, null, new Rect(0, 0, W, H));
        if (_vm == null) return;
        var L = _vm.Layout; var P = _vm.Project;

        // track rows + headers
        for (int i = 0; i < P.Tracks.Count; i++)
        {
            var t = P.Tracks[i];
            double y = L.YOfTrack(i);
            dc.DrawRectangle(i % 2 == 0 ? RowA : RowB, null, new Rect(L.HeaderWidth, y, Math.Max(0, W - L.HeaderWidth), L.TrackHeight));
            dc.DrawRectangle(HeaderBrush, null, new Rect(0, y, L.HeaderWidth, L.TrackHeight));
            dc.DrawLine(LinePen, new Point(0, y + L.TrackHeight), new Point(W, y + L.TrackHeight));
            bool sel = ReferenceEquals(_vm.SelectedTrack, t);
            if (sel) dc.DrawRectangle(VideoBrush, null, new Rect(0, y, 4, L.TrackHeight));
            dc.DrawText(Text(t.Name, 15, TextBrush), new Point(14, y + 8));
            string flags = (t.Muted ? "MUTE " : "") + (t.Hidden ? "HIDDEN " : "") + (t.Locked ? "LOCK" : "");
            dc.DrawText(Text(t.Kind == TrackKind.Video ? "Video " + flags : "Audio " + flags, 10, MutedBrush), new Point(14, y + 31));
        }

        // clips (clipped so they never cover the headers)
        dc.PushClip(new RectangleGeometry(new Rect(L.HeaderWidth, L.RulerHeight, Math.Max(0, W - L.HeaderWidth), Math.Max(0, H - L.RulerHeight))));
        for (int i = 0; i < P.Tracks.Count; i++)
        {
            var t = P.Tracks[i];
            foreach (var c in t.Clips)
            {
                var r = L.ClipRect(c, i);
                if (r.Right < L.HeaderWidth || r.X > W) continue;
                DrawClip(dc, P, t, c, r);
            }
        }
        dc.Pop();

        // ruler
        dc.DrawRectangle(RulerBrush, null, new Rect(0, 0, W, L.RulerHeight));
        dc.DrawLine(LinePen, new Point(0, L.RulerHeight), new Point(W, L.RulerHeight));
        double step = L.TickStep();
        double first = Math.Floor(L.ScrollSec / step) * step;
        for (double t = first; L.XOfTime(t) < W; t += step)
        {
            double x = L.XOfTime(t);
            if (x < L.HeaderWidth - 1) continue;
            dc.DrawLine(TickPen, new Point(x, L.RulerHeight - 9), new Point(x, L.RulerHeight));
            dc.DrawText(Text(TimelineLayout.Timecode(t, P.Fps)[3..], 10, MutedBrush), new Point(x + 3, 4));
        }
        dc.DrawRectangle(HeaderBrush, null, new Rect(0, 0, L.HeaderWidth, L.RulerHeight));
        dc.DrawText(Text("TIMELINE", 10, MutedBrush), new Point(14, 6));

        // playhead
        double px = L.XOfTime(_vm.PlayheadTime);
        if (px >= L.HeaderWidth - 1 && px <= W)
        {
            dc.DrawLine(PlayheadPen, new Point(px, 0), new Point(px, H));
            var tri = new StreamGeometry();
            using (var g = tri.Open())
            {
                g.BeginFigure(new Point(px - 7, 0), true, true);
                g.LineTo(new Point(px + 7, 0), true, false);
                g.LineTo(new Point(px, 12), true, false);
            }
            tri.Freeze();
            dc.DrawGeometry(PlayheadBrush, null, tri);
        }
    }

    void DrawClip(DrawingContext dc, Project P, Track t, Clip c, RectD rd)
    {
        var r = new Rect(rd.X, rd.Y, rd.W, rd.H);
        var media = c.Kind == ClipKind.Media ? P.FindMedia(c.MediaId) : null;
        Brush fill = c.Kind == ClipKind.Text ? TextClipBrush
                   : media != null && media.Missing ? MissingBrush
                   : t.Kind == TrackKind.Audio
                       ? AudioBrushes[Math.Max(0, P.Tracks.Where(x => x.Kind == TrackKind.Audio).ToList().IndexOf(t)) % AudioBrushes.Length]
                       : VideoBrush;
        bool selected = _vm?.SelectedClip != null && ReferenceEquals(_vm.SelectedClip.Model, c);

        dc.DrawRoundedRectangle(fill, selected ? SelectedPen : null, r, 4, 4);

        // waveform on audio clips
        if (t.Kind == TrackKind.Audio && media?.WaveformPath != null && media.Duration > 0)
        {
            var img = Img(media.WaveformPath);
            if (img != null)
            {
                double vx = Math.Clamp(c.In / media.Duration, 0, 1);
                double vw = Math.Clamp(c.SourceLength / media.Duration, 0.001, 1 - vx);
                var brush = new ImageBrush(img)
                {
                    Stretch = Stretch.Fill,
                    Viewbox = new Rect(vx, 0, vw, 1),
                    ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                    Opacity = 0.85
                };
                brush.Freeze();
                dc.DrawRectangle(brush, null, new Rect(r.X + 2, r.Y + 14, Math.Max(0, r.Width - 4), Math.Max(0, r.Height - 18)));
            }
        }
        else if (media?.ThumbPath != null && r.Width > 60)
        {
            var img = Img(media.ThumbPath);
            if (img != null)
            {
                double h = r.Height - 18, w = Math.Min(h * 16 / 9, r.Width - 4);
                dc.DrawImage(img, new Rect(r.X + 2, r.Y + 15, Math.Max(0, w), Math.Max(0, h)));
            }
        }

        // label
        dc.PushClip(new RectangleGeometry(new Rect(r.X, r.Y, r.Width, r.Height)));
        string label = c.Kind == ClipKind.Text ? "T  " + c.Text : c.Name;
        if (Math.Abs(c.Speed - 1) > 0.01) label += $"  {c.Speed:0.##}x";
        dc.DrawText(Text(label, 11, Brushes.White), new Point(r.X + 5, r.Y + 2));
        // audio fade ramps
        if (c.Kind == ClipKind.Media && media?.HasAudio == true && t.Kind == TrackKind.Audio)
        {
            double pps = _vm!.Layout.PxPerSec;
            if (c.AudioFadeIn > 0.01)
                dc.DrawLine(FadePen, new Point(r.X, r.Bottom), new Point(r.X + Math.Min(c.AudioFadeIn * pps, r.Width), r.Y + 15));
            if (c.AudioFadeOut > 0.01)
                dc.DrawLine(FadePen, new Point(r.Right - Math.Min(c.AudioFadeOut * pps, r.Width), r.Y + 15), new Point(r.Right, r.Bottom));
        }
        // transition markers
        if (c.TransitionIn != TransitionType.None)
        {
            double tw = Math.Min(c.TransitionDuration * _vm!.Layout.PxPerSec, r.Width / 2);
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), null, new Rect(r.X, r.Bottom - 6, tw, 6));
        }
        if (c.TransitionOut != TransitionType.None)
        {
            double tw = Math.Min(c.TransitionDuration * _vm!.Layout.PxPerSec, r.Width / 2);
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), null, new Rect(r.Right - tw, r.Bottom - 6, tw, 6));
        }
        if (c.Effects.Count > 0)
            dc.DrawText(Text("fx", 10, Brushes.White), new Point(r.Right - 18, r.Y + 3));
        dc.Pop();
    }

    // ------------------------------------------------------------------ input
    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (_vm == null || e.ChangedButton != MouseButton.Left) return;
        Focus();
        var pos = e.GetPosition(this);
        _downPos = pos; _moved = false;
        var L = _vm.Layout; var P = _vm.Project;
        var hit = L.HitTest(P, pos.X, pos.Y);

        switch (hit.Part)
        {
            case HitPart.Ruler:
                _drag = Drag.Scrub;
                _vm.SetPlayhead(Math.Max(0, L.TimeOfX(pos.X)));
                CaptureMouse();
                break;
            case HitPart.Header:
                _vm.SelectedTrack = hit.Track;
                InvalidateVisual();
                break;
            case HitPart.EmptyTrack:
                _vm.SelectClip(null);
                _vm.SelectedTrack = hit.Track;
                _vm.SetPlayhead(Math.Max(0, L.TimeOfX(pos.X)));
                break;
            case HitPart.Body:
            case HitPart.LeftEdge:
            case HitPart.RightEdge:
                if (_vm.RazorTool)
                {
                    _vm.SelectedTrack = hit.Track;
                    _vm.CutAt(hit.Clip!, L.Snap(P, L.TimeOfX(pos.X), hit.Clip!, _vm.PlayheadTime, _vm.SnapEnabled));
                    break;
                }
                _vm.SelectClip(hit.Clip);
                _vm.SelectedTrack = hit.Track;
                _dragClip = hit.Clip;
                _grabOffset = L.TimeOfX(pos.X) - hit.Clip!.Start;
                _drag = hit.Part == HitPart.LeftEdge ? Drag.TrimLeft : hit.Part == HitPart.RightEdge ? Drag.TrimRight : Drag.Move;
                CaptureMouse();
                break;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_vm == null) return;
        var pos = e.GetPosition(this);
        var L = _vm.Layout; var P = _vm.Project;

        if (_drag == Drag.None)
        {
            var h = L.HitTest(P, pos.X, pos.Y);
            if (_vm.RazorTool && h.Part is HitPart.Body or HitPart.LeftEdge or HitPart.RightEdge) { Cursor = Cursors.Cross; return; }
            Cursor = h.Part is HitPart.LeftEdge or HitPart.RightEdge ? Cursors.SizeWE
                   : h.Part == HitPart.Body ? Cursors.SizeAll : Cursors.Arrow;
            return;
        }

        if (_drag == Drag.Scrub)
        {
            _vm.SetPlayhead(Math.Max(0, L.TimeOfX(pos.X)));
            return;
        }
        if (_dragClip == null) return;
        if (!_moved)
        {
            if (Math.Abs(pos.X - _downPos.X) < 3 && Math.Abs(pos.Y - _downPos.Y) < 3) return;
            _vm.Checkpoint();      // one undo step per drag
            _moved = true;
        }

        double t = L.TimeOfX(pos.X);
        switch (_drag)
        {
            case Drag.Move:
            {
                double start = Math.Max(0, L.SnapMove(P, t - _grabOffset, _dragClip.Duration, _dragClip, _vm.PlayheadTime, _vm.SnapEnabled));
                int ti = L.TrackIndexAtY(P, pos.Y);
                var current = P.TrackOf(_dragClip);
                var target = ti >= 0 ? P.Tracks[ti] : current;
                if (target != null && !_vm.TryMoveClip(_dragClip, target, start) && current != null && !ReferenceEquals(current, target))
                    _vm.TryMoveClip(_dragClip, current, start);
                break;
            }
            case Drag.TrimLeft:
                _vm.TryTrimLeft(_dragClip, L.Snap(P, t, _dragClip, _vm.PlayheadTime, _vm.SnapEnabled));
                break;
            case Drag.TrimRight:
                _vm.TryTrimRight(_dragClip, L.Snap(P, t, _dragClip, _vm.PlayheadTime, _vm.SnapEnabled));
                break;
        }
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (_drag == Drag.None) return;
        ReleaseMouseCapture();
        bool moved = _moved;
        _drag = Drag.None; _dragClip = null; _moved = false;
        if (moved) _vm?.DragFinished();
    }

    // ------------------------------------------------------------------ drag & drop
    public const string MediaFormat = "siropx.media", EffectFormat = "siropx.effect", TransitionFormat = "siropx.transition";

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        if (e.Data.GetDataPresent(DataFormats.FileDrop)) return;   // the window imports files
        e.Effects = DragDropEffects.None;
        e.Handled = true;
        if (_vm == null) return;
        var pos = e.GetPosition(this);
        if (e.Data.GetDataPresent(MediaFormat)) { if (pos.X >= _vm.Layout.HeaderWidth) e.Effects = DragDropEffects.Copy; }
        else if (e.Data.GetDataPresent(EffectFormat) || e.Data.GetDataPresent(TransitionFormat))
        { if (_vm.Layout.HitTest(_vm.Project, pos.X, pos.Y).Clip != null) e.Effects = DragDropEffects.Copy; }
    }

    protected override void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        if (_vm == null || e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Handled = true;
        var pos = e.GetPosition(this);
        var L = _vm.Layout; var P = _vm.Project;
        if (e.Data.GetData(MediaFormat) is MediaItemVM item)
        {
            int ti = L.TrackIndexAtY(P, pos.Y);
            _vm.DropMedia(item, ti >= 0 ? P.Tracks[ti] : null, L.TimeOfX(pos.X));
            return;
        }
        var clip = L.HitTest(P, pos.X, pos.Y).Clip;
        if (clip == null) return;
        if (e.Data.GetData(EffectFormat) is string fx) _vm.DropEffect(clip, fx);
        else if (e.Data.GetData(TransitionFormat) is string tr)
            _vm.DropTransition(clip, tr, L.TimeOfX(pos.X) > clip.Start + clip.Duration / 2);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (_vm == null) return;
        var L = _vm.Layout;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            L.ZoomAt(e.Delta > 0 ? 1.25 : 1 / 1.25, e.GetPosition(this).X);
        }
        else
        {
            L.ScrollSec = Math.Max(0, L.ScrollSec - Math.Sign(e.Delta) * 60 / L.PxPerSec * 2);
        }
        InvalidateVisual();
        e.Handled = true;
    }
}
