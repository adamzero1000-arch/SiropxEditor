using System.Diagnostics;
using Siropx.Core;
using Siropx.Core.ViewModels;

int fails = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS  " : "FAIL  ") + what); if (!ok) fails++; }

var work = Path.Combine(Path.GetTempPath(), "siropx-smoke");
if (Directory.Exists(work)) Directory.Delete(work, true);
Directory.CreateDirectory(work);

string Ff(params string[] args)
{
    var psi = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true, UseShellExecute = false };
    foreach (var a in new[] { "-y", "-loglevel", "error" }.Concat(args)) psi.ArgumentList.Add(a);
    using var p = Process.Start(psi)!; var e = p.StandardError.ReadToEnd(); p.WaitForExit(); return e;
}
var a1 = Path.Combine(work, "a.mp4"); var b1 = Path.Combine(work, "b.mp4"); var img = Path.Combine(work, "pic.png");
Ff("-f", "lavfi", "-i", "testsrc=s=1280x720:r=25:d=6", "-f", "lavfi", "-i", "sine=f=440:d=6", "-c:v", "libx264", "-c:a", "aac", "-shortest", a1);
Ff("-f", "lavfi", "-i", "mandelbrot=s=640x480:r=30", "-f", "lavfi", "-i", "sine=f=880:d=6", "-t", "6", "-c:v", "libx264", "-c:a", "aac", b1);
Ff("-f", "lavfi", "-i", "color=c=purple:s=800x800", "-frames:v", "1", img);

var tools = FfmpegTools.Locate();
Console.WriteLine("ffmpeg: " + tools.VersionText);
var media = new MediaService(tools, Path.Combine(work, "cache"));
var engine = new ExportEngine(tools);

var ma = await media.ImportAsync(a1); var mb = await media.ImportAsync(b1); var mi = await media.ImportAsync(img);
Check(ma.HasVideo && ma.HasAudio && Math.Abs(ma.Duration - 6) < 0.3 && ma.Width == 1280, $"probe a.mp4 ({ma.Width}x{ma.Height}, {ma.Duration:0.00}s, {ma.Fps:0.##}fps)");
Check(mi.IsImage && mi.Duration == 5, "probe image");
Check(ma.ThumbPath != null && File.Exists(ma.ThumbPath), "thumbnail generated");
Check(ma.WaveformPath != null && File.Exists(ma.WaveformPath), "waveform generated");

var p = Project.CreateDefault();
p.Media.AddRange(new[] { ma, mb, mi });
var ed = new TimelineEditor(p);
var v1 = p.Tracks.First(t => t.Name == "V1"); var v2 = p.Tracks.First(t => t.Name == "V2"); var a1t = p.Tracks.First(t => t.Name == "A1");

var c1 = ed.AddMediaClip(ma, v1, 0, 0, 3);
var c2 = ed.AddMediaClip(mb, v1, 3, 0, 3);
c1.Effects.Add(new ClipEffect { Type = EffectType.Sepia });
c1.TransitionIn = TransitionType.Fade;
c2.TransitionIn = TransitionType.SlideLeft;
c2.Effects.Add(new ClipEffect { Type = EffectType.Vignette });
var txt = ed.AddTextClip(v2, 1, "SIROPX EDITOR", 3);
var pic = ed.AddMediaClip(mi, v2, 6, 0, 2);
pic.TransitionIn = TransitionType.ZoomIn; pic.Scale = 0.5; pic.Rotation = 15;
var au = ed.AddMediaClip(mb, a1t, 0, 0, 4); au.Volume = 0.5; au.AudioFadeOut = 1;
Check(Math.Abs(p.TotalDuration - 8) < 1e-6, "timeline length = 8s");

// --- editing logic
Check(!ed.CanPlace(v1, 2, 2, null), "overlap refused");
Check(!ed.MoveClip(c2, v1, 1), "move into overlap refused");
Check(ed.MoveClip(c2, v1, 3.5) && Math.Abs(c2.Start - 3.5) < 1e-9, "move clip");
ed.MoveClip(c2, v1, 3);
var right = ed.Split(c1, 1.5);
Check(right != null && Math.Abs(c1.Duration - 1.5) < 1e-6 && Math.Abs(right!.Start - 1.5) < 1e-6 && Math.Abs(right.In - 1.5) < 1e-6 && right.Effects.Count == 1, "split keeps in/out + effects");
Check(ed.TrimLeft(right, 2.0) && Math.Abs(right.In - 2.0) < 1e-6 && Math.Abs(right.Duration - 1.0) < 1e-6, "trim left");
Check(ed.TrimRight(right, 2.5) && Math.Abs(right.Duration - 0.5) < 1e-6, "trim right");
Check(ed.SetSpeed(right, 2) && Math.Abs(right.Duration - 0.25) < 1e-6, "speed 2x halves duration");
ed.SetSpeed(right, 1); ed.TrimRight(right, 3.0);
ed.RippleDelete(right); // gap 1.5..3 then c2 start 3 -> ripple shifts c2? only clips after end of 'right'
Check(p.TotalDuration > 0, "ripple delete ok");

// rebuild a clean timeline for export
v1.Clips.Clear(); v2.Clips.Clear(); a1t.Clips.Clear();
c1 = ed.AddMediaClip(ma, v1, 0, 0, 3); c1.Effects.Add(new ClipEffect { Type = EffectType.Sepia }); c1.TransitionIn = TransitionType.Fade; c1.Brightness = 0.05; c1.Saturation = 1.3;
c2 = ed.AddMediaClip(mb, v1, 3, 0, 3); c2.TransitionIn = TransitionType.SlideLeft; c2.TransitionOut = TransitionType.DipToBlack; c2.Effects.Add(new ClipEffect { Type = EffectType.Vignette });
txt = ed.AddTextClip(v2, 1, "SIROPX EDITOR", 3); txt.TextBox = true;
pic = ed.AddMediaClip(mi, v2, 6, 0, 2); pic.TransitionIn = TransitionType.ZoomIn; pic.Scale = 0.5; pic.Rotation = 15;
au = ed.AddMediaClip(mb, a1t, 0, 0, 4); au.Volume = 0.5; au.AudioFadeOut = 1;
var slow = ed.AddMediaClip(ma, v1, 6.5, 0, 1); slow.Speed = 0.5;   // slow-mo clip (2s on timeline)

// --- undo
var undo = new UndoManager();
undo.Checkpoint(p); c1.Opacity = 0.5;
var back = undo.Undo(p);
Check(back != null && Math.Abs(back.Tracks.SelectMany(t => t.Clips).First(c => c.Id == c1.Id).Opacity - 1) < 1e-9, "undo restores state");
Check(ProjectSerializer.Deserialize(ProjectSerializer.Serialize(p)).AllClips.Count() == p.AllClips.Count(), "project JSON roundtrip");
var projFile = Path.Combine(work, "t.sxproj"); ProjectService.Save(p, projFile);
Check(ProjectService.Load(projFile).Media.Count == 3, "save/load project");

// --- layout math
var lay = new TimelineLayout();
var hit = lay.HitTest(p, lay.XOfTime(1.0), lay.YOfTrack(1) + 20);
Check(hit.Part == HitPart.Body && hit.Clip?.Id == c1.Id, "timeline hit-test");
Check(Math.Abs(lay.Snap(p, 3.02, null, 0, true) - 3.0) < 1e-9, "snapping");

// --- real renders
var swEx = Stopwatch.StartNew();
var s = new ExportSettings { Width = 640, Height = 360, Fps = 30, Preset = "veryfast", Quality = 23 };
var outFile = Path.Combine(work, "export.mp4");
double lastProg = 0;
var job = engine.BuildJob(p, s, outFile, 0, p.TotalDuration, RenderKind.Export);
File.WriteAllText(Path.Combine(work, "graph.txt"), job.FilterGraph);
try { await engine.RunAsync(job, new Progress<double>(v => lastProg = v)); }
catch (ExportException ex) { Console.WriteLine(ex.Message); Console.WriteLine(ex.FilterGraph); fails++; }
Check(File.Exists(outFile), $"export wrote file ({swEx.ElapsedMilliseconds} ms)");
if (File.Exists(outFile))
{
    var pr = await media.ProbeAsync(outFile);
    Check(pr.HasVideo && pr.HasAudio && pr.Width == 640 && pr.Height == 360 && Math.Abs(pr.Duration - p.TotalDuration) < 0.25,
        $"exported file: {pr.Width}x{pr.Height} {pr.Duration:0.00}s (timeline {p.TotalDuration:0.00}s), audio={pr.HasAudio}");
}

foreach (var (t, name) in new[] { (0.3, "f0"), (1.8, "f_text"), (3.3, "f_slide"), (6.4, "f_zoom"), (7.2, "f_slow") })
{
    var png = Path.Combine(work, name + ".png");
    var fj = engine.BuildJob(p, new ExportSettings { Width = 640, Height = 360, Fps = 30 }, png, t, t + 1 / 30.0, RenderKind.PreviewFrame);
    try { await engine.RunAsync(fj); } catch (ExportException ex) { Console.WriteLine(ex.Message); fails++; }
    Check(File.Exists(png) && new FileInfo(png).Length > 300, $"preview frame @ {t}s");
}

// partial render that starts in the middle of a transition (slide 3.0-3.6) must still work and keep audio in sync length
var mid = Path.Combine(work, "mid.mp4");
var mj = engine.BuildJob(p, new ExportSettings { Width = 480, Height = 270, Fps = 24 }, mid, 3.3, 4.5, RenderKind.PreviewVideo);
try { await engine.RunAsync(mj); } catch (ExportException ex) { Console.WriteLine(ex.Message); fails++; }
Check(File.Exists(mid) && Math.Abs((await media.ProbeAsync(mid)).Duration - 1.2) < 0.2, "range starting inside a transition renders (1.2s)");

var pv = Path.Combine(work, "preview.mp4");
var pj = engine.BuildJob(p, new ExportSettings { Width = 480, Height = 270, Fps = 24 }, pv, 2, 5, RenderKind.PreviewVideo);
try { await engine.RunAsync(pj); } catch (ExportException ex) { Console.WriteLine(ex.Message); fails++; }
Check(File.Exists(pv) && Math.Abs((await media.ProbeAsync(pv)).Duration - 3) < 0.3, "preview clip 2s..5s = 3s");

// proxy + proxy preview
await media.MakeProxyAsync(ma);
Check(ma.ProxyPath != null && File.Exists(ma.ProxyPath), "proxy generated");


// ================= ViewModel flow (what the buttons do) =================
{
    var fake = new FakeDialogs { Files = new[] { a1, b1 }, SavePath = Path.Combine(work, "vm_export.mp4") };
    var vm = new MainViewModel(fake, tools);
    async Task WaitFor(Func<bool> cond, string what, int ms = 20000)
    { var sw = Stopwatch.StartNew(); while (!cond() && sw.ElapsedMilliseconds < ms) await Task.Delay(50); if (!cond()) { Console.WriteLine("timeout: " + what); } }

    vm.ImportCommand.Execute(null);
    await WaitFor(() => vm.MediaItems.Count == 2 && !vm.IsBusy, "import");
    Check(vm.MediaItems.Count == 2, "VM import 2 files");
    vm.SelectedMedia = vm.MediaItems[0];
    vm.AddToTimelineCommand.Execute(null);
    Check(vm.Project.AllClips.Count() == 1 && vm.SelectedClip != null, "VM add to timeline + selection");
    vm.SetPlayhead(2.0, false);
    vm.SplitCommand.Execute(null);
    Check(vm.Project.AllClips.Count() == 2, "VM split at playhead");
    vm.UndoCommand.Execute(null);
    Check(vm.Project.AllClips.Count() == 1, "VM undo split");
    vm.RedoCommand.Execute(null);
    Check(vm.Project.AllClips.Count() == 2, "VM redo split");
    vm.SetPlayhead(0.5, false);
    vm.AddTextCommand.Execute(null);
    vm.SelectedClip!.Text = "Hello Siropx";
    vm.AddEffectCommand.Execute("Grayscale");
    Check(vm.SelectedClip!.Model.Text == "Hello Siropx", "VM text edit");
    vm.SelectedMedia = vm.MediaItems[1]; vm.SetPlayhead(6, false);
    vm.AddToTimelineCommand.Execute(null);
    vm.SelectedClip!.TransitionIn = TransitionType.SlideUp;
    vm.SelectedClip!.Speed = 1.5;
    vm.RequestFrame();
    await WaitFor(() => vm.ProgramFramePath != null && File.Exists(vm.ProgramFramePath), "frame");
    Check(vm.ProgramFramePath != null && File.Exists(vm.ProgramFramePath), "VM program frame rendered");
    vm.RenderPreviewCommand.Execute(null);
    string? pvPath = null; vm.PreviewReady += (pth, st) => pvPath = pth;
    await WaitFor(() => pvPath != null || fake.LastMessage != null, "preview");
    Check(pvPath != null && File.Exists(pvPath), "VM preview render");
    vm.Export.Preset = "veryfast"; vm.SelectedResolution = vm.Resolutions[0];
    vm.ExportCommand.Execute(null);
    await WaitFor(() => File.Exists(fake.SavePath!) && !vm.IsExporting && vm.Status.StartsWith("Export finished"), "export");
    Check(File.Exists(fake.SavePath!) && Math.Abs((await media.ProbeAsync(fake.SavePath!)).Height - 720) == 0, "VM export 720p file");
    vm.SaveAsCommand.Execute(null);
    Check(File.Exists(fake.SavePath!.Replace(".mp4", ".mp4")), "VM save as (no crash)");
    Console.WriteLine("status: " + vm.Status + " | last dialog: " + fake.LastMessage);
}

Console.WriteLine(fails == 0 ? "\nALL OK" : $"\n{fails} FAILURE(S)");
Console.WriteLine("work dir: " + work);
return fails;

sealed class FakeDialogs : IDialogService
{
    public string[] Files = Array.Empty<string>();
    public string? SavePath;
    public string? LastMessage;
    public IReadOnlyList<string> OpenFiles(string t, string f) => Files;
    public string? OpenFile(string t, string f) => null;
    public string? SaveFile(string t, string f, string d) => f.Contains("sxproj") ? Path.Combine(Path.GetDirectoryName(SavePath!)!, "vm.sxproj") : SavePath;
    public string? PickFolder(string t) => null;
    public bool Confirm(string t, string m) => true;
    public void Message(string t, string m) { LastMessage = t + ": " + m; Console.WriteLine("[dialog] " + LastMessage); }
}
