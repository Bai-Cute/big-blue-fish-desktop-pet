using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BigBlueFish.Setup;
using CheckBox = System.Windows.Controls.CheckBox;

internal static class CompletionVerification
{
    static int checks;
    static void Check(bool condition, string message)
    { if (!condition) throw new Exception(message); checks++; Console.WriteLine("PASS " + message); }
    static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) yield return found;
            foreach (var item in Find<T>(child)) yield return item;
        }
    }
    internal static int Run(string path)
    {
        var root = Path.GetFullPath(path); Directory.CreateDirectory(root);
        var target = Path.Combine(root, "application"); Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "installation-manifest.json"), "{\"Files\":[\"BigBlueFish.exe\"]}");
        var infoPath = Path.Combine(target, "installation-info.json");
        // Use the installer's exact private record filename; do not register a fake application in Windows.
        var flags = BindingFlags.Static | BindingFlags.NonPublic;
        infoPath = Path.Combine(target, (string)typeof(InstallationLifecycle).GetField("InfoName", flags)!.GetRawConstantValue()!);
        File.WriteAllText(infoPath, JsonSerializer.Serialize(new { Directory = target, Shortcuts = Array.Empty<string>(), UserSid = "fixture" }));
        string programs = Path.Combine(root, "programs");
        Check(InstallerForm.CreateStartMenuShortcuts(target, programs), "optional menu helper creates both real shell shortcuts");
        Check(Directory.GetFiles(programs, "*.lnk", SearchOption.AllDirectories).Length == 2, "application and uninstaller menu entries exist");
        var record = File.ReadAllBytes(infoPath);
        string blocked = Path.Combine(root, "blocked-programs"); File.WriteAllText(blocked, "not a directory");
        Check(!InstallerForm.CreateStartMenuShortcuts(target, blocked), "inaccessible optional menu reports failure without throwing");
        Check(record.SequenceEqual(File.ReadAllBytes(infoPath)), "failed directory preparation does not corrupt shortcut ownership");
        var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var form = new InstallerForm();
        try
        {
            form.Show();
            var instance = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(InstallerForm).GetMethod("ShowCompletion", instance)!.Invoke(form, [target]);
            form.UpdateLayout();
            var boxes = Find<CheckBox>(form).ToArray();
            Check(boxes.Length == 2 && boxes.All(x => x.IsChecked == true), "completion page has two checked options");
            Check(boxes.Select(x => (string)x.Content).SequenceEqual(new[] { "创建开始菜单快捷方式", "启动蓝色大肥鱼" }), "completion options use agreed labels and order");
            foreach (var box in boxes) box.IsChecked = false;
            bool closed = false; form.Closed += (_, _) => closed = true;
            typeof(InstallerForm).GetMethod("CompleteClicked", instance)!.Invoke(form, null);
            Check(closed, "Finish with both options unchecked closes without launching or creating a menu");
            Check(!InstallationLifecycle.ShouldCreateStartMenu(target), "unchecked menu preference survives for subsequent updates");
            InstallationLifecycle.RecordShortcuts(target, "existing-shortcut");
            Check(!InstallationLifecycle.ShouldCreateStartMenu(target), "shortcut ownership updates preserve the disabled menu preference");
            InstallationLifecycle.SetStartMenuPreference(target, true);
            Check(InstallationLifecycle.ShouldCreateStartMenu(target), "menu creation can be explicitly enabled again");
            Console.WriteLine($"RESULT {checks} completion-page checks passed"); return 0;
        }
        finally { form.Close(); app.Shutdown(); }
    }
}
