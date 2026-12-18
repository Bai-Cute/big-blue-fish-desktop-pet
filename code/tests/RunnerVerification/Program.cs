using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net;
using System.Reflection;
using System.Text;
using BigBlueFish.Windows;

internal static class Program
{
    private sealed class WeatherFixture : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                """{"current":{"time":"WEATHER_TIME","temperature_2m":21,"apparent_temperature":20,"relative_humidity_2m":65,"weather_code":0,"wind_speed_10m":8},"daily":{"temperature_2m_min":[18],"temperature_2m_max":[25],"precipitation_probability_max":[10]}}""".Replace("WEATHER_TIME", DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-ddTHH:mm"))) });
    }
    private sealed class OfflineWeather : HttpMessageHandler
    {
        internal static int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            throw new HttpRequestException("offline weather transport test");
        }
    }
    private static int checks;
    private static void Check(bool value, string description)
    {
        if (!value) throw new Exception(description);
        Console.WriteLine("PASS " + description);
        checks++;
    }

    static async Task<int> Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--agent-brief-export")
        {
            Directory.CreateDirectory(args[1]);
            using var source = new CompanionBrain(Process.Start, TimeSpan.FromSeconds(60), newsRoll: () => 1);
            var material = await source.AgentSpeechBrief(false, false, CancellationToken.None);
            File.WriteAllText(Path.Combine(args[1], "normal.txt"), material.Text);
            Console.WriteLine("Exported actual host-built Agent brief, without OCR or model inference."); return 0;
        }
        if (args.Length > 0 && args[0] == "--fake-runner") return await FakeRunner(int.Parse(args[1]), args[2], args.Length < 4 || args[3] == "gpu");
        try
        {
            if (args[0] == "--capture-fallback") return await CaptureFallbackVerification.Run(args.Contains("--live"));
            if (args[0] == "--outfits")
            {
                var fish = Path.GetFullPath("code/BigBlueFish.Windows/assets/fish");
                var test = Directory.CreateTempSubdirectory("fish-outfits-");
                Environment.CurrentDirectory = test.FullName;
                var settings = new CompanionPreferences { WinterOutfit = true, SoftwareVideo = true, GpuEnabled = false, WeatherRegionCode = "350622" };
                settings.Save();
                var restored = CompanionPreferences.Read();
                Check(restored.WinterOutfit && restored.SoftwareVideo && !restored.GpuEnabled && restored.WeatherRegionCode == "350622", "outfit, decoder, GPU and location persist independently");
                foreach (var file in Directory.GetFiles(fish, "*.webm"))
                {
                    var name = Path.GetFileName(file);
                    if (name == "冬装转常服.webm") continue;
                    Check(File.Exists(Path.Combine(fish, "winter", name)) && restored.AnimationFile(name) == Path.Combine("winter", name) && new CompanionPreferences().AnimationFile(name) == name, name);
                }
                var p = new CompanionPreferences();
                var t = new DateTime(2027, 1, 1);
                Check(!p.ShouldSleep(t) && !p.AutoWinter, "opt in");
                p.SleepSchedule = p.AutoWinter = true;
                Check(p.ShouldSleep(t.AddMinutes(-30)) && !p.ShouldSleep(t.AddMinutes(-31)) && !p.ShouldSleep(t.AddMinutes(450)), "sleep boundaries");
                p.OverrideSleep(false,t);
                Check(!p.ShouldSleep(t.AddHours(1)) && p.ShouldSleep(t.AddHours(24)), "manual wake expires");
                p.BedMinute = 600; p.WakeMinute = 720;
                Check(p.ShouldSleep(t.AddHours(11)) && !p.ShouldSleep(t.AddHours(12)), "daytime");
                Check(p.ApplySeason(t.AddDays(-1)) && p.WinterOutfit, "December");
                p.WinterOutfit = false;
                Check(!p.ApplySeason(t) && !p.WinterOutfit && p.ApplySeason(t.AddMonths(2)) && !p.WinterOutfit, "season boundary");
                return 0;
            }
            if (args[0] == "--diagnostics") return DiagnosticVerification.Run(args[1]);
            if (args[0] == "--device-live") return await InferenceDeviceVerification.Live(args[1]);
            InferenceDeviceVerification.Rules();
            if (args[0] == "--performance-export") return PerformanceVerification.Export(args[1]);
            if (args[0] == "--latency-screen") return await LatencyVerification.Run(args[1]);
            if (args[0] == "--latency-fixture") return await LatencyVerification.Fixture(args[1]);
            if (args[0] == "--tray-check") return await TrayVerification.Run(args[1]);
            if (args[0] == "--news-rules") return NewsVerification.Rules();
            if (args[0] == "--news-live") return await NewsVerification.Live(args[1]);
            if (args[0] == "--speech-flow") return await SpeechFlowVerification.Run(args[1]);
            if (args[0] == "--daily-scheduling") return await SpeechFlowVerification.Run(args[1], schedulingOnly: true);
            if (args[0] == "--maintenance") return await MaintenanceVerification.Run(args[1]);
#if COMPANION_OCR
            if (args[0] == "--persona-screen") return await PersonaVerification.ActualScreen(args[1], args[2]);
#endif
            if (args[0] == "--persona-trial") return await PersonaVerification.Run(args[1], args[2], args[3], args.Length > 4 ? args[4] : null);
            if (args[0] == "--weather-cache") return await WeatherCacheVerification.Run(args[1], args.Contains("--live"));
            string root = Path.GetFullPath(args[0]);
            Directory.CreateDirectory(root);
            Environment.CurrentDirectory = root;
            if (args.Contains("--real-weather-offline"))
            {
                using var offlineClient = new HttpClient(new OfflineWeather());
                using var actual = new CompanionBrain(Process.Start, TimeSpan.FromSeconds(60), offlineClient, args[2])
                    { StopOnBattery = false, WeatherRegionCode = "350622" };
                var text = await actual.GenerateWeather();
                Check(text.Length > 0 && text.Contains("云霄"), "real model broadcasts selected district from persisted weather with offline HTTP transport");
                Check(OfflineWeather.Calls == 0, "recent persisted weather reaches real model without HTTP fetch");
                actual.Stop();
                Check(actual.RunnerPid == null, "real weather verification unloads its own runner");
                Console.WriteLine("REAL OFFLINE WEATHER " + text);
                return 0;
            }
            if (args.Contains("--real-model"))
            {
                using var actual = new CompanionBrain { StopOnBattery = false };
                var text = await actual.Generate(false, false);
                Check(text.Length > 0 && text.Contains("主人"), "real local model generates text through production request and completion path");
                int pid = actual.RunnerPid!.Value;
                Check((await actual.Generate(false, false)).Length > 0 && actual.RunnerPid == pid, "real ready model remains resident and is reused");
                using (var process = Process.GetProcessById(pid)) { process.Kill(true); process.WaitForExit(); }
                Check((await actual.Generate(false, false)).Length > 0 && actual.RunnerPid != pid, "real model restarts after runner exits without app restart");
                actual.Stop();
                Check(actual.RunnerPid == null, "real model process is unloaded after test");
                Console.WriteLine($"RESULT {checks} real model checks passed ({CompanionBrain.InputMode}); response: {text}");
                return 0;
            }
            Directory.CreateDirectory("runtime");
            Directory.CreateDirectory("models");
            File.WriteAllText("runtime/llama-server.exe", "fault-injection fixture, never a release component");
            using (var fixture = new BinaryWriter(File.Create("models/Qwen3.5-4B-heretic-Q4_K_M.gguf")))
            { fixture.Write(0x46554747u); fixture.Write(3u); fixture.Write(1ul); fixture.Write(1ul); }
            var modePath = Path.Combine(root, "runner-mode.txt");
            var confirmed = new HashSet<int>();
            var children = new List<int>();
            var launches = new List<string[]>();
            Process? Start(ProcessStartInfo original)
            {
                launches.Add(original.ArgumentList.ToArray());
                bool gpu = original.ArgumentList[original.ArgumentList.IndexOf("-ngl") + 1] != "0";
                int index = original.ArgumentList.IndexOf("--port");
                string port = original.ArgumentList[index + 1];
                original.FileName = Environment.ProcessPath!;
                original.ArgumentList.Clear();
                if (Path.GetFileNameWithoutExtension(original.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                    original.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
                foreach (var value in new[] { "--fake-runner", port, modePath, gpu ? "gpu" : "cpu" }) original.ArgumentList.Add(value);
                var process = Process.Start(original)!;
                confirmed.Remove(process.Id);
                children.Add(process.Id);
                return process;
            }
            using var weatherClient = new HttpClient(new WeatherFixture());
            using var brain = new CompanionBrain(Start, TimeSpan.FromSeconds(5), weatherClient, gpuDevices: _ => Task.FromResult("Vulkan0: verification GPU (16384 MiB, 15000 MiB free)"), runtimeDirectory: Path.Combine(root, "runtime")) { StopOnBattery = false };
            async Task Ensure(CancellationToken token = default) =>
                await (Task)typeof(CompanionBrain).GetMethod("EnsureRunner", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(brain, [token])!;
            // The OS may recycle a PID after an earlier check already confirmed termination.
            bool Exited(int pid)
            {
                if (confirmed.Contains(pid)) return true;
                try
                {
                    using var process = Process.GetProcessById(pid);
                    if (!process.HasExited && !process.WaitForExit(3000)) return false;
                }
                catch (ArgumentException) { }
                confirmed.Add(pid);
                return true;
            }

            File.WriteAllText(modePath, "loading");
            var failed = await brain.Generate(false, false);
            Check(failed.Length == 0 && brain.RunnerPid == null && !brain.Busy, "ordinary generation loading failure clears runner and busy state");
            Check(Exited(children[^1]), "failed loading child actually exits");
            File.WriteAllText(modePath, "ready");
            var recovered = await brain.Generate(false, false);
            Check(recovered.Length > 0 && brain.RunnerPid != null, "same brain recovers on next generation without restarting app");
            int healthyPid = brain.RunnerPid!.Value;
            await Ensure();
            Check(brain.RunnerPid == healthyPid, "healthy resident runner is reused after health check");
            File.WriteAllText(modePath, "unhealthy");
            try { await Ensure(); throw new Exception("Expected failed health/startup"); } catch (TimeoutException) { }
            Check(brain.RunnerPid == null && Exited(healthyPid) && Exited(children[^1]), "alive but unhealthy runner is replaced and failed replacement is cleaned");
            File.WriteAllText(modePath, "ready");
            await Ensure();
            Check(brain.RunnerPid != null, "health failure can recover on subsequent request");
            File.WriteAllText(modePath, "bad-generation");
            int badPid = brain.RunnerPid!.Value;
            Check((await brain.Generate(false, false)).Length == 0 && brain.RunnerPid == null && Exited(badPid), "local completion HTTP failure invalidates resident runner");
            File.WriteAllText(modePath, "ready");
            Check((await brain.Generate(false, false)).Length > 0, "completion failure recovers on next request");
            brain.Stop();
            File.WriteAllText(modePath, "loading");
            Check((await brain.GenerateWeather()).Length == 0 && brain.RunnerPid == null && !brain.Busy && Exited(children[^1]), "weather request loading failure clears runner");
            File.WriteAllText(modePath, "ready");
            Check((await brain.GenerateWeather()).Length > 0 && brain.RunnerPid != null, "weather request recovers on same brain after loading failure");
            brain.Stop();
            File.WriteAllText(modePath, "hang");
            using (var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(800)))
            {
                try { await Ensure(cancel.Token); throw new Exception("Expected cancellation"); } catch (OperationCanceledException) { }
            }
            Check(brain.RunnerPid == null && Exited(children[^1]), "cancelled loading kills the child even when health request hangs");
            File.WriteAllText(modePath, "exit");
            try { await Ensure(); throw new Exception("Expected exited child"); } catch (IOException) { }
            Check(brain.RunnerPid == null && Exited(children[^1]), "child startup exit releases process reference");

            File.WriteAllText(modePath, "out-of-memory");
            await brain.WarmUp();
            Check(brain.RunnerPid == null && brain.Status.Contains("内存或显存不足"), "warmup preserves startup memory failure reason and disposes failed runner");
            File.WriteAllText(modePath, "loading");
            await brain.WarmUp();
            Check(brain.RunnerPid == null && !brain.Busy && Exited(children[^1]), "warmup failure continues to clean up correctly");
            File.WriteAllText(modePath, "ready");
            await brain.WarmUp();
            Check(brain.RunnerPid != null, "warmup retries successfully on same brain");
            brain.Stop();
            Check(children.All(Exited), "no injected child remains alive after stop");
            Check(launches.Where(a => a[Array.IndexOf(a, "-ngl") + 1] != "0").All(a => a[Array.IndexOf(a, "-ngl") + 1] == "auto" && a[Array.IndexOf(a, "--fit") + 1] == "on"), "GPU startup lets llama.cpp fit layers to available device memory");
            Check(launches.All(a => !a.Contains("--log-disable") && a[Array.IndexOf(a, "--log-verbosity") + 1] == "4"), "runtime library INFO device placement is available without DEBUG token logging");
            Check(launches.Where(a => a[Array.IndexOf(a, "-ngl") + 1] != "0").All(a => !a.Contains("--device") && !a.Contains("--main-gpu") && !a.Contains("--tensor-split") && !a.Contains("--split-mode")), "GPU auto allocation has no pinned device or fixed split");
            Check(brain.ExecutionDevice == "未运行", "stopped runner clears device status");
            brain.UseGpu = false; File.WriteAllText(modePath, "ready"); await brain.WarmUp();
            var cpu = launches[^1];
            Check(brain.ExecutionDevice == "CPU", "CPU model allocation reports CPU");
            Check(cpu[Array.IndexOf(cpu, "-ngl") + 1] == "0" && cpu[Array.IndexOf(cpu, "--fit") + 1] == "off" && cpu[Array.IndexOf(cpu, "-ub") + 1] == "512", "CPU mode keeps explicit CPU layers and its microbatch");
            brain.Stop(); Check(children.All(Exited), "CPU verification leaves no injected process alive");
            brain.UseGpu = true; File.WriteAllText(modePath, "gpu-fail"); await brain.WarmUp();
            Console.WriteLine("Fallback fixture state: pid=" + brain.RunnerPid + ", status=" + brain.Status + ", launch=" + string.Join(" ", launches[^1]));
            Check(brain.RunnerPid != null && brain.Status.Contains("CPU兼容模式") && launches[^1][Array.IndexOf(launches[^1], "--device") + 1] == "none", "GPU initialization failure retries once on CPU and reports actual compatibility mode");
            int fallback = brain.RunnerPid!.Value;
            Check(brain.ExecutionDevice == "CPU", "GPU failure clears previous device allocation and reports actual CPU fallback");
            Check((await brain.Generate(false, false)).Length > 0 && brain.RunnerPid == fallback && brain.Status.Contains("CPU兼容模式"), "healthy CPU compatibility runner is reused without repeated failing GPU launches");
            brain.Stop(); Check(children.All(Exited), "GPU fallback verification leaves no child process alive");
            File.WriteAllText(modePath, "gpu-access-violation"); await brain.WarmUp();
            Check(brain.RunnerPid != null && brain.Status.Contains("CPU兼容模式"), "bare GPU access violation without stderr falls back to CPU");
            brain.Stop(); Check(children.All(Exited), "bare crash fallback leaves no processes");
            Check(CompanionBrain.GpuMicroBatch("Vulkan0: Arc (18409 MiB, 17000 MiB free)") == 2048, "high-memory GPU preserves verified microbatch");
            Check(CompanionBrain.GpuMicroBatch("Vulkan0: AMD (8886 MiB, 8441 MiB free)\nVulkan1: RTX3050 (3979 MiB, 3382 MiB free)") == 128, "smallest reported device budget protects mixed laptop GPUs");
            Check(CompanionBrain.GpuMicroBatch("Vulkan0: GPU (8192 MiB, 6000 MiB free)") == 512, "medium free-memory budget uses intermediate compute buffer");

            var content = "前台应用：Code\n窗口正文：蓝色大肥鱼项目，正在修改 CompanionBrain.cs";
            var request = CompanionBrain.SpeechRequest(content);
            Check(request.Contains(content) && request.Contains("屏幕资料结束"), "SpeechRequest preserves current screen content as delimited data");
            var ocr = CompanionBrain.OcrSpeechRequest("我：明天中午一起吃火锅，十二点见。");
            Check(ocr.Contains("明天中午一起吃火锅") && !ocr.Contains("你是"), "OCR user message preserves chat topic without persona instructions");
            string prefix = brain.SpeechPrefix(CompanionBrain.OcrPersona);
            var messages = CompanionBrain.BuildMessages(prefix + BuiltInDialogue.ReactionHint(), ocr);
            Check(((string)messages[0].content).StartsWith(prefix, StringComparison.Ordinal),
                "fixed production instructions precede variable reaction and screen data");
            Check(messages.Length == 2 && messages[0].role == "system" && messages[1].role == "user", "production messages preserve standard system/user roles");
            Check(((string)messages[0].content).Contains("聊天正文") && ((string)messages[0].content).Contains("这一回可以") && (string)messages[1].content == ocr,
                "observer guidance and random voice are system instructions while user content is screen data");
            Check(CompanionBrain.BuildMessages(CompanionBrain.Persona, request, new CompanionWindowImage("data:image/jpeg;base64,AA==", 1, 1))[1].content is object[] { Length: 2 },
                "vision content keeps image and screen text in the user role");
            Check(CompanionBrain.Persona.Contains("当前活动") && CompanionBrain.Persona.Contains("桌面、新标签页、主页"), "Persona matches current content and entry-screen behavior");
            Check(CompanionPreferences.NormalizeName("  鲸鲸\n ", "鱼鱼") == "鲸鲸" && CompanionPreferences.NormalizeName(" ", "鱼鱼") == "鱼鱼"
                && CompanionPreferences.NormalizeName("一二三四五六七八九", "鱼鱼") == "一二三四五六七八", "names are trimmed, defaulted and capped");
            foreach (var task in new[] { CompanionBrain.FixedSpeechInstructions(CompanionBrain.OcrPersona), CompanionBrain.WeatherPersona, CompanionBrain.NewsPersona })
                Check(!task.Contains("鱼鱼") && !task.Contains("你是") && !task.Contains("撒娇") && !task.Contains("可爱"), "task rules carry no identity or personality");
            Check(CompanionDialogue.DefaultCard.Contains("{{自称}}") && CompanionDialogue.DefaultCard.Contains("语气演示") && !CompanionDialogue.DefaultCard.Contains("鱼鱼"),
                "shipped card is the local voice with name placeholders");
            var named = new CompanionPreferences { SelfName = "鲸鲸", UserAddress = "前辈" };
            string rendered = named.Render(CompanionDialogue.DefaultCard + CompanionBrain.FixedSpeechInstructions(CompanionBrain.Persona));
            Check(rendered.Contains("鲸鲸") && rendered.Contains("前辈") && !rendered.Contains("鱼鱼") && !rendered.Contains("主人") && !rendered.Contains("{{"), "card and task rules render both names");
            Check(new CompanionPreferences { SelfName = "主人鱼" }.Render("鱼鱼") == "主人鱼", "a name containing the other legacy word is not rewritten");
            Check(named.Render("主人，正在请 Agent 回应这次吐字测试～") == "前辈，正在请 Agent 回应这次吐字测试～" && named.Render(CompanionPreferences.BatteryPauseLabel) == "拔电时暂停鲸鲸的AI功能", "notices and settings labels use both names");
            Check(!CompanionBrain.NewsRequest("x").Contains("主人"), "news request leaves the address to the persona card");
            using (var briefBrain =new CompanionBrain(Process.Start, TimeSpan.FromSeconds(60), newsRoll: () => 1))
            {
                briefBrain.Names = named;
                Check(briefBrain.SpeechPrefix(CompanionBrain.OcrPersona).Contains("鲸鲸") && briefBrain.SpeechPrefix(CompanionBrain.Persona).Contains("前辈"), "built-in voice supports both names");
                Check(named.ContextLimit == 262144, "context limit default");
                named.SetContextLimit(65536); named.AgentHarnessId = "dsh-desktop";
                Check(named.ContextLimit == 262144, "context independent per harness");
                named.CustomPersona = true;
                CompanionDialogue.SaveCard("{{自称}}是一名沉稳的领航员，称呼对方为{{称呼}}。");
                foreach (string task in new[] { CompanionBrain.Persona, CompanionBrain.OcrPersona, CompanionBrain.NewsPersona, CompanionBrain.WeatherPersona })
                {
                    string prompt = briefBrain.SpeechPrefix(task);
                    Check(prompt.Contains("鲸鲸是一名沉稳的领航员") && prompt.Contains("前辈")
                        && !prompt.Contains("语气演示") && !prompt.Contains("女仆"), "custom voice excludes built-in examples in every task");
                }
                Check((await briefBrain.AgentSpeechBrief(false, false, CancellationToken.None)).ReactionHint == "", "custom persona has no random reaction");
                named.CustomPersona = false;
                Check(!briefBrain.SpeechPrefix(CompanionBrain.Persona).Contains("领航员") && CompanionDialogue.Card().Contains("领航员"), "disabling persona preserves card but never sends it");
                var briefs = new HashSet<string>();
                for (int i = 0; i < 60; i++) briefs.Add((await briefBrain.AgentSpeechBrief(false, false, CancellationToken.None)).Text);
                var brief = briefs.First();
                Check(brief.Contains(CompanionBrain.AgentSpeechInstructions(false).Replace("主人", "用户")) && !brief.Contains("主人") && !brief.Contains("鱼鱼")
                    && brief.Contains("屏幕资料结束") && !brief.Contains(CompanionDialogue.OcrObserverGuidance), "Agent brief carries scene guidance and screen material");
                Check(!brief.Contains("鱼鱼最想说") && !brief.Contains("你是") && !brief.Contains("撒娇") && !brief.Contains("语气演示"),
                    "Agent brief leaves identity and personality to the persona card");
                Check(briefs.Count >= 2 && briefs.All(b => b.Contains("这一回可以")), "Agent brief rolls the same random reaction hint per event");
                Check((await briefBrain.AgentSpeechBrief(true, false, CancellationToken.None)).Text is var weatherBrief && weatherBrief.Contains(CompanionBrain.WeatherPersona.Replace("主人", "用户")) && !weatherBrief.Contains("鱼鱼") && !weatherBrief.Contains("主人"),
                    "Agent weather brief uses weather guidance without the built-in self-name");
            }
            Console.WriteLine($"RESULT {checks} runner/prompt checks passed ({CompanionBrain.InputMode}); child responses are fault fixtures, not real model evaluation");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static async Task<int> FakeRunner(int port, string modePath, bool gpu)
    {
        if (File.ReadAllText(modePath) == "exit") return 1;
        if (File.ReadAllText(modePath) == "out-of-memory") { Console.Error.WriteLine("ggml_vulkan: ErrorOutOfDeviceMemory; failed to allocate compute buffers"); return 1; }
        if (gpu && File.ReadAllText(modePath) == "gpu-access-violation") return unchecked((int)0xC0000005);
        if (gpu && File.ReadAllText(modePath) == "gpu-fail") { Console.Error.WriteLine("ggml_vulkan: ErrorDeviceLost"); return 1; }
        if (gpu)
        {
            Console.WriteLine("llama_prepare_model_devices: using device Vulkan0 (verification GPU) (unknown id) - 15000 MiB free");
            Console.WriteLine("load_tensors: Vulkan0 model buffer size = 2572.86 MiB");
        }
        else Console.WriteLine("load_tensors: CPU_Mapped model buffer size = 2572.86 MiB");
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        while (true)
        {
            var context = await listener.GetContextAsync();
            string mode = File.ReadAllText(modePath);
            if (mode == "hang") { await Task.Delay(Timeout.InfiniteTimeSpan); continue; }
            bool health = context.Request.Url!.AbsolutePath == "/health";
            bool template = context.Request.Url!.AbsolutePath == "/apply-template";
            bool prefill = context.Request.Url!.AbsolutePath == "/completion";
            bool failed = health ? mode is "loading" or "unhealthy" : mode == "bad-generation";
            context.Response.StatusCode = failed ? 503 : 200;
            string response = failed ? "{\"error\":\"loading failure fixture\"}" : health ? "{\"status\":\"ok\"}"
                : template ? "{\"prompt\":\"fixture template without production prefix\"}"
                : prefill ? "{\"content\":\"\"}"
                : "data: {\"choices\":[{\"delta\":{\"content\":\"主人，小女仆来给你加油啦～\"}}]}\n\ndata: [DONE]\n\n";
            var bytes = Encoding.UTF8.GetBytes(response);
            context.Response.ContentType = health || failed || template || prefill ? "application/json" : "text/event-stream";
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        }
    }
}
