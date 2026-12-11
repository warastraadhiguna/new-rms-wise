using System.Windows;

namespace Pos.Desktop.Views;

/// <summary>View only; behaviour lives in ActivationViewModel (the automatic status check stops with the window).</summary>
public partial class ActivationWindow : Window
{
    public ActivationWindow()
    {
        InitializeComponent();
        Closed += (_, _) => (DataContext as ViewModels.ActivationViewModel)?.StopPolling();
    }
}
