using System.Windows;
using CyberWearLauncher.ViewModels;

namespace CyberWearLauncher.Views;

public partial class ShutdownDialog : Window
{
    public ShutdownUserChoice UserChoice { get; private set; } = ShutdownUserChoice.Cancel;

    private ShutdownDialog(ActiveServicesInfo activeServices)
    {
        InitializeComponent();
        MessageTextBlock.Text =
            "Es laufen noch Dienste.\nSollen diese beendet werden?\n\n" +
            $"Aktiv: {activeServices.BuildSummary()}";
    }

    public static ShutdownUserChoice ShowDialog(Window owner, ActiveServicesInfo activeServices)
    {
        var dialog = new ShutdownDialog(activeServices)
        {
            Owner = owner,
        };

        dialog.ShowDialog();
        return dialog.UserChoice;
    }

    private void OnStopAndCloseClick(object sender, RoutedEventArgs e)
    {
        UserChoice = ShutdownUserChoice.StopServicesAndClose;
        DialogResult = true;
        Close();
    }

    private void OnLeaveRunningClick(object sender, RoutedEventArgs e)
    {
        UserChoice = ShutdownUserChoice.LeaveServicesRunning;
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        UserChoice = ShutdownUserChoice.Cancel;
        DialogResult = false;
        Close();
    }
}
