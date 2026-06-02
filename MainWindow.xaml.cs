using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using CyberWearLauncher.ViewModels;
using CyberWearLauncher.Views;

namespace CyberWearLauncher;

public partial class MainWindow : Window
{
    private const double LogScrollBottomThreshold = 4.0;

    private readonly MainViewModel _viewModel;

    private bool _isLogPinnedToBottom = true;

    private bool _isShutdownInProgress;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        DataContext = _viewModel;
        _viewModel.LogEntryAdded += OnLogEntryAdded;
        Loaded += OnLoaded;
        Closing += OnClosing;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _viewModel.StartPolling();
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_isShutdownInProgress)
        {
            return;
        }

        e.Cancel = true;

        try
        {
            var active = await _viewModel.GetActiveServicesAsync().ConfigureAwait(true);

            ShutdownUserChoice choice;
            if (active.HasAnyActive)
            {
                choice = ShutdownDialog.ShowDialog(this, active);
                if (choice == ShutdownUserChoice.Cancel)
                {
                    return;
                }
            }
            else
            {
                choice = ShutdownUserChoice.LeaveServicesRunning;
            }

            _isShutdownInProgress = true;
            Closing -= OnClosing;
            _viewModel.LogEntryAdded -= OnLogEntryAdded;

            await _viewModel.ShutdownAsync(choice).ConfigureAwait(true);
            Close();
        }
        catch (Exception ex)
        {
            _isShutdownInProgress = false;
            Closing += OnClosing;
            MessageBox.Show(
                this,
                $"Fehler beim Beenden: {ex.Message}",
                "cyber-Wear Tools Launcher",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void OnLogScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        _isLogPinnedToBottom = IsLogScrolledToBottom();
    }

    private void OnLogEntryAdded(object? sender, EventArgs e)
    {
        if (!_isLogPinnedToBottom)
        {
            return;
        }

        if (!LogScrollViewer.Dispatcher.CheckAccess())
        {
            LogScrollViewer.Dispatcher.BeginInvoke(ScrollLogToEndIfPinned, System.Windows.Threading.DispatcherPriority.Background);
            return;
        }

        ScrollLogToEndIfPinned();
    }

    private void ScrollLogToEndIfPinned()
    {
        if (_isLogPinnedToBottom)
        {
            LogScrollViewer.ScrollToEnd();
        }
    }

    private bool IsLogScrolledToBottom()
    {
        if (LogScrollViewer.ScrollableHeight <= 0)
        {
            return true;
        }

        return LogScrollViewer.VerticalOffset >=
               LogScrollViewer.ScrollableHeight - LogScrollBottomThreshold;
    }

    private void OnCopyAllLogClick(object sender, RoutedEventArgs e)
    {
        CopyLogToClipboard(_ => true);
    }

    private void OnCopyErrorsLogClick(object sender, RoutedEventArgs e)
    {
        CopyLogToClipboard(entry => entry.Severity is LogSeverity.Error or LogSeverity.Warning);
    }

    private void CopyLogToClipboard(Func<LogEntry, bool> filter)
    {
        // Snapshot ueber Dispatcher — LogEntries kann waehrend wir lesen mutiert werden.
        var snapshot = _viewModel.LogEntries.Where(filter).ToList();
        if (snapshot.Count == 0)
        {
            return;
        }

        var sb = new StringBuilder(snapshot.Count * 64);
        foreach (var entry in snapshot)
        {
            sb.Append('[').Append(entry.Severity.ToString().ToUpperInvariant()).Append("] ");
            sb.AppendLine(entry.DisplayText);
        }

        try
        {
            Clipboard.SetText(sb.ToString());
        }
        catch (Exception)
        {
            // Clipboard kann durch andere App belegt sein — bewusst leise schlucken,
            // sonst poppt jedes Mal eine Exception bei race conditions.
        }
    }
}
