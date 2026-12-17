using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Siropx.UI;

/// <summary>Label + slider + value read-out. Built in code so Min/Max are always applied before Value.</summary>
public sealed class PropSlider : Grid
{
    readonly Slider _s = new();
    readonly TextBlock _lbl = new();
    readonly TextBlock _val = new();
    bool _sync;

    static readonly Brush MutedBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0xB5)));
    static readonly Brush TextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xEC, 0xEC, 0xF4)));
    static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(PropSlider),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (d, e) => ((PropSlider)d).ApplyValue()));
    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(PropSlider), new PropertyMetadata(0.0, (d, e) => ((PropSlider)d).ApplyRange()));
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(PropSlider), new PropertyMetadata(1.0, (d, e) => ((PropSlider)d).ApplyRange()));
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
        nameof(Label), typeof(string), typeof(PropSlider), new PropertyMetadata("", (d, e) => ((PropSlider)d)._lbl.Text = (string)e.NewValue));
    public static readonly DependencyProperty FormatProperty = DependencyProperty.Register(
        nameof(Format), typeof(string), typeof(PropSlider), new PropertyMetadata("0.##", (d, e) => ((PropSlider)d).ApplyValue()));

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string Format { get => (string)GetValue(FormatProperty); set => SetValue(FormatProperty, value); }

    public PropSlider()
    {
        Margin = new Thickness(0, 2, 0, 2);
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        _lbl.Foreground = MutedBrush; _lbl.VerticalAlignment = VerticalAlignment.Center;
        _val.Foreground = TextBrush; _val.VerticalAlignment = VerticalAlignment.Center; _val.HorizontalAlignment = HorizontalAlignment.Right;
        _s.VerticalAlignment = VerticalAlignment.Center;
        _s.IsMoveToPointEnabled = true;
        _s.Minimum = 0; _s.Maximum = 1;
        SetColumn(_s, 1); SetColumn(_val, 2);
        Children.Add(_lbl); Children.Add(_s); Children.Add(_val);
        _s.ValueChanged += (_, e) =>
        {
            if (_sync) return;
            Value = e.NewValue;
        };
    }

    void ApplyRange()
    {
        _sync = true;
        _s.Minimum = Minimum;
        _s.Maximum = Math.Max(Maximum, Minimum + 0.0001);
        _s.Value = Value;
        _sync = false;
        ApplyValue();
    }

    void ApplyValue()
    {
        _sync = true;
        _s.Value = Value;
        _sync = false;
        _val.Text = Value.ToString(Format, System.Globalization.CultureInfo.InvariantCulture);
    }
}
