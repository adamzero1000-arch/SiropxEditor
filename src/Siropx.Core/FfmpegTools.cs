using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Siropx.Core;

public sealed class FfmpegTools
{
    public string FfmpegPath { get; }
    public string FfprobePath { get; }
    public string VersionText { get; private set; } = "";
    /// <summary>True when ffmpeg supports "-/filter_complex file" (7.0+ or git builds).</summary>
    public bool UsesNewFilterFileSyntax { get; private set; }

    FfmpegTools(string ffmpeg, string ffprobe)
    {
        FfmpegPath = ffmpeg;
        FfprobePath = ffprobe;
    }

    static string Exe(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    /// <summary>Looks next to the app (./ffmpeg/ then ./) and then in PATH.</summary>
    public static FfmpegTools Locate(string? extraDir = null)
    {
        var dirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(extraDir)) dirs.Add(extraDir!);
        dirs.Add(Path.Combine(AppContext.BaseDirectory, "ffmpeg"));
        dirs.Add(AppContext.BaseDirectory);
        foreach (var p in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (!string.IsNullOrWhiteSpace(p)) dirs.Add(p.Trim('"'));

        foreach (var d in dirs)
        {
            try
            {
                var ff = Path.Combine(d, Exe("ffmpeg"));
                var fp = Path.Combine(d, Exe("ffprobe"));
                if (File.Exists(ff) && File.Exists(fp))
                {
                    var t = new FfmpegTools(ff, fp);
                    t.ReadVersion();
                    return t;
                }
            }
            catch { /* ignore bad PATH entries */ }
        }
        throw new FileNotFoundException(
            "ffmpeg / ffprobe not found. Put ffmpeg.exe and ffprobe.exe in the 'ffmpeg' folder next to the app, or add them to PATH.");
    }

    void ReadVersion()
    {
        var psi = new ProcessStartInfo(FfmpegPath, "-version")
        {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true
        };
        using var p = Process.Start(psi)!;
        var first = p.StandardOutput.ReadLine() ?? "";
        p.WaitForExit(5000);
        VersionText = first;
        var m = Regex.Match(first, @"version\s+(\d+)");
        if (m.Success) UsesNewFilterFileSyntax = int.Parse(m.Groups[1].Value) >= 7;
        else UsesNewFilterFileSyntax = true; // N-xxxxx / git builds are recent
    }
}

public static class ProcessRunner
{
    public static async Task<(int Code, string StdErr)> RunAsync(
        string exe, IEnumerable<string> args, Action<string>? onStdoutLine = null,
        CancellationToken ct = default, bool captureStdout = false, StringBuilder? stdoutSink = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = psi };
        proc.Start();
        using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(true); } catch { } });

        var err = new StringBuilder();
        var errTask = Task.Run(async () =>
        {
            string? l;
            while ((l = await proc.StandardError.ReadLineAsync()) != null)
            {
                lock (err) { if (err.Length < 20000) err.AppendLine(l); }
            }
        });
        var outTask = Task.Run(async () =>
        {
            string? l;
            while ((l = await proc.StandardOutput.ReadLineAsync()) != null)
            {
                stdoutSink?.AppendLine(l);
                onStdoutLine?.Invoke(l);
            }
        });

        await proc.WaitForExitAsync(CancellationToken.None);
        await Task.WhenAll(errTask, outTask);
        ct.ThrowIfCancellationRequested();
        return (proc.ExitCode, err.ToString());
    }
}
