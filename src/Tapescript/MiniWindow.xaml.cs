using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WinForms = System.Windows.Forms;

namespace Tapescript;

/// <summary>Small always-on-top drop target that shows progress and snaps to screen edges.</summary>
public partial class MiniWindow : Window
{
    private readonly Action<string[]> _onFiles;
    private readonly Action _onExpand;

    public MiniWindow(Action<string[]> onFiles, Action onExpand)
    {
        InitializeComponent();
        _onFiles = onFiles;
        _onExpand = onExpand;

        var area = SystemParameters.WorkArea;
        Left = area.Right - Width - 12;
        Top = area.Bottom - Height - 12;
    }

    public void Update(string state, Brush? dot, string big, string help, bool busy, bool indeterminate, double value)
    {
        StateText.Text = state;
        Dot.Fill = dot ?? (Brush)FindResource("TextFillColorTertiaryBrush");
        BigText.Text = big == "—" ? "" : big;
        HelpText.Text = busy ? help : "Drop clips here";
        Bar.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
        Bar.IsIndeterminate = indeterminate;
        Bar.Value = value;
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        DragMove();
        SnapToEdges();
    }

    /// <summary>If released near a screen edge, tuck neatly against it.</summary>
    private void SnapToEdges()
    {
        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is null) return;
        var m = source.CompositionTarget.TransformToDevice;
        double sx = m.M11, sy = m.M22;

        var center = new System.Drawing.Point((int)((Left + Width / 2) * sx), (int)((Top + Height / 2) * sy));
        var wa = WinForms.Screen.FromPoint(center).WorkingArea;
        double l = wa.Left / sx, t = wa.Top / sy, r = wa.Right / sx, b = wa.Bottom / sy;
        const double snap = 32, gap = 8;

        if (Left - l < snap) Left = l + gap;
        if (r - (Left + Width) < snap) Left = r - Width - gap;
        if (Top - t < snap) Top = t + gap;
        if (b - (Top + Height) < snap) Top = b - Height - gap;
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            _onFiles(files);
    }

    private void Expand_Click(object sender, RoutedEventArgs e) => _onExpand();

    private void Close_Click(object sender, RoutedEventArgs e) => Hide();
}
