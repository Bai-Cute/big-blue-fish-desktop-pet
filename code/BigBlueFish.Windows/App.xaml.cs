using System;
using System.IO;
using System.Reflection;
using System.Windows;

namespace BigBlueFish.Windows;

public partial class App : Application
{
    public static string[] Args { get; set; } = [];

    public App()
    {
#if !DEBUG
        DispatcherUnhandledException += (_, e) => { e.Handled = true; RecordException(e.Exception, false); };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => RecordException((Exception)e.ExceptionObject, true);
#endif
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Length == 2 && e.Args[0] == "--media-worker")
        {
            int result;
            try { result = CompanionMediaWorker.Run(e.Args[1]); } catch { result = 1; }
            Shutdown(result); return;
        }
        try { Environment.CurrentDirectory = BigBlueFish.Deployment.ApplicationData.Prepare(AppContext.BaseDirectory); }
        catch (Exception error)
        {
            MessageBox.Show("无法准备大肥鱼的数据目录：" + error.Message, "蓝色大肥鱼", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1); return;
        }
        Args = e.Args;
        base.OnStartup(e);
        new MainWindow().Show();
    }

    private void RecordException(Exception exception, bool fatal)
    {
        try { DiagnosticLog.Write(DiagnosticEvent.AppFailed, state: fatal ? "exit" : "failed", error: exception); }
        catch { }
        if (fatal) Shutdown(1);
    }
}
