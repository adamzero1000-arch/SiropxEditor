using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Siropx.Core;

public sealed class MediaService
{
    static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".bmp", ".webp", ".tif", ".tiff" };

    readonly FfmpegTools _tools;
    public string CacheDir { get; }

    public MediaService(FfmpegTools tools, string cacheDir)
    {
        _tools = tools;
        CacheDir = cacheDir;
        Directory.CreateDirectory(Path.Combine(cacheDir, "media"));
        Directory.CreateDirectory(Path.Combine(cacheDir, "proxy"));
    }

    static double ParseRate(string? s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        var parts = s.Split('/');
        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var a)
            && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var b) && b != 0)
            return a / b;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    static double ParseDouble(JsonElement e, string name)
    {
        if (e.TryGetProperty(name, out var v))
        {
            if (v.ValueKind == JsonValueKind.String &&
                double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
            if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        }
        return 0;
    }

    public async Task<MediaItem> ProbeAsync(string path, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        var (code, err) = await ProcessRunner.RunAsync(_tools.FfprobePath,
            new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", path },
            null, ct, true, sb);
        if (code != 0) throw new InvalidDataException($"ffprobe could not read '{path}': {err}");

        using var doc = JsonDocument.Parse(sb.ToString());
        var root = doc.RootElement;
        var item = new MediaItem { Path = path, Name = Path.GetFileName(path), IsImage = ImageExt.Contains(Path.GetExtension(path)) };

        if (root.TryGetProperty("streams", out var streams))
        {
            foreach (var s in streams.EnumerateArray())
            {
                var type = s.TryGetProperty("codec_type", out var ct2) ? ct2.GetString() : "";
                if (type == "video" && !item.HasVideo)
                {
                    // skip attached cover art in audio files
                    if (s.TryGetProperty("disposition", out var disp) &&
                        disp.TryGetProperty("attached_pic", out var ap) && ap.GetInt32() == 1) continue;
                    item.HasVideo = true;
                    item.Width = s.TryGetProperty("width", out var w) ? w.GetInt32() : 0;
                    item.Height = s.TryGetProperty("height", out var h) ? h.GetInt32() : 0;
                    item.Fps = ParseRate(s.TryGetProperty("avg_frame_rate", out var fr) ? fr.GetString() : null);
                    var sd = ParseDouble(s, "duration");
                    if (sd > item.Duration) item.Duration = sd;
                }
                else if (type == "audio") item.HasAudio = true;
            }
        }
        if (root.TryGetProperty("format", out var fmt))
        {
            var fd = ParseDouble(fmt, "duration");
            if (fd > 0) item.Duration = fd;
        }
        if (item.IsImage) { item.Duration = 5; item.HasAudio = false; }
        if (!item.HasVideo && !item.HasAudio) throw new InvalidDataException($"'{path}' has no audio or video.");
        if (item.Duration <= 0) item.Duration = 5;
        return item;
    }

    public async Task<MediaItem> ImportAsync(string path, CancellationToken ct = default)
    {
        var item = await ProbeAsync(path, ct);
        try { await MakeThumbAsync(item, ct); } catch (OperationCanceledException) { throw; } catch { }
        try { await MakeWaveformAsync(item, ct); } catch (OperationCanceledException) { throw; } catch { }
        return item;
    }

    public async Task MakeThumbAsync(MediaItem m, CancellationToken ct = default)
    {
        if (!m.HasVideo) return;
        var outPath = Path.Combine(CacheDir, "media", m.Id + ".jpg");
        var args = new List<string> { "-y", "-loglevel", "error" };
        if (!m.IsImage) { args.Add("-ss"); args.Add(Math.Min(1.0, m.Duration / 2).ToString("0.###", CultureInfo.InvariantCulture)); }
        args.AddRange(new[] { "-i", m.Path, "-frames:v", "1", "-vf", "scale=192:-2", outPath });
        var (code, _) = await ProcessRunner.RunAsync(_tools.FfmpegPath, args, null, ct);
        if (code == 0 && File.Exists(outPath)) m.ThumbPath = outPath;
    }

    public async Task MakeWaveformAsync(MediaItem m, CancellationToken ct = default)
    {
        if (!m.HasAudio) return;
        var outPath = Path.Combine(CacheDir, "media", m.Id + "_wave.png");
        var args = new[]
        {
            "-y", "-loglevel", "error", "-i", m.Path, "-filter_complex",
            "aformat=channel_layouts=mono,showwavespic=s=2400x120:colors=0xDDD6FE",
            "-frames:v", "1", outPath
        };
        var (code, _) = await ProcessRunner.RunAsync(_tools.FfmpegPath, args, null, ct);
        if (code == 0 && File.Exists(outPath)) m.WaveformPath = outPath;
    }

    /// <summary>Creates a 540p proxy used for faster preview rendering.</summary>
    public async Task MakeProxyAsync(MediaItem m, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (!m.HasVideo || m.IsImage) return;
        var outPath = Path.Combine(CacheDir, "proxy", m.Id + ".mp4");
        var args = new List<string>
        {
            "-y", "-hide_banner", "-loglevel", "error", "-progress", "pipe:1", "-nostats",
            "-i", m.Path, "-vf", "scale=-2:540", "-c:v", "libx264", "-preset", "veryfast", "-crf", "28",
            "-pix_fmt", "yuv420p"
        };
        if (m.HasAudio) { args.AddRange(new[] { "-c:a", "aac", "-b:a", "128k" }); } else args.Add("-an");
        args.Add(outPath);

        var (code, err) = await ProcessRunner.RunAsync(_tools.FfmpegPath, args, line =>
        {
            if (line.StartsWith("out_time_us=") && long.TryParse(line.AsSpan(12), out var us) && m.Duration > 0)
                progress?.Report(Math.Clamp(us / 1e6 / m.Duration, 0, 1));
        }, ct);
        if (code != 0) throw new InvalidOperationException("Proxy generation failed: " + err);
        m.ProxyPath = outPath;
    }
}
