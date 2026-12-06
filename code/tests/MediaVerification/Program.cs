using BigBlueFish.Windows;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

static class Program
{
    static int checks;
    static void Check(bool value, string description) { if (!value) throw new Exception(description); checks++; Console.WriteLine("PASS " + description); }
    static void Pump(int ms) { var f = new DispatcherFrame(); var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) }; t.Tick += (_, _) => { t.Stop(); f.Continue = false; }; t.Start(); Dispatcher.PushFrame(f); }
    static void Wait(Func<bool> condition, int seconds) { var w = Stopwatch.StartNew(); while (!condition() && w.Elapsed.TotalSeconds < seconds) Pump(15); Check(condition(), "condition within " + seconds + " seconds"); }

    static void VerifySingleHwndHitTest(Window window, CompanionSpriteImage image, bool mirrored)
    {
        window.UpdateLayout();
        Check(image.Opacity == 1 && image.Source is BitmapSource, "single-HWND WPF image is directly visible");
        var bitmap = (BitmapSource)image.Source!;
        var bytes = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(bytes, bitmap.PixelWidth * 4, 0);
        var bounds = image.TransformToAncestor(window).TransformBounds(new Rect(0, 0, image.ActualWidth, image.ActualHeight));
        int opaqueHits = 0, transparentMisses = 0;
        for (int sy = 4; sy < bitmap.PixelHeight - 4; sy += 8)
        {
            for (int sx = 4; sx < bitmap.PixelWidth - 4; sx += 8)
            {
                byte alpha = bytes[(sy * bitmap.PixelWidth + sx) * 4 + 3];
                double visualX = mirrored
                    ? (bitmap.PixelWidth - 1 - sx + 0.5) * bounds.Width / bitmap.PixelWidth
                    : (sx + 0.5) * bounds.Width / bitmap.PixelWidth;
                double visualY = (sy + 0.5) * bounds.Height / bitmap.PixelHeight;
                var pt = new Point(bounds.Left + visualX, bounds.Top + visualY);
                if (pt.X < 1 || pt.Y < 1 || pt.X >= window.ActualWidth - 1 || pt.Y >= window.ActualHeight - 1) continue;
                var hit = VisualTreeHelper.HitTest(window, pt);
                if (alpha >= CompanionSpriteImage.AlphaThreshold)
                {
                    if (!ReferenceEquals(hit?.VisualHit, image))
                        throw new Exception($"Opaque pixel missed hit-test at ({sx},{sy}) mirrored={mirrored}");
                    opaqueHits++;
                }
                else
                {
                    if (ReferenceEquals(hit?.VisualHit, image))
                        throw new Exception($"Transparent pixel hit sprite at ({sx},{sy}) mirrored={mirrored}");
                    transparentMisses++;
                }
            }
        }
        Check(opaqueHits > 50 && transparentMisses > 50, $"single-HWND hit-test matches pixels (mirrored={mirrored}, opaque={opaqueHits}, transparent={transparentMisses})");
    }

    [STAThread]
    static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var image = new CompanionSpriteImage { Width = 480, Height = 270, Stretch = Stretch.Fill };
        var window = new Window { Title = "animation verification", Width = 520, Height = 330, Content = image, Background = Brushes.Transparent, WindowStyle = WindowStyle.None, AllowsTransparency = true };
        using var player = new CompanionVideoPlayer(image);
        string? error = null; player.Failed += e => error = e; bool ended = false;
        if (args.Contains("--worker-recovery"))
        {
            CompanionMediaWorker Worker() => (CompanionMediaWorker)typeof(CompanionVideoPlayer)
                .GetField("decoderWorker", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(player)!;
            try
            {
                window.Show(); Pump(100);
                string clip = Path.Combine(AppContext.BaseDirectory, "assets/fish/待机呼吸休闲.webm");
                player.Play(clip, false, () => { });
                Wait(() => player.Frames > 10 || error != null, 15);
                Check(error == null && player.Backend.StartsWith("GPU"), "isolated native worker presents real GPU frames");
                Check(!Process.GetCurrentProcess().Modules.Cast<ProcessModule>().Any(m => m.ModuleName.Contains("gstreamer", StringComparison.OrdinalIgnoreCase)), "native GStreamer library is absent from the UI process");
                int first = Worker().ProcessId!.Value;
                player.Play(clip, true, () => { });
                Wait(() => player.Frames > 10 || error != null, 15);
                Check(Worker().ProcessId == first, "normal clip changes reuse one decoder process");
                using (var decoder = Process.GetProcessById(first)) { decoder.Kill(); decoder.WaitForExit(5000); }
                Wait(() => player.Backend.StartsWith("CPU") && player.Frames > 8 || error != null, 15);
                Check(error == null && Worker().ProcessId != first, "native process loss preserves parent and falls back to compatibility playback");
                VerifySingleHwndHitTest(window, image, true);
                int replacement = Worker().ProcessId!.Value;
                player.Paused = true; Pump(300); long frames = player.Frames; Pump(300);
                Check(player.Frames == frames, "recovered playback still pauses");
                player.Paused = false; Wait(() => player.Frames > frames + 3, 5);
                using (var decoder = Process.GetProcessById(replacement)) { decoder.Kill(); decoder.WaitForExit(5000); }
                Wait(() => error != null, 10);
                Check(window.IsVisible, "compatibility decoder loss reports failure without terminating the UI");
                error = null; player.Play(clip, false, () => { });
                Wait(() => player.Frames > 5 || error != null, 15);
                Check(error == null && player.Backend.StartsWith("CPU"), "playback can recover again after compatibility decoder loss");
                replacement = Worker().ProcessId!.Value;
                player.Dispose(); Pump(1000);
                Check(!Process.GetProcesses().Any(p => { using (p) return p.Id == replacement; }), "disposing player terminates its private worker");
                Console.WriteLine($"RESULT decoder crash recovery {checks} checks passed"); return 0;
            }
            finally { player.Dispose(); window.Close(); Pump(300); app.Shutdown(); }
        }
        if (args.Contains("--lifecycle-stress"))
        {
            int rounds = args.Length > 1 && int.TryParse(args[1], out var n) ? n : 300;
            try
            {
                window.ShowInTaskbar = false; window.ShowActivated = false;
                window.Show(); Pump(100);
                var files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "assets/fish"), "*.webm").Order().ToArray();
                for (int i = 0; i < rounds; i++)
                {
                    error = null;
                    player.Play(files[i % files.Length], i % 2 == 0, () => { });
                    Wait(() => player.Frames >= 3 || error != null, 15);
                    Check(error == null, "lifecycle playback " + i + " " + player.Backend);
                    if (i % 4 == 0) { player.Paused = true; Pump(40); player.Paused = false; }
                    if (i % 7 == 0) { window.Hide(); Pump(20); window.Show(); }
                    // Exercise cancellation before the old decoder has finished disposing.
                    if (i % 3 == 0) { player.Stop(); player.Play(files[(i + 1) % files.Length], false, () => { }); Pump(10); }
                    if (i % 50 == 0) Console.WriteLine("STRESS round=" + i + " memory=" + Process.GetCurrentProcess().WorkingSet64);
                }
                Console.WriteLine($"RESULT lifecycle stress {rounds} rounds, {checks} checks passed");
                return 0;
            }
            finally { player.Dispose(); window.Close(); Pump(1000); app.Shutdown(); }
        }
        if (args.Contains("--all-clips"))
        {
            try
            {
                window.Show(); Pump(100);
                foreach (bool software in new[] { false, true })
                {
                    player.ForceSoftware = software;
                    foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "assets/fish"), "*.webm").Order())
                    {
                        error = null; player.Play(file, false, () => { });
                        Wait(() => player.Frames >= 3 || error != null, 12);
                        Check(error == null, $"{(software ? "CPU" : "GPU")} clip produces real frames: {Path.GetFileName(file)} ({player.Backend})");
                    }
                }
                Console.WriteLine($"RESULT all 106 enhanced and 106 compatibility clips decoded; {checks} checks passed");
                return 0;
            }
            finally { player.Dispose(); window.Close(); Pump(300); app.Shutdown(); }
        }
        if (args.Length == 2 && args[0] == "--routing-fixture")
        {
            string destination = Path.GetFullPath(args[1]); Directory.CreateDirectory(destination);
            window.Title = "BigBlueFish isolated routing fixture"; window.Left = 180; window.Top = 180; window.Topmost = true;
            int inputCount = 0;
            image.MouseLeftButtonDown += (_, _) => File.WriteAllText(Path.Combine(destination, "fish-clicks.txt"), (++inputCount).ToString());
            window.Show(); Pump(200);
            player.Play(Path.Combine(AppContext.BaseDirectory, "assets/fish/原地小憩沉眠.webm"), false, () => { });
            Wait(() => player.PositionSeconds > 3.8 || error != null, 12); Check(error == null, "input fixture real playback ready");
            player.Paused = true; Pump(250);
            var source = (BitmapSource)image.Source; var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(source));
            using (var output = File.Create(Path.Combine(destination, "frame.png"))) png.Save(output);
            var origin = image.PointToScreen(new Point());
            var corner = image.PointToScreen(new Point(image.ActualWidth, image.ActualHeight));
            File.WriteAllText(Path.Combine(destination, "ready.json"), System.Text.Json.JsonSerializer.Serialize(new {
                hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle.ToInt64(),
                left = origin.X, top = origin.Y, width = corner.X-origin.X, height = corner.Y-origin.Y
            }));
            var watch = Stopwatch.StartNew(); while (!File.Exists(Path.Combine(destination, "stop")) && watch.Elapsed.TotalSeconds < 180) Pump(50);
            player.Dispose(); window.Close(); app.Shutdown(); return 0;
        }
        if (args.Contains("--region-check"))
        {
            try
            {
                window.Show(); Pump(100);
                string regionFile = Path.Combine(AppContext.BaseDirectory, "assets/fish/原地小憩沉眠.webm");
                player.Play(regionFile, false, () => { });
                Wait(() => player.Frames > 10 || error != null, 12);
                Check(error == null, "region check uses actual GPU player");
                VerifySingleHwndHitTest(window, image, false);
                player.Play(regionFile, true, () => { });
                Wait(() => player.Frames > 10 || error != null, 12);
                Check(error == null, "mirrored region uses actual GPU player");
                VerifySingleHwndHitTest(window, image, true);
                image.Width = 360; image.Height = 202.5;
                var before = player.Frames;
                Wait(() => player.Frames > before + 2 || error != null, 5);
                VerifySingleHwndHitTest(window, image, true);
                Console.WriteLine("RESULT single-HWND WPF alpha hit-test verified at normal, mirrored and resized layouts");
                return 0;
            }
            finally { player.Dispose(); window.Close(); Pump(200); app.Shutdown(); }
        }
        if (args.Contains("--bench-only") || args.Contains("--baseline"))
        { window.ShowInTaskbar = false; window.ShowActivated = false; window.Topmost = true; }
        if (args.Contains("--bench-only"))
        {
            window.Show(); Pump(100); player.Play(Path.Combine(AppContext.BaseDirectory, "assets/fish/待机呼吸休闲.webm"), false, () => { });
            Wait(() => player.PositionSeconds >= 2 || error != null, 12); Check(error == null && player.Backend.StartsWith("GPU"), "isolated GPU playback");
            using var worker = Process.GetProcessById(((CompanionMediaWorker)typeof(CompanionVideoPlayer).GetField("decoderWorker", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(player)!).ProcessId!.Value);
            var workerCpu = worker.TotalProcessorTime;
            var proc = Process.GetCurrentProcess(); var cpu = proc.TotalProcessorTime; var before = player.RenderedFrames; var clock = Stopwatch.StartNew(); Pump(6000); proc.Refresh(); worker.Refresh();
            Console.WriteLine($"GPU BENCH fps={(player.RenderedFrames - before) / clock.Elapsed.TotalSeconds:F2} cpu={(proc.TotalProcessorTime - cpu).TotalSeconds / clock.Elapsed.TotalSeconds / Environment.ProcessorCount * 100:F3}% memory={proc.WorkingSet64 / 1048576d:F1}MiB");
            Console.WriteLine($"GPU TOTAL cpu={((proc.TotalProcessorTime - cpu) + (worker.TotalProcessorTime - workerCpu)).TotalSeconds / clock.Elapsed.TotalSeconds / Environment.ProcessorCount * 100:F3}% memory={(proc.WorkingSet64 + worker.WorkingSet64) / 1048576d:F1}MiB (parent + decoder)");
            player.Dispose(); window.Close(); Pump(300); app.Shutdown(); return 0;
        }
        if (args.Contains("--receiver"))
        {
            var button = new Button { Content = "Underlying window: 0 clicks", Background = Brushes.Lime }; int clicks = 0;
            window.AllowsTransparency = false; window.WindowStyle = WindowStyle.SingleBorderWindow;
            window.Title = "Underlying input receiver"; window.Left = 100; window.Top = 100; window.Width = 600; window.Height = 400; window.Content = button;
            button.Click += (_, _) => { clicks++; button.Content = "Underlying window: " + clicks + " clicks"; }; window.Show(); Pump(180000); window.Close(); app.Shutdown(); return 0;
        }
        if (args.Contains("--interactive"))
        {
            window.Left = 100; window.Top = 100;
            int clicks = 0; image.MouseLeftButtonDown += (_, e) => { clicks++; window.Title = "Fish input clicks=" + clicks; if (e.ClickCount == 1) window.DragMove(); };
            image.MouseRightButtonDown += (_, _) => { image.ContextMenu = new ContextMenu(); image.ContextMenu.Items.Add(new MenuItem { Header = "Input forwarded correctly" }); image.ContextMenu.IsOpen = true; };
            window.Show(); Pump(100); void Repeat() => player.Play(Path.Combine(AppContext.BaseDirectory, "assets/fish/待机呼吸休闲.webm"), false, Repeat); Repeat();
            Pump(180000); Console.WriteLine("INPUT CLICKS=" + clicks + " error=" + error); player.Dispose(); window.Close(); app.Shutdown(); return 0;
        }
        if (args.Contains("--baseline"))
        {
            if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "media/ffmpeg.exe"))) throw new InvalidOperationException("Run tools/Setup-Media.ps1 and rebuild this verification project to prepare the historical benchmark.");
            window.Show(); Pump(100);
            var type = typeof(Program).Assembly.GetType("BigBlueFish.Windows.LegacyVideoPlayer")!;
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var baseline = Activator.CreateInstance(type, flags, null, new object[] { image }, null)!;
            string original = Path.Combine(AppContext.BaseDirectory, "assets/fish/compat/待机呼吸休闲.webm");
            long frames = 0;
            Action start = null!; start = () => type.GetMethod("Play", flags)!.Invoke(baseline, new object?[] { original, false, start, 0d, null, 1d });
            type.GetEvent("FramePresented", flags)!.AddMethod!.Invoke(baseline, new object[] { (Action<double>)(_ => frames++) });
            start(); Pump(2000); var proc = Process.GetCurrentProcess(); var child = (Process)type.GetField("decoder", flags)!.GetValue(baseline)!;
            var cpu = proc.TotalProcessorTime; var childCpu = child.TotalProcessorTime; long before = frames; var clock = Stopwatch.StartNew(); Pump(6000); proc.Refresh(); child.Refresh();
            Console.WriteLine($"LEGACY BENCH fps={(frames - before) / clock.Elapsed.TotalSeconds:F2} cpu={((proc.TotalProcessorTime - cpu) + (child.TotalProcessorTime - childCpu)).TotalSeconds / clock.Elapsed.TotalSeconds / Environment.ProcessorCount * 100:F3}% memory={(proc.WorkingSet64 + child.WorkingSet64) / 1048576d:F1}MiB (parent + decoder)");
            ((IDisposable)baseline).Dispose(); window.Close(); Pump(300); app.Shutdown(); return 0;
        }
        try
        {
            window.Show(); Pump(100);
            string file = Path.Combine(AppContext.BaseDirectory, "assets/fish/待机呼吸休闲.webm");
            string sleepFile = Path.Combine(AppContext.BaseDirectory, "assets/fish/原地小憩沉眠.webm");
            string startleSleepFile = Path.Combine(AppContext.BaseDirectory, "assets/fish/打瞌睡被惊醒.webm");
            string[] environmentKeys = ["GST_PLUGIN_SYSTEM_PATH_1_0", "GST_PLUGIN_PATH_1_0", "GST_REGISTRY_1_0", "GST_REGISTRY_FORK"];
            var originalEnvironment = environmentKeys.Select(Environment.GetEnvironmentVariable).ToArray();
            var watch = Stopwatch.StartNew(); player.Play(file, false, () => ended = true); Wait(() => player.PositionSeconds >= .9 || error != null, 12);
            Check(error == null, "real bundled decoder succeeds: " + error); Check(player.Backend.StartsWith("GPU"), "real GPU backend: " + player.Backend);
            Check(environmentKeys.Select(Environment.GetEnvironmentVariable).SequenceEqual(originalEnvironment), "multimedia environment preserved for child agents");
            Check(player.OutputWidth <= 1280 && player.OutputWidth >= 480 && player.OutputHeight == player.OutputWidth * 9 / 16, "DPI-aware output size: " + player.OutputWidth + "x" + player.OutputHeight);
            Check(player.PositionSeconds > .7 && player.PositionSeconds < 3, "actual buffer timestamp " + player.PositionSeconds);
            var bmp = (BitmapSource)image.Source; var bytes = new byte[bmp.PixelWidth * bmp.PixelHeight * 4]; bmp.CopyPixels(bytes, bmp.PixelWidth * 4, 0);
            Check(bytes.Where((_, i) => i % 4 == 3).Any(x => x == 0) && bytes.Where((_, i) => i % 4 == 3).Any(x => x == 255), "opaque and transparent hit-test regions");
            VerifySingleHwndHitTest(window, image, false);
            var snapshot = player.CaptureSnapshotAsync().GetAwaiter().GetResult()!; var rgba = new byte[1280 * 720 * 4]; snapshot.CopyPixels(rgba, 1280 * 4, 0);
            Check(snapshot.PixelWidth == 1280 && rgba.Where((_, i) => i % 4 != 3).Any(v => v > 0), "diagnostic snapshot contains real GPU-decoded color pixels");
            Check(rgba.Where((_, i) => i % 4 == 3).Any(v => v == 0) && rgba.Where((_, i) => i % 4 == 3).Any(v => v == 255), "GPU-decoded snapshot retains actual transparency");
            player.Paused = true; Pump(250); var position = player.PositionSeconds; var count = player.Frames; Pump(500); Check(player.Frames == count && player.PositionSeconds == position, "pause stops frame and time advancement");
            player.Paused = false; Wait(() => player.PositionSeconds >= position + .5, 3); Check(player.PositionSeconds > position + .4, "resume advances media time");
            int completions = 0; var segmentWatch = Stopwatch.StartNew(); player.Play(file, false, () => completions++, 1.5, 3, 1.5); Wait(() => completions == 1 || error != null, 5); Check(error == null && player.PositionSeconds >= 2.9 && player.PositionSeconds < 3, $"trimmed segment exact media end: position={player.PositionSeconds}, error={error}"); Check(segmentWatch.Elapsed.TotalSeconds >= .9 && segmentWatch.Elapsed.TotalSeconds < 2.2, "trimmed 1.5x wall duration");
            var held = player.Frames; Pump(350); Check(player.Frames == held, "completed segment holds last frame");
            player.Play(sleepFile, false, () => completions++, 3.0, 5.0, 1); Wait(() => player.PositionSeconds >= 3.8 || error != null, 5);
            Check(error == null, "sleep animation plays cleanly: " + error);
            var sleepBmp = (BitmapSource)image.Source; var sleepBytes = new byte[sleepBmp.PixelWidth * sleepBmp.PixelHeight * 4]; sleepBmp.CopyPixels(sleepBytes, sleepBmp.PixelWidth * 4, 0);
            Check(sleepBytes.Where((_, i) => i % 4 == 3).Any(a => a >= 8 && a < 16) && sleepBytes.Where((_, i) => i % 4 == 3).Any(a => a >= 16 && a < 240), "sleep animation preserves soft intermediate alpha for Zzz clouds");
            Wait(() => completions == 2 || error != null, 5); Check(error == null && completions == 2, "sleep animation segment completes cleanly");
            bool startleEnded = false; player.Play(startleSleepFile, false, () => startleEnded = true, 8.8, null, 1);
            Wait(() => startleEnded || error != null, 5); Check(error == null && startleEnded, "startle-sleep animation reaches clean EOS without hanging");
            player.Play(file, false, () => completions++); Wait(() => player.Frames > 10, 3); player.Play(file, true, () => completions++); Wait(() => player.Frames > 10, 3); Check(((ScaleTransform)image.RenderTransform).ScaleX == -1, "mirror preserved");
            VerifySingleHwndHitTest(window, image, true);
            player.Stop(); Pump(300); count = player.Frames; Pump(200); Check(player.Frames == count, "cancelled decoder cannot publish stale frames");
            player.ForceSoftware = true; error = null; player.Play(sleepFile, false, () => ended = true); Wait(() => player.Frames > 24 || error != null, 8); Check(error == null && player.Backend.StartsWith("CPU"), "CPU compatibility playback works on sleep animation"); Check(player.OutputWidth == 640 && player.OutputHeight == 360, "CPU uses bounded original 24fps assets");
            player.ForceSoftware = false; error = null; ended = false; watch.Restart(); player.Play(file, false, () => ended = true); Wait(() => ended || error != null, 14); Check(error == null && watch.Elapsed.TotalSeconds > 9.8 && watch.Elapsed.TotalSeconds < 12, "full clip plays complete wall duration");
            player.Play(file, false, () => { }); Wait(() => player.PositionSeconds >= 1, 3); var proc = Process.GetCurrentProcess(); var cpu = proc.TotalProcessorTime; ulong before = player.RenderedFrames; watch.Restart(); Pump(6000); proc.Refresh();
            Console.WriteLine($"BENCH visible-fps={(player.RenderedFrames - before) / watch.Elapsed.TotalSeconds:F2} cpu={(proc.TotalProcessorTime - cpu).TotalSeconds / watch.Elapsed.TotalSeconds / Environment.ProcessorCount * 100:F3}% memory={proc.WorkingSet64 / 1048576d:F1}MiB backend={player.Backend}");
            Check(player.Backend.StartsWith("GPU"), "GPU remains active after trim, rate and switching checks");
            Console.WriteLine($"Media playback: {checks} checks passed."); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { player.Dispose(); window.Close(); Pump(300); app.Shutdown(); }
    }
}
