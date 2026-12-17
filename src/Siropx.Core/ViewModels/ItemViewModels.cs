using System.Collections.ObjectModel;

namespace Siropx.Core.ViewModels;

public sealed class MediaItemVM : ObservableObject
{
    public MediaItem Model { get; }
    public MediaItemVM(MediaItem m) => Model = m;
    public string Name => Model.Name;
    public string ThumbPath => Model.ThumbPath ?? "";
    public bool Missing => Model.Missing;
    public bool HasProxy => Model.ProxyPath != null && File.Exists(Model.ProxyPath);
    public string Info
    {
        get
        {
            var kind = Model.IsImage ? "Image" : Model.HasVideo ? "Video" : "Audio";
            var res = Model.HasVideo ? $" {Model.Width}x{Model.Height}" : "";
            var dur = Model.IsImage ? "" : " " + TimelineLayout.Timecode(Model.Duration, 25)[3..];
            return $"{kind}{res}{dur}{(Missing ? "  (MISSING)" : "")}{(HasProxy ? "  [proxy]" : "")}";
        }
    }
    public void Refresh() { Raise(nameof(Missing)); Raise(nameof(HasProxy)); Raise(nameof(Info)); Raise(nameof(ThumbPath)); }
}

public sealed class TrackVM : ObservableObject
{
    readonly MainViewModel _vm;
    public Track Model { get; }
    public TrackVM(Track t, MainViewModel vm) { Model = t; _vm = vm; }

    public string Name => Model.Name;
    public bool IsAudio => Model.Kind == TrackKind.Audio;

    void Edit(string prop, Action apply)
    {
        _vm.BeginEdit(Model.Id + ":" + prop);
        apply(); Raise(prop); _vm.NotifyTimeline();
    }
    public bool Muted { get => Model.Muted; set => Edit(nameof(Muted), () => Model.Muted = value); }
    public bool Hidden { get => Model.Hidden; set => Edit(nameof(Hidden), () => Model.Hidden = value); }
    public bool Locked { get => Model.Locked; set => Edit(nameof(Locked), () => Model.Locked = value); }
    public double Volume { get => Model.Volume; set => Edit(nameof(Volume), () => Model.Volume = Math.Clamp(value, 0, 2)); }
}

public sealed class EffectVM : ObservableObject
{
    readonly MainViewModel _vm; readonly ClipEffect _e;
    public ClipEffect Model => _e;
    public EffectVM(ClipEffect e, MainViewModel vm) { _e = e; _vm = vm; }
    public string Name => _e.Type.ToString();
    public bool HasAmount => _e.Type is EffectType.Blur or EffectType.Sharpen or EffectType.Noise
        or EffectType.Pixelate or EffectType.RgbSplit;
    public double Amount
    {
        get => _e.Amount;
        set { _vm.BeginEdit("fx" + _e.GetHashCode()); _e.Amount = Math.Clamp(value, 0, 10); Raise(); _vm.NotifyTimeline(); }
    }
}

public sealed class ClipVM : ObservableObject
{
    readonly MainViewModel _vm;
    public Clip Model { get; }
    public ObservableCollection<EffectVM> Effects { get; } = new();

    public ClipVM(Clip c, MainViewModel vm)
    {
        Model = c; _vm = vm;
        foreach (var e in c.Effects) Effects.Add(new EffectVM(e, vm));
    }

    void Edit(string prop, Action apply)
    {
        _vm.BeginEdit(Model.Id + ":" + prop);
        apply(); Raise(prop); _vm.NotifyTimeline();
    }

    public bool IsText => Model.Kind == ClipKind.Text;
    public bool IsMedia => Model.Kind == ClipKind.Media;
    public string Name { get => Model.Name; set => Edit(nameof(Name), () => Model.Name = value ?? ""); }
    public string StartText => TimelineLayout.Timecode(Model.Start, _vm.Project.Fps);
    public string DurationText => TimelineLayout.Timecode(Model.Duration, _vm.Project.Fps);
    public void RefreshTiming() { Raise(nameof(StartText)); Raise(nameof(DurationText)); Raise(nameof(Speed)); }

    public double Speed
    {
        get => Model.Speed;
        set
        {
            _vm.BeginEdit(Model.Id + ":speed");
            if (_vm.Editor.SetSpeed(Model, value)) { Raise(); Raise(nameof(DurationText)); _vm.NotifyTimeline(); }
            else { Raise(); _vm.Status = "Speed change would overlap the next clip."; }
        }
    }
    public double Volume { get => Model.Volume; set => Edit(nameof(Volume), () => Model.Volume = Math.Clamp(value, 0, 2)); }
    public double AudioFadeIn { get => Model.AudioFadeIn; set => Edit(nameof(AudioFadeIn), () => Model.AudioFadeIn = Math.Clamp(value, 0, 10)); }
    public double AudioFadeOut { get => Model.AudioFadeOut; set => Edit(nameof(AudioFadeOut), () => Model.AudioFadeOut = Math.Clamp(value, 0, 10)); }

    public double Opacity { get => Model.Opacity; set => Edit(nameof(Opacity), () => Model.Opacity = Math.Clamp(value, 0, 1)); }
    public double Scale { get => Model.Scale; set => Edit(nameof(Scale), () => Model.Scale = Math.Clamp(value, 0.05, 4)); }
    public double PosX { get => Model.PosX; set => Edit(nameof(PosX), () => Model.PosX = value); }
    public double PosY { get => Model.PosY; set => Edit(nameof(PosY), () => Model.PosY = value); }
    public double Rotation { get => Model.Rotation; set => Edit(nameof(Rotation), () => Model.Rotation = Math.Clamp(value, -360, 360)); }
    public double Brightness { get => Model.Brightness; set => Edit(nameof(Brightness), () => Model.Brightness = Math.Clamp(value, -1, 1)); }
    public double Contrast { get => Model.Contrast; set => Edit(nameof(Contrast), () => Model.Contrast = Math.Clamp(value, 0, 2)); }
    public double Saturation { get => Model.Saturation; set => Edit(nameof(Saturation), () => Model.Saturation = Math.Clamp(value, 0, 3)); }

    public TransitionType TransitionIn { get => Model.TransitionIn; set => Edit(nameof(TransitionIn), () => Model.TransitionIn = value); }
    public TransitionType TransitionOut { get => Model.TransitionOut; set => Edit(nameof(TransitionOut), () => Model.TransitionOut = value); }
    public double TransitionDuration { get => Model.TransitionDuration; set => Edit(nameof(TransitionDuration), () => Model.TransitionDuration = Math.Clamp(value, 0.1, 3)); }

    public string Text { get => Model.Text; set => Edit(nameof(Text), () => Model.Text = value ?? ""); }
    public string FontName { get => Model.FontName; set => Edit(nameof(FontName), () => Model.FontName = value ?? "arial"); }
    public double FontSize { get => Model.FontSize; set => Edit(nameof(FontSize), () => Model.FontSize = Math.Clamp(value, 8, 400)); }
    public string Color { get => Model.Color; set => Edit(nameof(Color), () => Model.Color = value ?? "#FFFFFF"); }
    public bool TextBox { get => Model.TextBox; set => Edit(nameof(TextBox), () => Model.TextBox = value); }
    public bool TextShadow { get => Model.TextShadow; set => Edit(nameof(TextShadow), () => Model.TextShadow = value); }

    public void AddEffect(EffectType t)
    {
        _vm.Checkpoint();
        var e = new ClipEffect { Type = t };
        Model.Effects.Add(e);
        Effects.Add(new EffectVM(e, _vm));
        _vm.NotifyTimeline();
    }

    public void RemoveEffect(EffectVM e)
    {
        _vm.Checkpoint();
        Model.Effects.Remove(e.Model);
        Effects.Remove(e);
        _vm.NotifyTimeline();
    }
}
