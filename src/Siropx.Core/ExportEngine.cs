using System.Globalization;
using System.Text;

namespace Siropx.Core;

public enum ContainerFormat { Mp4, Mkv, Mov }
public enum VideoCodec { H264, H265 }
public enum EncoderKind { Cpu, Nvenc, Qsv, Amf }
public enum RenderKind { Export, PreviewVideo, PreviewFrame }

public sealed class ExportSettings
{
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public double Fps { get; set; } = 30;
    public ContainerFormat Container { get; set; } = ContainerFormat.Mp4;
    public VideoCodec Codec { get; set; } = VideoCodec.H264;
    public EncoderKind Encoder { get; set; } = EncoderKind.Cpu;
    /// <summary>CRF / CQ value. Lower = better quality (14..32).</summary>
    public int Quality { get; set; } = 20;
    public int AudioKbps { get; set; } = 192;
    public string Preset { get; set; } = "medium";
    public bool UseProxies { get; set; }
    public bool IncludeAudio { get; set; } = true;

    public string Extension => Container switch
    {
        ContainerFormat.Mkv => ".mkv",
        ContainerFormat.Mov => ".mov",
        _ => ".mp4"
    };
}

public sealed class RenderJob
{
    public List<string> Args { get; } = new();
    public List<string> Warnings { get; } = new();
    public string WorkDir { get; set; } = "";
    public double Duration { get; set; }
    public string FilterGraph { get; set; } = "";
    public void Cleanup()
    {
        try { if (Directory.Exists(WorkDir)) Directory.Delete(WorkDir, true); } catch { }
    }
}

public sealed class ExportException : Exception
{
    public string FilterGraph { get; }
    public ExportException(string message, string graph) : base(message) => FilterGraph = graph;
}

public static class FontResolver
{
    public static string? Resolve(string name)
    {
        var n = (name ?? "arial").Trim().ToLowerInvariant().Replace(" ", "");
        var dirs = new List<string>();
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (!string.IsNullOrEmpty(win)) dirs.Add(win);
        dirs.Add("/usr/share/fonts/truetype/dejavu");
        dirs.Add("/usr/share/fonts/truetype/liberation");
        dirs.Add("/Library/Fonts");
        foreach (var d in dirs)
        {
            if (!Directory.Exists(d)) continue;
            var f = Path.Combine(d, n + ".ttf");
            if (File.Exists(f)) return f;
        }
        foreach (var d in dirs)
        {
            foreach (var fallback in new[] { "arial.ttf", "segoeui.ttf", "DejaVuSans.ttf", "LiberationSans-Regular.ttf" })
            {
                var f = Path.Combine(d, fallback);
                if (File.Exists(f)) return f;
            }
        }
        return null;
    }
}

/// <summary>
/// Turns a <see cref="Project"/> into a single real ffmpeg command (inputs + filter_complex)
/// and runs it. Nothing here is simulated: preview frames, preview clips and the final
/// export all use the same graph builder.
/// </summary>
public sealed class ExportEngine
{
    readonly FfmpegTools _tools;
    public ExportEngine(FfmpegTools tools) => _tools = tools;

    static string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    static string EscPath(string p) => p.Replace('\\', '/').Replace(":", "\\:");

    static string ColorHex(string c)
    {
        c = (c ?? "#FFFFFF").Trim();
        if (c.StartsWith("#")) c = c[1..];
        if (c.Length == 8) c = c[2..];            // drop WPF-style alpha
        if (c.Length != 6) c = "FFFFFF";
        return "0x" + c;
    }

    sealed class Win
    {
        public Clip C = null!;
        public Track T = null!;
        public MediaItem? M;
        public double Start, In, SrcLen, Dur;           // video window (may be extended to keep transitions intact)
        public double AStart, ADur, ALead;              // audio window (exact visible part)
        public TransitionType TIn, TOut;
        public double DIn, DOut;
        public int Input = -1;
        public bool NeedV, NeedA;
    }

    static string MakeWorkDir()
    {
        var bases = new[] { Path.GetTempPath(), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) };
        var root = bases.FirstOrDefault(b => !string.IsNullOrEmpty(b) && !b.Contains('\'')) ?? bases[0];
        var d = Path.Combine(root, "siropx-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(d);
        return d;
    }

    static IEnumerable<string> Atempo(double sp)
    {
        while (sp > 2.0) { yield return "atempo=2.0"; sp /= 2.0; }
        while (sp < 0.5) { yield return "atempo=0.5"; sp /= 0.5; }
        if (Math.Abs(sp - 1) > 1e-4) yield return "atempo=" + F(sp);
    }

    static string SlideOffset(Win w, bool horizontal, string dim)
    {
        double s = w.Start, e = w.Start + w.Dur;
        var pin = $"(1-clip((t-{F(s)})/{F(w.DIn)},0,1))";
        var pout = $"clip((t-{F(e - w.DOut)})/{F(w.DOut)},0,1)";
        var sb = new StringBuilder();
        switch (w.TIn)
        {
            case TransitionType.SlideLeft when horizontal: sb.Append($"+{dim}*{pin}"); break;
            case TransitionType.SlideRight when horizontal: sb.Append($"-{dim}*{pin}"); break;
            case TransitionType.SlideUp when !horizontal: sb.Append($"+{dim}*{pin}"); break;
            case TransitionType.SlideDown when !horizontal: sb.Append($"-{dim}*{pin}"); break;
        }
        switch (w.TOut)
        {
            case TransitionType.SlideLeft when horizontal: sb.Append($"-{dim}*{pout}"); break;
            case TransitionType.SlideRight when horizontal: sb.Append($"+{dim}*{pout}"); break;
            case TransitionType.SlideUp when !horizontal: sb.Append($"-{dim}*{pout}"); break;
            case TransitionType.SlideDown when !horizontal: sb.Append($"+{dim}*{pout}"); break;
        }
        return sb.ToString();
    }

    static bool IsFadeLike(TransitionType t) =>
        t is TransitionType.Fade or TransitionType.ZoomIn;

    static string EffectFilter(ClipEffect e) => e.Type switch
    {
        EffectType.Blur => $"gblur=sigma={F(Math.Max(0.1, e.Amount * 2))}",
        EffectType.Grayscale => "hue=s=0",
        EffectType.Sepia => "colorchannelmixer=.393:.769:.189:0:.349:.686:.168:0:.272:.534:.131",
        EffectType.Negative => "negate",
        EffectType.Vignette => "vignette=angle=PI/4",
        EffectType.Sharpen => $"unsharp=5:5:{F(Math.Clamp(e.Amount / 3.0, 0.2, 3))}:5:5:0",
        EffectType.FlipH => "hflip",
        EffectType.FlipV => "vflip",
        EffectType.Noise => $"noise=alls={F(Math.Clamp(e.Amount * 6, 1, 60))}:allf=t",
        EffectType.Pixelate => $"pixelize=w={F(Math.Clamp(Math.Round(e.Amount * 6), 2, 60))}:h={F(Math.Clamp(Math.Round(e.Amount * 6), 2, 60))}",
        EffectType.RgbSplit => $"rgbashift=rh={F(Math.Round(e.Amount * 3))}:bh={F(-Math.Round(e.Amount * 3))}",
        EffectType.Warm => "colorbalance=rs=.2:bs=-.2:rm=.15:bm=-.15",
        EffectType.Cool => "colorbalance=rs=-.2:bs=.2:rm=-.15:bm=.15",
        EffectType.Vintage => "curves=preset=vintage",
        _ => "null"
    };

    /// <summary>Wipes and iris: mask the alpha plane, only while the transition runs.</summary>
    static string? MaskFilter(TransitionType t, double start, double dur, bool isOut)
    {
        // q goes 0 -> 1 for an in-transition and 1 -> 0 for an out-transition (= visible part).
        var q = isOut ? $"(1-clip((T-{F(start)})/{F(dur)},0,1))" : $"clip((T-{F(start)})/{F(dur)},0,1)";
        string? keep = t switch
        {
            TransitionType.WipeRight => $"lt(X,W*{q})",
            TransitionType.WipeLeft => $"gte(X,W*(1-{q}))",
            TransitionType.WipeDown => $"lt(Y,H*{q})",
            TransitionType.WipeUp => $"gte(Y,H*(1-{q}))",
            TransitionType.Iris => $"lt(hypot(X-W/2,Y-H/2),hypot(W/2,H/2)*{q})",
            _ => null
        };
        if (keep == null) return null;
        var when = isOut ? $"gte(t,{F(start)})" : $"lt(t,{F(start + dur)})";
        return $"geq=lum='lum(X,Y)':cb='cb(X,Y)':cr='cr(X,Y)':a='alpha(X,Y)*{keep}':enable='{when}'";
    }

    /// <summary>
    /// Builds the ffmpeg command for the timeline range [rangeStart, rangeEnd).
    /// </summary>
    public RenderJob BuildJob(Project p, ExportSettings s, string outputPath,
                              double rangeStart, double rangeEnd, RenderKind kind)
    {
        var job = new RenderJob { WorkDir = MakeWorkDir() };
        double total = rangeEnd - rangeStart;
        if (total <= 0.0001) throw new InvalidOperationException("Nothing to render: the timeline range is empty.");
        job.Duration = total;

        int W = s.Width, H = s.Height;
        W -= W % 2; H -= H % 2;
        double fps = s.Fps;
        double ratio = H / (double)p.Height;
        bool wantAudio = s.IncludeAudio && kind != RenderKind.PreviewFrame;

        // ---- 1. cut every clip down to the render window -------------------
        var wins = new List<Win>();
        foreach (var t in p.Tracks)
        {
            foreach (var c in t.Clips)
            {
                double cs = c.Start, ce = c.End;
                if (ce <= rangeStart + 1e-6 || cs >= rangeEnd - 1e-6) continue;
                double ws = Math.Max(cs, rangeStart), we = Math.Min(ce, rangeEnd);

                // Transition length is a property of the whole clip, not of the render window.
                double dTrans = Math.Min(c.TransitionDuration, c.Duration / 2);
                bool useTrans = dTrans >= 0.05;
                // If the window starts/ends inside a transition, extend the window so the
                // transition still plays correctly (preview frames and partial exports).
                double xs = ws, xe = we;
                if (useTrans && ws > cs + 1e-6 && ws - cs < dTrans - 1e-6 && c.TransitionIn != TransitionType.None) xs = cs;
                if (useTrans && we < ce - 1e-6 && ce - we < dTrans - 1e-6 && c.TransitionOut != TransitionType.None) xe = ce;

                var w = new Win
                {
                    C = c, T = t,
                    Start = xs - rangeStart, Dur = xe - xs,
                    In = c.In + (xs - cs) * c.Speed, SrcLen = (xe - xs) * c.Speed,
                    AStart = ws - rangeStart, ADur = we - ws, ALead = ws - xs,
                    TIn = useTrans && xs <= cs + 1e-6 ? c.TransitionIn : TransitionType.None,
                    TOut = useTrans && xe >= ce - 1e-6 ? c.TransitionOut : TransitionType.None,
                    DIn = dTrans, DOut = dTrans
                };

                if (c.Kind == ClipKind.Media)
                {
                    w.M = p.FindMedia(c.MediaId);
                    if (w.M == null || w.M.Missing)
                    {
                        job.Warnings.Add($"Missing media for clip '{c.Name}' - skipped.");
                        continue;
                    }
                }
                wins.Add(w);
            }
        }

        // ---- 2. inputs ------------------------------------------------------
        var a = job.Args;
        a.AddRange(new[] { "-y", "-hide_banner", "-loglevel", "error", "-progress", "pipe:1", "-nostats" });
        int nIn = 0;
        foreach (var w in wins.Where(x => x.M != null))
        {
            var m = w.M!;
            w.NeedV = w.T.Kind == TrackKind.Video && !w.T.Hidden && m.HasVideo;
            w.NeedA = wantAudio && !w.T.Muted && m.HasAudio && !m.IsImage && w.C.Volume > 0.001;
            if (!w.NeedV && !w.NeedA) continue;
            w.Input = nIn++;
            var path = s.UseProxies && m.ProxyPath != null && File.Exists(m.ProxyPath) ? m.ProxyPath : m.Path;
            if (m.IsImage)
                a.AddRange(new[] { "-loop", "1", "-framerate", F(fps), "-t", F(w.Dur), "-i", path });
            else
                a.AddRange(new[] { "-ss", F(w.In), "-t", F(w.SrcLen), "-i", path });
        }

        // ---- 3. video graph ---------------------------------------------------
        var fg = new List<string>();
        string cur = "v0";
        fg.Add($"color=c=black:s={W}x{H}:r={F(fps)}:d={F(total)},format=yuv420p[v0]");
        int k = 0;

        foreach (var track in p.Tracks.Where(t => t.Kind == TrackKind.Video && !t.Hidden).Reverse())
        {
            foreach (var w in wins.Where(x => ReferenceEquals(x.T, track)).OrderBy(x => x.Start))
            {
                var c = w.C;
                double S = w.Start, E = w.Start + w.Dur;
                string next = $"v{k + 1}";

                if (c.Kind == ClipKind.Text)
                {
                    if (string.IsNullOrWhiteSpace(c.Text)) continue;
                    var txtFile = Path.Combine(job.WorkDir, $"t{k}.txt");
                    File.WriteAllText(txtFile, c.Text, new UTF8Encoding(false));
                    var font = FontResolver.Resolve(c.FontName);
                    if (font == null) job.Warnings.Add("No font file found for text; drawtext may fail.");

                    var sb = new StringBuilder($"[{cur}]drawtext=");
                    if (font != null) sb.Append($"fontfile='{EscPath(font)}':");
                    sb.Append($"textfile='{EscPath(txtFile)}':expansion=none");
                    sb.Append($":fontsize={F(Math.Max(4, c.FontSize * ratio))}:fontcolor={ColorHex(c.Color)}");
                    sb.Append($":x='(w-text_w)/2+{F(c.PosX * ratio)}{SlideOffset(w, true, "w")}'");
                    sb.Append($":y='(h-text_h)/2+{F(c.PosY * ratio)}{SlideOffset(w, false, "h")}'");
                    if (c.TextBox) sb.Append($":box=1:boxcolor=black@0.55:boxborderw={F(14 * ratio)}");
                    if (c.TextShadow) sb.Append(":shadowcolor=black@0.7:shadowx=2:shadowy=2");

                    var alpha = new StringBuilder();
                    if (c.Opacity < 0.999) alpha.Append(F(c.Opacity)); else alpha.Append('1');
                    if (IsFadeLike(w.TIn)) alpha.Append($"*min(1,(t-{F(S)})/{F(w.DIn)})");
                    if (IsFadeLike(w.TOut)) alpha.Append($"*min(1,({F(E)}-t)/{F(w.DOut)})");
                    if (alpha.ToString() != "1") sb.Append($":alpha='{alpha}'");
                    sb.Append($":enable='between(t,{F(S)},{F(E)})'[{next}]");
                    fg.Add(sb.ToString());
                    cur = next; k++;
                    continue;
                }

                if (w.Input < 0 || !w.NeedV) continue;
                var v = new StringBuilder($"[{w.Input}:v]");
                v.Append($"setpts=(PTS-STARTPTS)/{F(c.Speed)},fps={F(fps)}");
                v.Append($",scale={W}:{H}:force_original_aspect_ratio=decrease:flags=bicubic");
                if (w.TIn == TransitionType.ZoomIn)
                {
                    var z = $"(0.5+0.5*min(1,t/{F(w.DIn)}))";
                    v.Append($",scale=w='trunc(iw*{F(c.Scale)}*{z}/2)*2':h='trunc(ih*{F(c.Scale)}*{z}/2)*2':eval=frame");
                }
                else
                {
                    v.Append($",scale=trunc(iw*{F(c.Scale)}/2)*2:trunc(ih*{F(c.Scale)}/2)*2");
                }
                v.Append(",setsar=1,format=yuva420p");

                if (Math.Abs(c.Brightness) > 1e-3 || Math.Abs(c.Contrast - 1) > 1e-3 || Math.Abs(c.Saturation - 1) > 1e-3)
                    v.Append($",eq=brightness={F(c.Brightness)}:contrast={F(c.Contrast)}:saturation={F(c.Saturation)}");
                foreach (var e in c.Effects) v.Append(',').Append(EffectFilter(e));
                if (Math.Abs(c.Rotation) > 0.01)
                {
                    var ang = $"{F(c.Rotation)}*PI/180";
                    v.Append($",rotate=a={ang}:ow=rotw({ang}):oh=roth({ang}):c=none");
                }
                if (c.Opacity < 0.999) v.Append($",colorchannelmixer=aa={F(c.Opacity)}");

                switch (w.TIn)
                {
                    case TransitionType.Fade:
                    case TransitionType.ZoomIn: v.Append($",fade=t=in:st=0:d={F(w.DIn)}:alpha=1"); break;
                    case TransitionType.DipToBlack: v.Append($",fade=t=in:st=0:d={F(w.DIn)}:color=black"); break;
                    case TransitionType.DipToWhite: v.Append($",fade=t=in:st=0:d={F(w.DIn)}:color=white"); break;
                }
                switch (w.TOut)
                {
                    case TransitionType.Fade:
                    case TransitionType.ZoomIn: v.Append($",fade=t=out:st={F(w.Dur - w.DOut)}:d={F(w.DOut)}:alpha=1"); break;
                    case TransitionType.DipToBlack: v.Append($",fade=t=out:st={F(w.Dur - w.DOut)}:d={F(w.DOut)}:color=black"); break;
                    case TransitionType.DipToWhite: v.Append($",fade=t=out:st={F(w.Dur - w.DOut)}:d={F(w.DOut)}:color=white"); break;
                }
                var maskIn = MaskFilter(w.TIn, 0, w.DIn, false);
                var maskOut = MaskFilter(w.TOut, w.Dur - w.DOut, w.DOut, true);
                if (maskIn != null || maskOut != null) v.Append(",format=yuva420p");
                if (maskIn != null) v.Append(',').Append(maskIn);
                if (maskOut != null) v.Append(',').Append(maskOut);
                v.Append($",setpts=PTS+{F(S)}/TB[cv{k}]");
                fg.Add(v.ToString());

                var x = $"(main_w-overlay_w)/2+{F(c.PosX * ratio)}{SlideOffset(w, true, "main_w")}";
                var y = $"(main_h-overlay_h)/2+{F(c.PosY * ratio)}{SlideOffset(w, false, "main_h")}";
                fg.Add($"[{cur}][cv{k}]overlay=x='{x}':y='{y}':eof_action=pass:eval=frame:enable='between(t,{F(S)},{F(E)})'[{next}]");
                cur = next; k++;
            }
        }
        fg.Add($"[{cur}]format={(kind == RenderKind.PreviewFrame ? "rgb24" : "yuv420p")}[vout]");

        // ---- 4. audio graph -----------------------------------------------------
        bool hasAudioOut = false;
        if (wantAudio)
        {
            var labels = new List<string>();
            int an = 0;
            foreach (var w in wins.Where(x => x.NeedA && x.Input >= 0))
            {
                var c = w.C;
                var sb = new StringBuilder($"[{w.Input}:a]aresample=48000,aformat=sample_fmts=fltp:channel_layouts=stereo,asetpts=PTS-STARTPTS");
                foreach (var f in Atempo(c.Speed)) sb.Append(',').Append(f);
                if (w.ALead > 1e-6 || Math.Abs(w.ADur - w.Dur) > 1e-6)
                    sb.Append($",atrim=start={F(w.ALead)}:end={F(w.ALead + w.ADur)},asetpts=PTS-STARTPTS");
                double vol = c.Volume * w.T.Volume;
                if (Math.Abs(vol - 1) > 1e-3) sb.Append($",volume={F(vol)}");
                if (c.AudioFadeIn > 0.01) sb.Append($",afade=t=in:st=0:d={F(Math.Min(c.AudioFadeIn, w.ADur))}");
                if (c.AudioFadeOut > 0.01)
                {
                    var d = Math.Min(c.AudioFadeOut, w.ADur);
                    sb.Append($",afade=t=out:st={F(w.ADur - d)}:d={F(d)}");
                }
                if (w.AStart > 0.001) sb.Append($",adelay={(long)Math.Round(w.AStart * 1000)}:all=1");
                sb.Append($"[a{an}]");
                fg.Add(sb.ToString());
                labels.Add($"[a{an}]");
                an++;
            }
            fg.Add($"anullsrc=r=48000:cl=stereo,atrim=duration={F(total)}[asil]");
            fg.Add($"[asil]{string.Concat(labels)}amix=inputs={labels.Count + 1}:normalize=0:duration=first:dropout_transition=0," +
                   $"volume={F(p.MasterVolume)},alimiter=limit=0.97[aout]");
            hasAudioOut = true;
        }

        job.FilterGraph = string.Join(";\n", fg);
        var scriptPath = Path.Combine(job.WorkDir, "filter.txt");
        File.WriteAllText(scriptPath, job.FilterGraph, new UTF8Encoding(false));
        a.Add(_tools.UsesNewFilterFileSyntax ? "-/filter_complex" : "-filter_complex_script");
        a.Add(scriptPath);

        // ---- 5. maps + encoder ------------------------------------------------------
        a.AddRange(new[] { "-map", "[vout]" });
        if (hasAudioOut) a.AddRange(new[] { "-map", "[aout]" });

        switch (kind)
        {
            case RenderKind.PreviewFrame:
                a.AddRange(new[] { "-frames:v", "1", "-an" });
                break;
            case RenderKind.PreviewVideo:
                a.AddRange(new[] { "-r", F(fps), "-t", F(total), "-c:v", "libx264", "-preset", "ultrafast",
                                   "-crf", "30", "-pix_fmt", "yuv420p" });
                if (hasAudioOut) a.AddRange(new[] { "-c:a", "aac", "-b:a", "128k" });
                a.AddRange(new[] { "-movflags", "+faststart" });
                break;
            default:
                a.AddRange(new[] { "-r", F(fps), "-t", F(total) });
                a.AddRange(EncoderArgs(s));
                if (hasAudioOut) a.AddRange(new[] { "-c:a", "aac", "-b:a", s.AudioKbps + "k" });
                if (s.Container != ContainerFormat.Mkv) a.AddRange(new[] { "-movflags", "+faststart" });
                break;
        }
        a.Add(outputPath);
        return job;
    }

    static IEnumerable<string> EncoderArgs(ExportSettings s)
    {
        bool h265 = s.Codec == VideoCodec.H265;
        string q = s.Quality.ToString(CultureInfo.InvariantCulture);
        var l = new List<string>();
        switch (s.Encoder)
        {
            case EncoderKind.Nvenc:
                l.AddRange(new[] { "-c:v", h265 ? "hevc_nvenc" : "h264_nvenc", "-preset", "p5", "-rc", "vbr", "-cq", q, "-b:v", "0", "-pix_fmt", "yuv420p" });
                break;
            case EncoderKind.Qsv:
                l.AddRange(new[] { "-c:v", h265 ? "hevc_qsv" : "h264_qsv", "-global_quality", q, "-pix_fmt", "nv12" });
                break;
            case EncoderKind.Amf:
                l.AddRange(new[] { "-c:v", h265 ? "hevc_amf" : "h264_amf", "-quality", "quality", "-rc", "cqp", "-qp_i", q, "-qp_p", q, "-pix_fmt", "yuv420p" });
                break;
            default:
                l.AddRange(new[] { "-c:v", h265 ? "libx265" : "libx264", "-preset", s.Preset, "-crf", q, "-pix_fmt", "yuv420p" });
                break;
        }
        if (h265 && s.Container != ContainerFormat.Mkv) { l.Add("-tag:v"); l.Add("hvc1"); }
        return l;
    }

    public async Task RunAsync(RenderJob job, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        try
        {
            var (code, err) = await ProcessRunner.RunAsync(_tools.FfmpegPath, job.Args, line =>
            {
                if ((line.StartsWith("out_time_us=") || line.StartsWith("out_time_ms=")) &&
                    long.TryParse(line.AsSpan(12), out var us) && job.Duration > 0)
                    progress?.Report(Math.Clamp(us / 1e6 / job.Duration, 0, 1));
            }, ct);
            if (code != 0)
                throw new ExportException("ffmpeg failed (exit " + code + "):\n" + err.Trim(), job.FilterGraph);
            progress?.Report(1);
        }
        finally { job.Cleanup(); }
    }
}
