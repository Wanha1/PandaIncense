using System.Windows;
using System.Windows.Input;

namespace DeskWorkbench;

public partial class OnboardingWindow : Window
{
    public bool WantsInitialReorder { get; private set; }
    public bool WantsAutoStart => AutoStartCheck.IsChecked == true;

    public OnboardingWindow()
    {
        InitializeComponent();
    }

    private void Banner_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void ReorderAndStart_Click(object sender, RoutedEventArgs e)
    {
        WantsInitialReorder = true;
        DialogResult = true;
        Close();
    }

    private void KeepOriginal_Click(object sender, RoutedEventArgs e)
    {
        WantsInitialReorder = false;
        DialogResult = true;
        Close();
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            WantsInitialReorder = false;
            DialogResult = true;
            Close();
            e.Handled = true;
        }
    }
}
