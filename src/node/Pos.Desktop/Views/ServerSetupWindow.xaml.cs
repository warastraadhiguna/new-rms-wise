using System.Windows;

namespace Pos.Desktop.Views;

/// <summary>View only; behaviour lives in ServerSetupViewModel (the window closes when an address was saved).</summary>
public partial class ServerSetupWindow : Window
{
    public ServerSetupWindow()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is ViewModels.ServerSetupViewModel vm)
                vm.Completed += (_, _) => Finish();
        };
    }

    private void Finish()
    {
        try
        {
            DialogResult = true;                     // shown with ShowDialog at startup
        }
        catch (InvalidOperationException)
        {
            Close();                                 // shown modeless
        }
    }
}
