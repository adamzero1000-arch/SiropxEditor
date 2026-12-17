using System.Windows;
using System.Windows.Input;
using Siropx.Core;
using Siropx.Core.ViewModels;

namespace Siropx.UI;

public partial class App : Application
{
    // CommandManager.RequerySuggested only keeps weak references -> keep the handler alive in a field.
    static readonly EventHandler RequeryHandler = (_, _) => RelayCommand.RaiseRequery();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        CommandManager.RequerySuggested += RequeryHandler;

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "SIROPX EDITOR - unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        FfmpegTools? tools = null;
        string? ffError = null;
        try { tools = FfmpegTools.Locate(); }
        catch (Exception ex) { ffError = ex.Message; }

        var vm = new MainViewModel(new DialogService(), tools);
        var win = new MainWindow(vm);
        win.Show();
        if (ffError != null)
            MessageBox.Show(ffError + "\n\nThe editor opens, but importing, previews and export need ffmpeg.",
                            "FFmpeg not found", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
