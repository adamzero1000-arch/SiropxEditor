using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace Siropx.Core.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; Raise(name); return true;
    }
}

public sealed class RelayCommand : ICommand
{
    static event EventHandler? Requery;
    /// <summary>The WPF app hooks CommandManager.RequerySuggested to this.</summary>
    public static void RaiseRequery() => Requery?.Invoke(null, EventArgs.Empty);

    readonly Action<object?> _exec;
    readonly Func<object?, bool>? _can;
    public RelayCommand(Action<object?> exec, Func<object?, bool>? can = null) { _exec = exec; _can = can; }

    public event EventHandler? CanExecuteChanged { add => Requery += value; remove => Requery -= value; }
    public bool CanExecute(object? parameter) => _can?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _exec(parameter);
}

public interface IDialogService
{
    IReadOnlyList<string> OpenFiles(string title, string filter);
    string? OpenFile(string title, string filter);
    string? SaveFile(string title, string filter, string defaultName);
    string? PickFolder(string title);
    bool Confirm(string title, string message);
    void Message(string title, string message);
}

public sealed record ResolutionPreset(string Name, int Width, int Height)
{
    public override string ToString() => Name;
}
