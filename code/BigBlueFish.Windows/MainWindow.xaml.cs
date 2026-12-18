using System.Windows;

namespace BigBlueFish.Windows;

// CompanionWindow owns the application lifecycle and native window behavior.
public partial class MainWindow : Window
{
    internal CompanionTrayIcon notifyIcon = null!;
    internal static MainWindow CreateForVerification() => new($@"Local\BlueWhaleCompanion.Test.{System.Environment.ProcessId}");
    private MainWindow(string instanceName) => InitializeCompanion(instanceName);
    public MainWindow() => InitializeCompanion();
}
