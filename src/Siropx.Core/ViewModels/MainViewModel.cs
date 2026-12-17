using System.Collections.ObjectModel;
using System.Globalization;

namespace Siropx.Core.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    public const string MediaFilter =
        "Media files|*.mp4;*.mov;*.mkv;*.avi;*.webm;*.m4v;*.mp3;*.wav;*.aac;*.flac;*.m4a;*.ogg;*.png;*.jpg;*.jpeg;*.bmp;*.webp|All files|*.*";
    public const string ProjectFilter = "SIROPX project|*.sxproj";

    readonly IDialogService _dlg;
    readonly MediaService? _media;
    readonly ExportEngine? _engine;
    CancellationTokenSource? _frameCts, _exportCts;
    int _frameCounter, _previewCounter;

    public FfmpegTools? Tools { get; }
    public UndoManager Undo { get; } = new();
    public TimelineLayout Layout { get; } = new();

    Project _project = Project.CreateDefault();
    public Project Project => _project;
    public TimelineEditor Editor { get; private set; }
    public string? ProjectPath { get; private set; }

    public ObservableCollection<MediaItemVM> MediaItems { get; } = new();
    public ObservableCollection<TrackVM> Tracks { get; } = new();

    public event EventHandler? TimelineChanged;
    /// <summary>(path of rendered preview file, timeline time it starts at)</summary>
    public event Action<string, double>? PreviewReady;

    // ---------- timeline tool ----------
    bool _razor;
    public bool RazorTool { get => _razor; set { if (SetField(ref _razor, value)) Raise(nameof(SelectTool)); } }
    public bool SelectTool { get => !_razor; set => RazorTool = !value; }

    /// <summary>Razor tool: cut one clip at the clicked time.</summary>
    public void CutAt(Clip c, double time)
    {
        var t = Project.TrackOf(c);
        if (t == null || t.Locked) { Status = "That track is locked."; return; }
        if (time <= c.Start + TimelineEditor.MinClip / 2 || time >= c.End - TimelineEditor.MinClip / 2) return;
        Checkpoint();
        if (Editor.Split(c, time) == null) return;
        SelectClip(c);
        NotifyTimeline();
        Status = "Clip cut.";
    }

    /// <summary>A media item dragged from the bin and dropped on the timeline.</summary>
    public void DropMedia(MediaItemVM item, Track? track, double time)
    {
        var m = item.Model;
        if (m.Missing) { Status = "That media file is missing."; return; }
        var want = m.HasVideo ? TrackKind.Video : TrackKind.Audio;
        if (track == null || track.Kind != want || track.Locked) track = PickTrackFor(m);
        if (track == null) { Status = "No unlocked track available."; return; }
        // In / Out marks belong to the clip that is open in the source monitor
        bool marked = ReferenceEquals(item, SelectedMedia);
        Checkpoint();
        var c = Editor.AddMediaClip(m, track, Math.Max(0, time), marked ? SourceIn : null, marked ? SourceOut : null);
        SelectedTrack = track;
        SelectClip(c);
        NotifyTimeline();
        Status = $"Added '{m.Name}' to {track.Name}.";
    }

    /// <summary>An effect dropped on a clip.</summary>
    public void DropEffect(Clip c, string name)
    {
        if (Project.TrackOf(c) is not { Locked: false }) { Status = "That track is locked."; return; }
        if (c.Kind != ClipKind.Media || Project.TrackOf(c)!.Kind != TrackKind.Video) { Status = "Video effects only work on video clips."; return; }
        if (!Enum.TryParse<EffectType>(name, out var t)) return;
        SelectClip(c);
        SelectedClip!.AddEffect(t);
        Status = $"Added {name}.";
    }

    /// <summary>A transition dropped on a clip: left half = start, right half = end.</summary>
    public void DropTransition(Clip c, string name, bool atEnd)
    {
        if (Project.TrackOf(c) is not { Locked: false }) { Status = "That track is locked."; return; }
        if (!Enum.TryParse<TransitionType>(name, out var t)) return;
        SelectClip(c);
        if (atEnd) SelectedClip!.TransitionOut = t; else SelectedClip!.TransitionIn = t;
        NotifyTimeline();
        Status = $"{name} added to the {(atEnd ? "end" : "start")} of the clip.";
    }

    // ---------- lists for the UI ----------
    public Array TransitionTypes { get; } = Enum.GetValues(typeof(TransitionType));
    public Array Containers { get; } = Enum.GetValues(typeof(ContainerFormat));
    public Array Codecs { get; } = Enum.GetValues(typeof(VideoCodec));
    public Array Encoders { get; } = Enum.GetValues(typeof(EncoderKind));
    public IReadOnlyList<ResolutionPreset> Resolutions { get; } = new[]
    {
        new ResolutionPreset("1280 x 720  (720p)", 1280, 720),
        new ResolutionPreset("1920 x 1080  (1080p)", 1920, 1080),
        new ResolutionPreset("2560 x 1440  (1440p)", 2560, 1440),
        new ResolutionPreset("3840 x 2160  (4K)", 3840, 2160)
    };
    public IReadOnlyList<double> FrameRates { get; } = new double[] { 24, 25, 30, 50, 60, 120 };
    public IReadOnlyList<string> Presets { get; } = new[] { "ultrafast", "veryfast", "fast", "medium", "slow" };

    // ---------- state ----------
    string _status = "Ready";
    public string Status { get => _status; set => SetField(ref _status, value); }

    bool _isDirty;
    public bool IsDirty { get => _isDirty; private set { if (SetField(ref _isDirty, value)) Raise(nameof(WindowTitle)); } }
    public string WindowTitle => $"SIROPX EDITOR  -  {Project.Name}{(IsDirty ? " *" : "")}";

    double _playhead;
    public double PlayheadTime => _playhead;
    public string Timecode => TimelineLayout.Timecode(_playhead, Project.Fps);
    public string TotalTimecode => TimelineLayout.Timecode(Project.TotalDuration, Project.Fps);

    bool _snap = true;
    public bool SnapEnabled { get => _snap; set => SetField(ref _snap, value); }

    MediaItemVM? _selMedia;
    public MediaItemVM? SelectedMedia { get => _selMedia; set { if (SetField(ref _selMedia, value)) { SourceIn = null; SourceOut = null; RelayCommand.RaiseRequery(); } } }

    ClipVM? _selClip;
    public ClipVM? SelectedClip { get => _selClip; private set { if (SetField(ref _selClip, value)) { Raise(nameof(HasSelectedClip)); RelayCommand.RaiseRequery(); } } }
    public bool HasSelectedClip => _selClip != null;

    Track? _selTrack;
    public Track? SelectedTrack { get => _selTrack; set { if (SetField(ref _selTrack, value)) RelayCommand.RaiseRequery(); } }

    double? _srcIn, _srcOut;
    public double? SourceIn { get => _srcIn; set { if (SetField(ref _srcIn, value)) Raise(nameof(MarkText)); } }
    public double? SourceOut { get => _srcOut; set { if (SetField(ref _srcOut, value)) Raise(nameof(MarkText)); } }
    public string MarkText => $"IN {(SourceIn is double a ? a.ToString("0.00", CultureInfo.InvariantCulture) : "--")}   OUT {(SourceOut is double b ? b.ToString("0.00", CultureInfo.InvariantCulture) : "--")}";

    string? _frame;
    public string? ProgramFramePath { get => _frame; private set => SetField(ref _frame, value); }

    public double MasterVolume
    {
        get => Project.MasterVolume;
        set { BeginEdit("master"); Project.MasterVolume = Math.Clamp(value, 0, 2); Raise(); NotifyTimeline(); }
    }

    // export panel
    public ExportSettings Export { get; } = new() { Width = 1920, Height = 1080, Fps = 30 };
    ResolutionPreset _res;
    public ResolutionPreset SelectedResolution
    {
        get => _res;
        set { if (SetField(ref _res, value)) { Export.Width = value.Width; Export.Height = value.Height; } }
    }
    bool _useProxyPreview;
    public bool UseProxyPreview { get => _useProxyPreview; set => SetField(ref _useProxyPreview, value); }

    bool _isExporting; double _exportProgress;
    public bool IsExporting { get => _isExporting; private set { if (SetField(ref _isExporting, value)) RelayCommand.RaiseRequery(); } }
    public double ExportProgress { get => _exportProgress; private set => SetField(ref _exportProgress, value); }
    bool _busy;
    public bool IsBusy { get => _busy; private set { if (SetField(ref _busy, value)) RelayCommand.RaiseRequery(); } }

    // ---------- commands ----------
    public RelayCommand ImportCommand { get; }
    public RelayCommand AddToTimelineCommand { get; }
    public RelayCommand AddTextCommand { get; }
    public RelayCommand SplitCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand RippleDeleteCommand { get; }
    public RelayCommand UndoCommand { get; }
    public RelayCommand RedoCommand { get; }
    public RelayCommand NewCommand { get; }
    public RelayCommand OpenCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand SaveAsCommand { get; }
    public RelayCommand ExportCommand { get; }
    public RelayCommand CancelExportCommand { get; }
    public RelayCommand RenderPreviewCommand { get; }
    public RelayCommand MakeProxyCommand { get; }
    public RelayCommand RelinkCommand { get; }
    public RelayCommand AddVideoTrackCommand { get; }
    public RelayCommand AddAudioTrackCommand { get; }
    public RelayCommand RemoveTrackCommand { get; }
    public RelayCommand AddEffectCommand { get; }
    public RelayCommand RemoveEffectCommand { get; }
    public RelayCommand ApplyTransitionCommand { get; }
    public RelayCommand ZoomCommand { get; }
    public RelayCommand GoStartCommand { get; }
    public RelayCommand GoEndCommand { get; }
    public RelayCommand StepCommand { get; }

    public MainViewModel(IDialogService dialogs, FfmpegTools? tools)
    {
        _dlg = dialogs;
        Tools = tools;
        _res = Resolutions[1];
        Editor = new TimelineEditor(_project);
        if (tools != null)
        {
            _media = new MediaService(tools, ProjectService.CacheDir);
            _engine = new ExportEngine(tools);
            Status = "Ready  -  " + tools.VersionText;
        }
        else Status = "ffmpeg NOT FOUND - put ffmpeg.exe and ffprobe.exe in the 'ffmpeg' folder next to the app.";

        ImportCommand = CmdAsync(ImportAsync, () => _media != null && !IsBusy);
        AddToTimelineCommand = Cmd(AddToTimeline, () => SelectedMedia != null);
        AddTextCommand = Cmd(AddText);
        SplitCommand = Cmd(Split);
        DeleteCommand = Cmd(() => DeleteSelected(false), () => SelectedClip != null);
        RippleDeleteCommand = Cmd(() => DeleteSelected(true), () => SelectedClip != null);
        UndoCommand = Cmd(DoUndo, () => Undo.CanUndo);
        RedoCommand = Cmd(DoRedo, () => Undo.CanRedo);
        NewCommand = Cmd(NewProject);
        OpenCommand = Cmd(OpenProject);
        SaveCommand = Cmd(() => Save(false));
        SaveAsCommand = Cmd(() => Save(true));
        ExportCommand = CmdAsync(ExportAsync, () => _engine != null && !IsExporting);
        CancelExportCommand = Cmd(() => _exportCts?.Cancel(), () => IsExporting);
        RenderPreviewCommand = CmdAsync(RenderPreviewAsync, () => _engine != null && !IsExporting && !IsBusy);
        MakeProxyCommand = CmdAsync(MakeProxyAsync, () => _media != null && SelectedMedia != null && !IsBusy);
        RelinkCommand = Cmd(Relink);
        AddVideoTrackCommand = Cmd(() => { Checkpoint(); Editor.AddTrack(TrackKind.Video); SyncTracks(); NotifyTimeline(); });
        AddAudioTrackCommand = Cmd(() => { Checkpoint(); Editor.AddTrack(TrackKind.Audio); SyncTracks(); NotifyTimeline(); });
        RemoveTrackCommand = Cmd(RemoveSelectedTrack, () => SelectedTrack != null);
        AddEffectCommand = new RelayCommand(p =>
        {
            if (SelectedClip is { IsMedia: true } c && p is string s && Enum.TryParse<EffectType>(s, out var t)) c.AddEffect(t);
            else Status = "Select a media clip on the timeline first.";
        });
        RemoveEffectCommand = new RelayCommand(p => { if (p is EffectVM e) SelectedClip?.RemoveEffect(e); });
        ApplyTransitionCommand = new RelayCommand(p =>
        {
            if (SelectedClip is { } c && p is string s && Enum.TryParse<TransitionType>(s, out var t)) c.TransitionIn = t;
            else Status = "Select a clip on the timeline first.";
        });
        ZoomCommand = new RelayCommand(p =>
        {
            var s = p as string;
            double anchor = Layout.XOfTime(_playhead);
            if (anchor < Layout.HeaderWidth || anchor > 2000) anchor = Layout.HeaderWidth + 100;
            if (s == "in") Layout.ZoomAt(1.4, anchor);
            else if (s == "out") Layout.ZoomAt(1 / 1.4, anchor);
            else if (s == "fit" && Project.TotalDuration > 0) { Layout.ScrollSec = 0; Layout.PxPerSec = Math.Clamp(900 / Project.TotalDuration, 4, 800); }
            NotifyTimeline(false);
        });
        GoStartCommand = new RelayCommand(_ => SetPlayhead(0));
        GoEndCommand = new RelayCommand(_ => SetPlayhead(Project.TotalDuration));
        StepCommand = new RelayCommand(p =>
        {
            double step = p is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 1;
            SetPlayhead(_playhead + step / Math.Max(1, Project.Fps));
        });

        SyncAll();
    }

    // ---------- command helpers ----------
    RelayCommand Cmd(Action a, Func<bool>? can = null) =>
        new(_ => Guard(a), can == null ? null : _ => can());
    RelayCommand CmdAsync(Func<Task> f, Func<bool>? can = null) =>
        new(_ => RunSafe(f), can == null ? null : _ => can());

    void Guard(Action a)
    {
        try { a(); }
        catch (Exception ex) { Status = "Error: " + ex.Message; _dlg.Message("SIROPX EDITOR", ex.Message); }
    }

    async void RunSafe(Func<Task> f)
    {
        try { await f(); }
        catch (OperationCanceledException) { Status = "Cancelled."; }
        catch (ExportException ex)
        {
            Status = "Render failed.";
            string log = "";
            try
            {
                log = Path.Combine(ProjectService.AppDataDir, "last-error-graph.txt");
                File.WriteAllText(log, ex.Message + "\n\n" + ex.FilterGraph);
            }
            catch { }
            _dlg.Message("SIROPX EDITOR - render error", ex.Message + (log != "" ? "\n\nFilter graph saved to:\n" + log : ""));
        }
        catch (Exception ex) { Status = "Error: " + ex.Message; _dlg.Message("SIROPX EDITOR", ex.Message); }
    }

    // ---------- change tracking ----------
    public void Checkpoint() { Undo.Checkpoint(_project); IsDirty = true; RelayCommand.RaiseRequery(); }
    public void BeginEdit(string key) { Undo.Coalesced(_project, key); IsDirty = true; RelayCommand.RaiseRequery(); }

    public void NotifyTimeline(bool rerender = true)
    {
        Raise(nameof(TotalTimecode));
        SelectedClip?.RefreshTiming();
        TimelineChanged?.Invoke(this, EventArgs.Empty);
        if (rerender) RequestFrame();
        RelayCommand.RaiseRequery();
    }

    // ---------- project state ----------
    void SyncTracks()
    {
        Tracks.Clear();
        foreach (var t in _project.Tracks) Tracks.Add(new TrackVM(t, this));
    }
    void SyncMedia()
    {
        MediaItems.Clear();
        foreach (var m in _project.Media) MediaItems.Add(new MediaItemVM(m));
    }
    void SyncAll()
    {
        SyncMedia(); SyncTracks();
        Raise(nameof(Project)); Raise(nameof(WindowTitle)); Raise(nameof(MasterVolume));
        Raise(nameof(Timecode)); Raise(nameof(TotalTimecode));
    }

    void ApplyProject(Project p, string? path, bool clearUndo, Guid? reselect = null)
    {
        _project = p;
        Editor = new TimelineEditor(p);
        ProjectPath = path;
        if (clearUndo) Undo.Clear();
        SelectedTrack = null;
        SyncAll();
        SelectClip(reselect is Guid id ? p.AllClips.FirstOrDefault(c => c.Id == id) : null);
        TimelineChanged?.Invoke(this, EventArgs.Empty);
        RequestFrame();
        RelayCommand.RaiseRequery();
    }

    public bool ConfirmDiscardChanges() =>
        !IsDirty || _dlg.Confirm("SIROPX EDITOR", "You have unsaved changes. Discard them?");

    void NewProject()
    {
        if (!ConfirmDiscardChanges()) return;
        ApplyProject(Project.CreateDefault(), null, true);
        IsDirty = false; SetPlayhead(0);
        Status = "New project.";
    }

    void OpenProject()
    {
        if (!ConfirmDiscardChanges()) return;
        var path = _dlg.OpenFile("Open project", ProjectFilter);
        if (path == null) return;
        var p = ProjectService.Load(path);
        p.Name = Path.GetFileNameWithoutExtension(path);
        ApplyProject(p, path, true);
        IsDirty = false; SetPlayhead(0);
        int missing = p.Media.Count(m => m.Missing);
        Status = missing > 0 ? $"Opened. {missing} media file(s) are missing - use Relink." : "Project opened.";
        if (missing > 0 && _dlg.Confirm("Missing media", $"{missing} media file(s) cannot be found.\nSearch a folder to relink them now?")) Relink();
    }

    void Save(bool saveAs)
    {
        var path = ProjectPath;
        if (saveAs || path == null)
        {
            path = _dlg.SaveFile("Save project", ProjectFilter, Project.Name + ProjectService.Extension);
            if (path == null) return;
        }
        Project.Name = Path.GetFileNameWithoutExtension(path);
        ProjectService.Save(Project, path);
        ProjectPath = path;
        IsDirty = false;
        ProjectService.ClearAutosave();
        Raise(nameof(WindowTitle));
        Status = "Saved " + path;
    }

    /// <summary>Called by a timer in the UI (e.g. every 60 s).</summary>
    public void Autosave() { if (IsDirty) ProjectService.Autosave(Project); }

    /// <summary>Call once at startup: offers to restore an autosave left by a crash.</summary>
    public void TryRecover()
    {
        if (!ProjectService.HasRecovery()) return;
        if (!_dlg.Confirm("Recover project", "SIROPX EDITOR did not close normally.\nRecover the autosaved project?"))
        { ProjectService.ClearAutosave(); return; }
        try
        {
            var p = ProjectService.Load(ProjectService.AutosavePath);
            ApplyProject(p, null, true);
            IsDirty = true;
            Status = "Recovered autosaved project.";
        }
        catch (Exception ex) { Status = "Recovery failed: " + ex.Message; }
    }

    public void OnClosed() => ProjectService.ClearAutosave();

    void Relink()
    {
        var folder = _dlg.PickFolder("Folder that contains the missing media");
        if (folder == null) return;
        Checkpoint();
        int n = ProjectService.Relink(Project, folder);
        foreach (var m in MediaItems) m.Refresh();
        NotifyTimeline();
        Status = $"Relinked {n} file(s).";
    }

    // ---------- selection / playhead ----------
    public void SelectClip(Clip? c)
    {
        SelectedClip = c == null ? null : new ClipVM(c, this);
        TimelineChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetPlayhead(double t, bool render = true)
    {
        t = Math.Max(0, t);
        if (Math.Abs(t - _playhead) < 1e-9) return;
        _playhead = t;
        Raise(nameof(PlayheadTime)); Raise(nameof(Timecode));
        TimelineChanged?.Invoke(this, EventArgs.Empty);
        if (render) RequestFrame();
    }

    // ---------- timeline edits used by commands and the timeline control ----------
    Track? PickTrackFor(MediaItem m)
    {
        var want = m.HasVideo ? TrackKind.Video : TrackKind.Audio;
        if (SelectedTrack != null && SelectedTrack.Kind == want && !SelectedTrack.Locked) return SelectedTrack;
        // lowest video track (V1) is the last video track in display order
        var list = Project.Tracks.Where(t => t.Kind == want && !t.Locked);
        return want == TrackKind.Video ? list.LastOrDefault() : list.FirstOrDefault();
    }

    void AddToTimeline()
    {
        if (SelectedMedia == null) return;
        var m = SelectedMedia.Model;
        if (m.Missing) { Status = "That media file is missing."; return; }
        var track = PickTrackFor(m);
        if (track == null) { Status = "No unlocked track available."; return; }
        Checkpoint();
        var c = Editor.AddMediaClip(m, track, _playhead, SourceIn, SourceOut);
        SourceIn = null; SourceOut = null;
        SelectClip(c);
        NotifyTimeline();
        Status = $"Added '{m.Name}' to {track.Name}.";
    }

    void AddText()
    {
        var track = SelectedTrack is { Kind: TrackKind.Video, Locked: false } ? SelectedTrack
                  : Project.Tracks.FirstOrDefault(t => t.Kind == TrackKind.Video && !t.Locked);
        if (track == null) { Status = "No unlocked video track available."; return; }
        Checkpoint();
        var c = Editor.AddTextClip(track, _playhead);
        SelectClip(c);
        NotifyTimeline();
        Status = "Text added. Edit it in the Properties panel.";
    }

    void Split()
    {
        var targets = new List<Clip>();
        if (SelectedClip != null) targets.Add(SelectedClip.Model);
        else targets.AddRange(Project.Tracks.Where(t => !t.Locked).SelectMany(t => t.Clips)
                                      .Where(c => _playhead > c.Start && _playhead < c.End));
        if (targets.Count == 0) { Status = "Nothing to split at the playhead."; return; }
        Checkpoint();
        int n = 0;
        foreach (var c in targets) if (Editor.Split(c, _playhead) != null) n++;
        if (n == 0) { Status = "Playhead is not inside the selected clip."; return; }
        NotifyTimeline();
        Status = $"Split {n} clip(s).";
    }

    void DeleteSelected(bool ripple)
    {
        if (SelectedClip == null) return;
        var c = SelectedClip.Model;
        Checkpoint();
        if (ripple) Editor.RippleDelete(c); else Editor.Delete(c);
        SelectClip(null);
        NotifyTimeline();
    }

    void RemoveSelectedTrack()
    {
        if (SelectedTrack == null) return;
        Checkpoint();
        if (!Editor.RemoveTrack(SelectedTrack)) { Status = "Only empty tracks can be removed (and one track of each kind must stay)."; return; }
        SelectedTrack = null;
        SyncTracks(); NotifyTimeline();
    }

    public bool TryMoveClip(Clip c, Track target, double newStart)
    {
        if (!Editor.MoveClip(c, target, newStart)) return false;
        NotifyTimeline(false); IsDirty = true; return true;
    }
    public bool TryTrimLeft(Clip c, double newStart) { if (!Editor.TrimLeft(c, newStart)) return false; NotifyTimeline(false); IsDirty = true; return true; }
    public bool TryTrimRight(Clip c, double newEnd) { if (!Editor.TrimRight(c, newEnd)) return false; NotifyTimeline(false); IsDirty = true; return true; }
    /// <summary>Call after a mouse drag ends so the program monitor refreshes once.</summary>
    public void DragFinished() => NotifyTimeline();

    void DoUndo()
    {
        var id = SelectedClip?.Model.Id;
        var p = Undo.Undo(_project);
        if (p != null) { ApplyProject(p, ProjectPath, false, id); IsDirty = true; }
    }
    void DoRedo()
    {
        var id = SelectedClip?.Model.Id;
        var p = Undo.Redo(_project);
        if (p != null) { ApplyProject(p, ProjectPath, false, id); IsDirty = true; }
    }

    // ---------- media ----------
    async Task ImportAsync()
    {
        await ImportFilesAsync(_dlg.OpenFiles("Import media", MediaFilter));
    }

    /// <summary>Files dropped from Explorer.</summary>
    public void DropFiles(IReadOnlyList<string> files) => RunSafe(() => ImportFilesAsync(files));

    async Task ImportFilesAsync(IReadOnlyList<string> files)
    {
        if (files.Count == 0 || _media == null || IsBusy) return;
        IsBusy = true;
        try
        {
            int ok = 0;
            foreach (var f in files)
            {
                Status = "Importing " + Path.GetFileName(f) + " ...";
                try
                {
                    var item = await _media.ImportAsync(f);
                    Checkpoint();
                    Project.Media.Add(item);
                    var vm = new MediaItemVM(item);
                    MediaItems.Add(vm);
                    SelectedMedia = vm;
                    ok++;
                }
                catch (Exception ex) { _dlg.Message("Import failed", ex.Message); }
            }
            Status = $"Imported {ok} file(s).";
        }
        finally { IsBusy = false; }
    }

    async Task MakeProxyAsync()
    {
        if (_media == null || SelectedMedia == null) return;
        var m = SelectedMedia;
        if (!m.Model.HasVideo || m.Model.IsImage) { Status = "Proxies are only made for video files."; return; }
        IsBusy = true;
        try
        {
            var prog = new Progress<double>(v => Status = $"Making proxy for {m.Name}: {v * 100:0}%");
            await _media.MakeProxyAsync(m.Model, prog);
            m.Refresh(); IsDirty = true;
            Status = "Proxy ready. Enable 'Use proxies for preview' to use it.";
        }
        finally { IsBusy = false; }
    }

    // ---------- program monitor ----------
    ExportSettings PreviewSettings(int height, double maxFps)
    {
        int h = height - height % 2;
        int w = (int)Math.Round(h * (double)Project.Width / Project.Height / 2) * 2;
        return new ExportSettings { Width = w, Height = h, Fps = Math.Min(maxFps, Project.Fps), UseProxies = UseProxyPreview };
    }

    public async void RequestFrame()
    {
        if (_engine == null) return;
        _frameCts?.Cancel();
        var cts = _frameCts = new CancellationTokenSource();
        try
        {
            await Task.Delay(130, cts.Token);
            var dir = Path.Combine(ProjectService.CacheDir, "frames");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"f{++_frameCounter}.png");
            var s = PreviewSettings(480, 30);
            double t = Math.Min(_playhead, Math.Max(0, Project.TotalDuration - 1.0 / s.Fps));
            var job = _engine.BuildJob(Project, s, path, t, t + 1.0 / s.Fps, RenderKind.PreviewFrame);
            await _engine.RunAsync(job, null, cts.Token);
            if (File.Exists(path))
            {
                var old = ProgramFramePath;
                ProgramFramePath = path;
                if (old != null) { try { File.Delete(old); } catch { } }
            }
        }
        catch (OperationCanceledException) { }
        catch (ExportException ex) { Status = "Preview frame failed: " + FirstLine(ex.Message); }
        catch (Exception ex) { Status = "Preview frame failed: " + ex.Message; }
    }

    static string FirstLine(string s) => s.Split('\n')[0];

    async Task RenderPreviewAsync()
    {
        if (_engine == null) return;
        double total = Project.TotalDuration;
        if (total <= 0) { Status = "Timeline is empty."; return; }
        double start = _playhead >= total - 0.2 ? 0 : _playhead;
        double end = Math.Min(total, start + 10);
        var path = Path.Combine(ProjectService.CacheDir, $"preview{++_previewCounter}.mp4");
        var job = _engine.BuildJob(Project, PreviewSettings(360, 24), path, start, end, RenderKind.PreviewVideo);
        IsBusy = true;
        try
        {
            var prog = new Progress<double>(v => Status = $"Rendering preview {v * 100:0}%");
            await _engine.RunAsync(job, prog);
            Status = $"Preview ready ({end - start:0.0}s from {TimelineLayout.Timecode(start, Project.Fps)}).";
            PreviewReady?.Invoke(path, start);
        }
        finally { IsBusy = false; }
    }

    // ---------- export ----------
    async Task ExportAsync()
    {
        if (_engine == null) return;
        double total = Project.TotalDuration;
        if (total <= 0) { _dlg.Message("Export", "The timeline is empty."); return; }
        var ext = Export.Extension;
        var path = _dlg.SaveFile("Export video", $"{Export.Container} video|*{ext}", Project.Name + ext);
        if (path == null) return;

        var settings = new ExportSettings
        {
            Width = Export.Width, Height = Export.Height, Fps = Export.Fps, Container = Export.Container,
            Codec = Export.Codec, Encoder = Export.Encoder, Quality = Export.Quality,
            AudioKbps = Export.AudioKbps, Preset = Export.Preset, UseProxies = false, IncludeAudio = true
        };
        var job = _engine.BuildJob(Project, settings, path, 0, total, RenderKind.Export);
        _exportCts = new CancellationTokenSource();
        IsExporting = true; ExportProgress = 0;
        try
        {
            var prog = new Progress<double>(v => { ExportProgress = v; Status = $"Exporting {v * 100:0}%"; });
            await _engine.RunAsync(job, prog, _exportCts.Token);
            Status = "Export finished: " + path;
            var warn = job.Warnings.Count > 0 ? "\n\nWarnings:\n" + string.Join("\n", job.Warnings.Distinct()) : "";
            _dlg.Message("Export finished", path + warn);
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
            Status = "Export cancelled.";
        }
        finally { IsExporting = false; _exportCts = null; }
    }
}
