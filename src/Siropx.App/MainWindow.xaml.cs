using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Siropx.Core;
using Siropx.Core.ViewModels;

namespace Siropx.UI;

public partial class MainWindow : Window
{
    readonly MainViewModel _vm;
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(40) };
    readonly DispatcherTimer _autosave = new() { Interval = TimeSpan.FromSeconds(60) };

    // source monitor
    bool _sourcePlaying, _sourceReady, _sliderSync;

    // program monitor (plays a rendered low-res preview file)
    bool _programVisible, _programPlaying, _setByPlayer;
    double _programStart;
    string? _programFile;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        Timeline.Attach(vm);

        vm.PropertyChanged += Vm_PropertyChanged;
        vm.PreviewReady += Vm_PreviewReady;

        _tick.Tick += Tick;
        _tick.Start();
        _autosave.Tick += (_, _) => _vm.Autosave();
        _autosave.Start();

        Loaded += (_, _) =>
        {
            _vm.TryRecover();
            _vm.RequestFrame();
        };
        Closing += OnClosing;
        KeyDown += OnKeyDownHandler;
        PreviewMouseLeftButtonDown += DragStart_MouseDown;
        PreviewMouseMove += DragStart_MouseMove;
        AllowDrop = true;
        DragOver += Files_DragOver;
        Drop += Files_Drop;
    }

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_vm.ConfirmDiscardChanges()) { e.Cancel = true; return; }
        _tick.Stop(); _autosave.Stop();
        SourcePlayer.Close(); ProgramPlayer.Close();
        _vm.OnClosed();
    }

    // ------------------------------------------------------------ view model hooks
    void Vm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.SelectedMedia)) LoadSource();
        else if (e.PropertyName == nameof(MainViewModel.PlayheadTime) && !_setByPlayer && _programVisible)
            StopProgramPreview();   // user moved the playhead -> back to still-frame mode
    }

    void MediaList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm.SelectedMedia != null) _vm.AddToTimelineCommand.Execute(null);
    }

    // ------------------------------------------------------------ source monitor
    void LoadSource()
    {
        _sourcePlaying = false; _sourceReady = false;
        var m = _vm.SelectedMedia?.Model;
        if (m == null || m.Missing || m.IsImage) { SourcePlayer.Source = null; SourceSlider.Value = 0; return; }
        SourcePlayer.Source = new Uri(m.Path);
        SourcePlayer.Play();     // needed to load the first frame; paused again in MediaOpened
    }

    void SourcePlayer_MediaOpened(object sender, RoutedEventArgs e)
    {
        _sourceReady = true;
        _sliderSync = true;
        SourceSlider.Maximum = SourcePlayer.NaturalDuration.HasTimeSpan ? SourcePlayer.NaturalDuration.TimeSpan.TotalSeconds : 1;
        SourceSlider.Value = 0;
        _sliderSync = false;
        SourcePlayer.Pause();
    }

    void SourcePlay_Click(object sender, RoutedEventArgs e)
    {
        if (!_sourceReady) return;
        if (_sourcePlaying) { SourcePlayer.Pause(); _sourcePlaying = false; }
        else { SourcePlayer.Play(); _sourcePlaying = true; }
    }

    void SourceSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_sliderSync || !_sourceReady) return;
        SourcePlayer.Position = TimeSpan.FromSeconds(e.NewValue);
    }

    void MarkIn_Click(object sender, RoutedEventArgs e) { if (_sourceReady) _vm.SourceIn = SourcePlayer.Position.TotalSeconds; }
    void MarkOut_Click(object sender, RoutedEventArgs e) { if (_sourceReady) _vm.SourceOut = SourcePlayer.Position.TotalSeconds; }

    // ------------------------------------------------------------ program monitor
    void ProgramPlay_Click(object sender, RoutedEventArgs e) => ToggleProgramPlay();

    void ToggleProgramPlay()
    {
        if (_programVisible && _programPlaying) { ProgramPlayer.Pause(); _programPlaying = false; }
        else if (_programVisible && !_programPlaying) { ProgramPlayer.Play(); _programPlaying = true; }
        else _vm.RenderPreviewCommand.Execute(null);    // renders a preview, then Vm_PreviewReady starts playback
    }

    void Vm_PreviewReady(string path, double start)
    {
        var old = _programFile;
        ProgramPlayer.Source = null;
        if (old != null) { try { System.IO.File.Delete(old); } catch { } }
        _programFile = path;
        _programStart = start;
        _programVisible = true; _programPlaying = true;
        ProgramPlayer.Visibility = Visibility.Visible;
        ProgramPlayer.Source = new Uri(path);
        ProgramPlayer.Play();
    }

    void ProgramPlayer_MediaEnded(object sender, RoutedEventArgs e) => StopProgramPreview();

    void StopProgramPreview()
    {
        if (!_programVisible) return;
        ProgramPlayer.Stop();
        ProgramPlayer.Visibility = Visibility.Collapsed;
        _programVisible = false; _programPlaying = false;
        _vm.RequestFrame();
    }

    void Tick(object? sender, EventArgs e)
    {
        if (_sourcePlaying && _sourceReady)
        {
            _sliderSync = true;
            SourceSlider.Value = Math.Min(SourceSlider.Maximum, SourcePlayer.Position.TotalSeconds);
            _sliderSync = false;
        }
        if (_programVisible && _programPlaying)
        {
            _setByPlayer = true;
            _vm.SetPlayhead(_programStart + ProgramPlayer.Position.TotalSeconds, false);
            _setByPlayer = false;

            var L = _vm.Layout;
            double x = L.XOfTime(_vm.PlayheadTime);
            if (x > Timeline.ActualWidth - 30 || x < L.HeaderWidth)
            {
                L.ScrollSec = Math.Max(0, _vm.PlayheadTime - 1);
                Timeline.InvalidateVisual();
            }
        }
    }

    // ------------------------------------------------------------ drag & drop
    Point _dragFrom;
    DependencyObject? _dragSource;

    void DragStart_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragFrom = e.GetPosition(this);
        _dragSource = e.OriginalSource as DependencyObject;
    }

    void DragStart_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragSource == null) return;
        if (e.LeftButton != MouseButtonState.Pressed) { _dragSource = null; return; }
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - _dragFrom.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(p.Y - _dragFrom.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        var source = _dragSource;
        _dragSource = null;
        for (var d = source; d != null; d = ParentOf(d))
        {
            DataObject? data = null;
            if (d is ListBoxItem { DataContext: MediaItemVM m }) data = new DataObject(TimelineControl.MediaFormat, m);
            else if (d is Button { CommandParameter: string name } b && b.Command == _vm.AddEffectCommand)
                data = new DataObject(TimelineControl.EffectFormat, name);
            else if (d is Button { CommandParameter: string tr } tb && tb.Command == _vm.ApplyTransitionCommand)
                data = new DataObject(TimelineControl.TransitionFormat, tr);
            if (data == null) continue;
            Mouse.Capture(null);      // so the button does not also "click"
            DragDrop.DoDragDrop(d, data, DragDropEffects.Copy);
            return;
        }
    }

    static DependencyObject? ParentOf(DependencyObject d) =>
        d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);

    void Files_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    void Files_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) { e.Handled = true; _vm.DropFiles(files); }
    }

    // ------------------------------------------------------------ keyboard
    void OnKeyDownHandler(object sender, KeyEventArgs e)
    {
        // never steal keys while the user is typing
        if (Keyboard.FocusedElement is TextBox or ComboBox or ComboBoxItem) return;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        bool handled = true;

        switch (e.Key)
        {
            case Key.Space: ToggleProgramPlay(); break;
            case Key.S when ctrl && shift: _vm.SaveAsCommand.Execute(null); break;
            case Key.S when ctrl: _vm.SaveCommand.Execute(null); break;
            case Key.S: _vm.SplitCommand.Execute(null); break;
            case Key.V when !ctrl: _vm.RazorTool = false; break;
            case Key.C when !ctrl: _vm.RazorTool = true; break;
            case Key.O when ctrl: _vm.OpenCommand.Execute(null); break;
            case Key.N when ctrl: _vm.NewCommand.Execute(null); break;
            case Key.E when ctrl: _vm.ExportCommand.Execute(null); break;
            case Key.I when ctrl: _vm.ImportCommand.Execute(null); break;
            case Key.Z when ctrl: _vm.UndoCommand.Execute(null); break;
            case Key.Y when ctrl: _vm.RedoCommand.Execute(null); break;
            case Key.Delete when shift: _vm.RippleDeleteCommand.Execute(null); break;
            case Key.Delete: _vm.DeleteCommand.Execute(null); break;
            case Key.I: MarkIn_Click(this, e); break;
            case Key.O: MarkOut_Click(this, e); break;
            case Key.Left: _vm.StepCommand.Execute(shift ? "-10" : "-1"); break;
            case Key.Right: _vm.StepCommand.Execute(shift ? "10" : "1"); break;
            case Key.Home: _vm.GoStartCommand.Execute(null); break;
            case Key.End: _vm.GoEndCommand.Execute(null); break;
            case Key.OemPlus: case Key.Add: _vm.ZoomCommand.Execute("in"); break;
            case Key.OemMinus: case Key.Subtract: _vm.ZoomCommand.Execute("out"); break;
            default: handled = false; break;
        }
        e.Handled = handled;
    }
}
