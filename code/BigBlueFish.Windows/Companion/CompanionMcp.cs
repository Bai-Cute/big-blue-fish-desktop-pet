using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
#if !COMPANION_SAFE
using BigBlueFish.Control;
using BigBlueFish.Agent;
using BigBlueFish.Deployment;
#endif

namespace BigBlueFish.Windows;

public partial class MainWindow
{
    private bool externalBubble { get; set; }
#if COMPANION_SAFE
    private bool AgentDailyActive => false;
    private void TickAgent(DateTime now) { }
    private void UpdateAgentPowerPolicy() { }
    private bool DispatchAgentDaily() => false;
    private bool McpInputAvailable => false;
    private bool PuppetActive => false;
    private bool HasScheduledMcpSpeech => false;
    private void InitializeMcp() { preferences.McpEnabled = false; preferences.PuppetMode = false; preferences.McpWakeEnabled = false; }
    private void StopMcp() { }
    private bool PlayQueuedMcpAction() => false;
    private void PublishMcpInteraction(string kind, object detail) { DiagnosticLog.Write(DiagnosticEvent.Interaction, kind: kind); }
    private bool ConsumeMcpSpeech() => false;
    private Action? AddMcpSettings(StackPanel panel, Window owner) => null;
    private bool TryOpenMcpInput() => false;
#else
    private ControlServer? mcpServer;
    private AgentCoordinator? agent;
    private readonly string agentPipe = ControlTools.PipeName + "." + Guid.NewGuid().ToString("N");
    private readonly Queue<string> mcpActions = new();
    private string? mcpNextSpeech;
    private bool mcpConsentOpen;
    private Window? mcpConsentWindow;
    private Window? mcpInput;
    private bool McpInputAvailable => preferences.AgentEnabled && !preferences.AiPausedOnBattery;
    private bool PuppetActive => preferences.AgentEnabled && preferences.PuppetMode;
    private bool HasScheduledMcpSpeech => mcpNextSpeech != null;
    private bool AgentDailyActive => preferences.AgentEnabled && preferences.AgentDailySpeech;
    private async Task<AgentSpeechBrief> BuildAgentSpeechBrief(string kind, bool allowImages, CancellationToken token)
    {
        bool publicInfo = preferences.PublicInfo;
        var material = await brain.AgentSpeechBrief(kind == "weather_request", publicInfo, token);
        if (!material.ObserveScreen) return new(material.Text);
        if (!preferences.ForegroundEnabled) return new(material.Text + "\n本轮未启用读取前台内容，按已有情境自然关心用户。");
        var handle = CompanionNative.ResolveSpeechForeground(CompanionNative.GetForegroundWindow(), lastExternalForeground);
        if (!allowImages)
        {
#if COMPANION_OCR
            DiagnosticLog.Write(DiagnosticEvent.ScreenReadStarted, kind: "ocr");
            try
            {
                var ocr = await CompanionOcr.ReadAsync(handle, token);
                token.ThrowIfCancellationRequested();
                DiagnosticLog.Write(DiagnosticEvent.ScreenReadCompleted, kind: "ocr", count: ocr.WordCount,
                    elapsedMs: ocr.CaptureMilliseconds + ocr.RecognizeMilliseconds);
                return new(CompanionBrain.CompleteAgentScreenBrief(material, ocr.Context, true)
                    + "\n当前 Agent 未启用图片输入，已改用本地文字识别提供前台内容。", null, "ocr");
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                DiagnosticLog.Write(DiagnosticEvent.ScreenReadFallback, kind: "ocr", error: error);
                return new(material.Text + "\n本轮未取得可用读屏内容，按已有情境自然关心用户。");
            }
#else
            try
            {
                var context = await Task.Run(() => CompanionNative.ForegroundContext(handle), token);
                token.ThrowIfCancellationRequested();
                return new(CompanionBrain.CompleteAgentScreenBrief(material, context, false)
                    + "\n当前 Agent 未启用图片输入，已改用前台窗口文字线索提供当前情境。");
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                DiagnosticLog.Write(DiagnosticEvent.ScreenReadFallback, kind: "text", error: error);
                return new(material.Text + "\n本轮未取得可用读屏内容，按已有情境自然关心用户。");
            }
#endif
        }
        var captured = await Task.Run(() => CompanionCaptureFallback.ReadAsync(
            () => Task.FromResult(CompanionScreenCapture.Capture(handle, 2560, true)),
            () => Task.FromResult(CompanionScreenCapture.CaptureScreen(2560)), token), token);
        var image = captured.Image;
        token.ThrowIfCancellationRequested();
        return image == null ? new(material.Text + "\n本轮未取得有效前台截图，按已有情境自然关心用户。")
            : new(material.Text + "\n" + (captured.FullScreen ? CompanionCaptureFallback.ScreenIdentity : "本轮附图是按桌宠前台规则取得的当前界面，用于理解用户眼前的活动。"), AgentPromptImage.FromDataUrl(image.DataUrl), "image");
    }

    private void ConfigureAgent()
    {
        UpdateAgentPowerPolicy();
        agent?.Configure(preferences.AgentHarnessId, new(preferences.AgentEnabled, preferences.PuppetMode, preferences.AgentDailySpeech),
            preferences.CustomPersona ? null : BuiltInDialogue.Voice, preferences.CustomPersona ? preferences.CustomConversation : null,
            preferences.ContextLimit, preferences.SelfName + "\n" + preferences.UserAddress + (preferences.CustomPersona ? "\n" + CompanionDialogue.Card() : ""));
        if (!AgentDailyActive) nextWarmup = DateTime.MinValue;
    }
    private bool agentLoading;
    private bool agentPowerPaused;
    private void UpdateAgentPowerPolicy()
    {
        bool paused = preferences.AiPausedOnBattery;
        if (paused && !agentPowerPaused) { mcpActions.Clear(); mcpNextSpeech = null; mcpInput?.Hide(); }
        agentPowerPaused = paused;
        agent?.SetPowerPaused(paused);
    }
    private void TickAgent(DateTime now)
    {
        UpdateAgentPowerPolicy();
        agent?.Tick(new DateTimeOffset(now), !sleeping && !hiddenByUser && !fullscreenHidden && !dragging && !exitAnimation && !companionClosed);
        bool loading = agent?.AwaitingSpeech == true && !hiddenByUser && !fullscreenHidden;
        if (loading != agentLoading || loading && loadingIndicator.Visibility != Visibility.Visible)
        {
            agentLoading = loading;
            if (loading) BeginModelSpeech(); else if (!speechRequestPending && !weatherRequestPending) EndModelSpeech();
        }
    }
    private bool DispatchAgentDaily()
    {
        if (!AgentDailyActive) return false;
        if (preferences.AiPausedOnBattery) return true;
        nextSpeech = DateTime.UtcNow.Add(preferences.NextSpeechDelay(companionRandom));
        agent?.DailyCare(); return true;
    }
    private void InitializeMcp()
    {
        if (!preferences.AgentEnabled) return;
        mcpServer ??= new ControlServer(ExecuteMcp, agentPipe);
        if (agent == null)
        {
            var coordinator = new AgentCoordinator(Path.Combine(Environment.CurrentDirectory, "agent"),
                Path.Combine(AppContext.BaseDirectory, "BigBlueFish.Mcp.exe"), agentPipe, RequestAgentPermission,
                App.Args.Contains("--test-mode") ? Path.Combine(Environment.CurrentDirectory, "agent-test-workspace") : null);
            agent = coordinator;
            coordinator.CarePaused = () => sleeping;
            coordinator.PersonaRenderer = preferences.RenderAgentCard;
            coordinator.Notice += notice => Dispatcher.BeginInvoke(() => {
                if (agent == coordinator && coordinator.CanDisplayNotice(notice) && !companionClosed && !exitAnimation)
                    ShowMcpSpeech(preferences.Render(notice.Text), false);
            });
        }
        if (!HarnessCatalog.All.Any(x => x.Id == preferences.AgentHarnessId)) preferences.AgentHarnessId = "codex";
        agent.LocalSpeechRequested = token => Dispatcher.InvokeAsync(() => RequestAgentLocalSpeech(token)).Task.Unwrap();
        agent.SpeechBrief = (kind, allowImages, token) => Dispatcher.InvokeAsync(() => BuildAgentSpeechBrief(kind, allowImages, token)).Task.Unwrap();
        ConfigureAgent();
        if (AgentDailyActive) brain.Stop();
    }
    private void StopMcp()
    {
        mcpConsentWindow?.Close(); mcpInput?.Close();
        agent?.Dispose(); agent = null;
        mcpServer?.Dispose(); mcpServer = null;
        mcpActions.Clear(); mcpNextSpeech = null;
    }
    private void SetPuppetMode(bool enabled)
    {
        if (preferences.PuppetMode == enabled) return;
        preferences.PuppetMode = enabled;
        InvalidateSpeechRequests(AgentDailyActive); EndGreetingNotice();
        if (!externalBubble) { speech.Cancel(); bubble.Visibility = Visibility.Collapsed; }
        CancelMovement(); ConfigureAgent(); RefreshMcpMenuAvailability();
        if (enabled && companionReady) PlayAnimation(animationPolicy.Find("待机呼吸休闲"), "PuppetIdle");
        if (!enabled)
        {
            nextSpeech = DateTime.UtcNow.Add(preferences.NextSpeechDelay(companionRandom));
            nextAction = DateTime.UtcNow.AddSeconds(preferences.AnimationIntervalSeconds);
            nextWarmup = DateTime.MinValue; PlayIdle();
        }
    }
    private async Task RequestAgentLocalSpeech(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!preferences.AgentEnabled || AgentDailyActive) throw new InvalidOperationException("当前日常吐字由 Agent 编写；本地吐字需要关闭“把日常关心的吐字交给 Agent”。");
        if (!preferences.ModelEnabled || !brain.ModelAvailable || !brain.CanRunOnCurrentPower) throw new InvalidOperationException("本地模型未启用、尚未安装或已按供电设置暂停。");
        if (sleeping || speechRequestPending || companionClosed || exitAnimation || modelInstaller != null || hiddenByUser || fullscreenHidden) throw new InvalidOperationException("桌宠当前忙碌或隐藏，请稍后再触发本地吐字。");
        using var registration = token.Register(() => Dispatcher.BeginInvoke(() => InvalidateSpeechRequests()));
        await GenerateLocalSpeechAsync(true);
        token.ThrowIfCancellationRequested();
    }
    private void PublishMcpInteraction(string kind, object detail)
    {
        DiagnosticLog.Write(DiagnosticEvent.Interaction, kind: kind);
#if !COMPANION_MAC
        if (sleeping && kind == "user_message") ManualSleep(false);
        if (sleeping) return;
#endif
        mcpServer?.Publish(kind, detail);
        if (kind == "user_message") return; // User submission uses the bounded ACP queue and only clears accepted text.
        if (kind == "click" && preferences.AgentRespondToClick || kind == "drag_end" && preferences.AgentRespondToDrag)
            agent?.Interaction(kind, detail);
    }
    private bool PlayQueuedMcpAction()
    {
        if (mcpActions.Count == 0) return false;
        CancelMovement();
        PlayAnimation(animationPolicy.Find(mcpActions.Dequeue()), "External");
        return true;
    }
    private void RefreshMcpMenuAvailability()
    {
        if (companionContextMenu != null) foreach (int index in new[] { 1, 2 }) if (companionContextMenu.Items[index] is MenuItem item) item.IsEnabled = true;
        if (notifyIcon?.ContextMenuStrip != null) foreach (int index in new[] { 2, 3 }) notifyIcon.ContextMenuStrip.Items[index].Enabled = true;
    }
    private void ShowMcpSpeech(string text, bool agentReply = true)
    {
        if (agentReply) agent?.MarkSpoken();
        InvalidateSpeechRequests(); EndGreetingNotice();
        externalBubble = true;
        bubbleIsModelReply = false;
        bubbleUntil = DateTime.MaxValue;
        speech.Show(text, true);
        chatLog.Add(false, text);
    }
    private bool ConsumeMcpSpeech()
    {
        if (mcpNextSpeech == null) return false;
        var text = mcpNextSpeech; mcpNextSpeech = null;
        nextSpeech = DateTime.UtcNow.Add(preferences.NextSpeechDelay(companionRandom));
        ShowMcpSpeech(text);
        return true;
    }
    private async Task<object> ExecuteMcp(string name, JsonElement args, CancellationToken token)
    {
        // All mutations, scheduling and target selection run on the ordinary WPF dispatcher.
        return await Dispatcher.InvokeAsync(async () =>
        {
            token.ThrowIfCancellationRequested();
            if (!preferences.McpEnabled || companionClosed || exitAnimation) throw new InvalidOperationException("MCP 接口已关闭或桌宠正在退出。");
            UpdateAgentPowerPolicy();
            if (preferences.AiPausedOnBattery && name != "get_settings") throw new InvalidOperationException("桌宠的 AI 功能已按供电设置暂停。");
            switch (name)
            {
                case "get_settings":
                    return ControlTools.Text(new { settings = CurrentMcpSettings(), state = new {
                        visible = IsVisible, hiddenByUser, fullscreenHidden, action = currentAction, animationPhase,
                        queuedActions = mcpActions.ToArray(), queuedSpeech = mcpNextSpeech, connections = mcpServer?.Connections ?? 0, inputOpen = mcpInput?.IsVisible == true, inputAvailable = McpInputAvailable,
                        agentConnected = agent?.Connected == true, agentStatus = agent?.Status, agentSession = agent?.SessionId, nextWake = agent?.NextWake,
                        modelAvailable = brain.ModelAvailable, modelBusy = brain.Busy, modelStatus = brain.Status } });
                case "update_settings":
                    await UpdateMcpSettings(args, token); return ControlTools.Text(new { settings = CurrentMcpSettings() });
                case "request_local_speech":
                    await RequestAgentLocalSpeech(token); return ControlTools.Text(new { generated = bubbleIsModelReply && bubble.Visibility == Visibility.Visible });
                case "list_actions":
                    return ControlTools.Text(animationPolicy.Rules.Select(r => new { action = r.Id, pool = r.Pool, weight = r.Weight, duration_seconds = r.Pool == "Greeting" ? 10 / 1.5 : 10 }));
                case "capture_foreground": case "capture_screen":
                    var handle = CompanionNative.ResolveSpeechForeground(CompanionNative.GetForegroundWindow(), lastExternalForeground);
                    var identity = name == "capture_foreground" ? CompanionNative.ForegroundIdentity(handle) : "全部显示器组成的完整桌面";
                    var limit = ControlTools.ImageLimit(args, name == "capture_foreground" ? 2560 : 4096);
                    var image = await Task.Run(() => {
                        token.ThrowIfCancellationRequested();
                        return name == "capture_foreground" ? CompanionScreenCapture.Capture(handle, limit, true) : CompanionScreenCapture.CaptureScreen(limit);
                    }, token);
                    token.ThrowIfCancellationRequested();
                    if (!preferences.McpEnabled) throw new OperationCanceledException();
                    if (image == null) throw new IOException("未能截取屏幕。");
                    return ControlTools.Image(image.DataUrl, new { target = name, identity, image.Width, image.Height, capturedAt = DateTimeOffset.UtcNow });
                case "play_action": case "interrupt_action":
                    var action = ControlTools.RequiredText(args, "action", 200);
                    if (!companionReady || !animationPolicy.Rules.Any(r => r.Id == action)) throw new ArgumentException("动作不存在或播放器尚未就绪。");
                    if (name == "interrupt_action")
                    {
                        mcpActions.Clear(); CancelMovement();
                        PlayAnimation(animationPolicy.Find(action), "External");
                    }
                    else
                    {
                        if (mcpActions.Count >= 100) throw new InvalidOperationException("待播放动作队列已满。");
                        mcpActions.Enqueue(action);

                    }
                    return ControlTools.Text(new { action, started = name == "interrupt_action" || animationPhase == "External" && currentAction == action, queued = mcpActions.Count });
                case "say": case "say_next":
                    var text = ControlTools.RequiredText(args, "text");
                    if (name == "say") ShowMcpSpeech(text); else mcpNextSpeech = text;
                    return ControlTools.Text(new { displayed = name == "say", pending = name == "say_next", text });
                case "get_operation_guide": case "get_wakeups": case "schedule_wakeup": case "cancel_wakeup":
                    return ControlTools.Text(agent?.ExecuteTool(name, args) ?? throw new InvalidOperationException("Agent 尚未连接。"));
                default: throw new ArgumentException("未知 MCP 工具。");
            }
        }).Task.Unwrap();
    }
    private Dictionary<string, object?> CurrentMcpSettings()
    {
        var result = typeof(CompanionPreferences).GetProperties().Where(p => !Attribute.IsDefined(p, typeof(System.Text.Json.Serialization.JsonIgnoreAttribute))).ToDictionary(p => p.Name, p => p.GetValue(preferences));
        result["StartupEnabled"] = StartupEnabled();
        return result;
    }
    private async Task UpdateMcpSettings(JsonElement args, CancellationToken token)
    {
        if (!args.TryGetProperty("settings", out var patch) || patch.ValueKind != JsonValueKind.Object) throw new ArgumentException("settings 必须为对象。");
        var values = new Dictionary<string, object?>();
        foreach (var property in patch.EnumerateObject())
        {
            if (!ControlTools.SettingNames.Contains(property.Name)) throw new ArgumentException(property.Name == "McpEnabled" ? "MCP 接口只能由用户在设置中开启或关闭。" : "未知设置：" + property.Name);
            if (property.Name == "StartupEnabled") { values[property.Name] = property.Value.GetBoolean(); continue; }
            var field = typeof(CompanionPreferences).GetProperty(property.Name)!;
            values[property.Name] = JsonSerializer.Deserialize(property.Value.GetRawText(), field.PropertyType);
        }
        // Validate the entire patch before applying any part of it.
        foreach (var item in values)
        {
            bool Range(double low, double high) => item.Value is IConvertible c && double.IsFinite(c.ToDouble(null)) && c.ToDouble(null) >= low && c.ToDouble(null) <= high;
            bool valid = item.Key switch {
                "Scale" or "BubbleScale" => Range(.5, 2),
                "AnimationIntervalSeconds" => Range(30, 300),
                "BreakfastHour" or "LunchHour" or "DinnerHour" => Range(0, 23),
                "BubbleDurationIndex" => Range(0, 7),
                "SpeechMinMinutes" => item.Value is int minutes && CompanionPreferences.SpeechRanges.Any(r => r.Min == minutes),
                "WeatherRegionCode" => item.Value is string region && CompanionRegions.District(region).Code == region,
                "LastBrushDate" => item.Value == null || item.Value is string date && DateTime.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _),
                "Left" or "Top" => item.Value == null || Range(-1000000, 1000000),
                _ => item.Value is bool };
            if (!valid) throw new ArgumentException("设置值无效：" + item.Key);
        }
        if (values.TryGetValue("PuppetMode", out var puppet) && puppet is true && !preferences.PuppetMode
            && !await ConfirmMcp(companionSettings, ControlTools.BehaviorControlTitle, preferences.Render(ControlTools.PuppetWarning), token)) throw new OperationCanceledException("用户取消让 Agent 安排日常关心与动作。");
        token.ThrowIfCancellationRequested();
        if (!preferences.McpEnabled) throw new OperationCanceledException();
        bool oldGpu = preferences.GpuEnabled, oldModel = preferences.ModelEnabled;
        string oldRegion = preferences.WeatherRegionCode;
        foreach (var item in values)
        {
            if (item.Key == "StartupEnabled") SetCompanionStartup((bool)item.Value!);
            else if (item.Key != "PuppetMode") typeof(CompanionPreferences).GetProperty(item.Key)!.SetValue(preferences, item.Value);
        }
        if (values.TryGetValue("PuppetMode", out puppet)) SetPuppetMode((bool)puppet!);
        if (oldGpu != preferences.GpuEnabled || oldModel && !preferences.ModelEnabled) InvalidateSpeechRequests(true);
        brain.UseGpu = preferences.GpuEnabled; brain.WeatherRegionCode = preferences.WeatherRegionCode;
        if (oldRegion != preferences.WeatherRegionCode) InvalidateSpeechRequests();
        ApplyCompanionPowerPolicy(); ApplyCompanionScale(false); ApplyCompanionBubbleScale(false);
        CompanionCaptureVisibility.Refresh();
        if (values.TryGetValue("Left", out var left) && left is double x) Left = x;
        if (values.TryGetValue("Top", out var top) && top is double y) Top = y;
        ClampCompanion(); anchor = new(Left, Top);
        if (!preferences.HideOnFullscreen && fullscreenHidden) { fullscreenHidden = false; if (!hiddenByUser) Show(); }
        if (values.ContainsKey("SpeechMinMinutes")) nextSpeech = DateTime.UtcNow.Add(preferences.NextSpeechDelay(companionRandom));
        if (values.ContainsKey("AnimationIntervalSeconds")) nextAction = DateTime.UtcNow.AddSeconds(preferences.AnimationIntervalSeconds);
        if (values.ContainsKey("BubbleDurationIndex") && bubble.Visibility == Visibility.Visible) ResetBubbleDeadline();
        ConfigureAgent();
        if (!preferences.AgentEnabled) mcpInput?.Close();
        UpdateCompanionVisibility();
        SaveCompanion();
        refreshCompanionSettings?.Invoke();
    }
    private async Task<bool> ConfirmMcp(Window? owner, string title, string message, CancellationToken token = default, string accept = "了解并开启")
    {
        if (mcpConsentOpen) throw new InvalidOperationException("请先处理已打开的 MCP 提示窗口。");
        mcpConsentOpen = true;
        try
        {
            var dialog = new ModernWindow(title, title, message, 640, 460);
            if (owner?.IsVisible == true) { dialog.Owner = owner; dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
            bool accepted = false;
            var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            dialog.Closed += (_, _) => finished.TrySetResult(accepted && !token.IsCancellationRequested);
            mcpConsentWindow = dialog;
            dialog.Actions.Children.Add(ModernUI.Button(accept, () => { accepted = true; dialog.Close(); }, true));
            dialog.Actions.Children.Add(ModernUI.Button("取消", dialog.Close));
            using var registration = token.Register(() => Dispatcher.BeginInvoke(() => { accepted = false; dialog.Close(); }));
            dialog.Show();
            return await finished.Task;
        }
        finally { mcpConsentWindow = null; mcpConsentOpen = false; }
    }
    private bool TryOpenMcpInput()
    {
        if (!McpInputAvailable || exitAnimation || companionClosed) return false;
        if (mcpInput != null) { mcpInput.Show(); mcpInput.Activate(); return true; }
        string hint = preferences.Render("通过鱼鱼和已连接的Agent说话");
        var blue = new SolidColorBrush(global::BigBlueFish.Windows.CompanionBubble.HairBlue);
        var text = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = 4000,
            Height = 56, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top,
            FontSize = 14, Foreground = blue, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0, 2, 22, 0) };
        System.Windows.Automation.AutomationProperties.SetName(text, hint);
        var placeholder = new TextBlock { Text = hint, Foreground = Brushes.Gray, FontSize = 14,
            Margin = new Thickness(2, 4, 22, 0), IsHitTestVisible = false, TextWrapping = TextWrapping.Wrap };
        var editor = new Grid(); editor.Children.Add(text); editor.Children.Add(placeholder);
        var status = new TextBlock { Text = "Ctrl+Enter 发送", Foreground = Brushes.SlateGray, FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0) };
        // Scrolling up over the input box reveals the chat log above it; scrolling down past its end hides it again.
        var history = new StackPanel { Margin = new Thickness(2, 0, 6, 0) };
        // Owner lines get light blue bubbles; black text is 14.8:1 on this blue, white only 1.4:1.
        var ownerBubble = new SolidColorBrush(Color.FromRgb(0xBF, 0xDB, 0xFE));
        var historyView = new ScrollViewer { Content = history, Height = 220, Margin = new Thickness(0, 0, 0, 8),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
        var content = new StackPanel(); content.Children.Add(historyView); content.Children.Add(editor);
        var frame = new Border { Background = new SolidColorBrush(Color.FromRgb(255, 251, 244)), BorderBrush = blue,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(12), Child = content };
        var window = new Window { Title = "蓝色大肥鱼 · 输入", Width = 354, Height = 120, WindowStyle = WindowStyle.None,
            AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, ShowActivated = false, Topmost = true, Owner = this, Content = frame, FontFamily = new FontFamily("Microsoft YaHei UI") };
        CompanionCaptureVisibility.Track(window, () => preferences.HideFromCapture);
        using (var theme = typeof(ModernWindow).Assembly.GetManifestResourceStream("BigBlueFish.ModernTheme.xaml")!)
        {
            var resources = (ResourceDictionary)System.Windows.Markup.XamlReader.Load(theme);
            window.Resources[typeof(Button)] = resources[typeof(Button)];
        }
        var close = new Button { Content = "×", Width = 20, Height = 20, Padding = new Thickness(0), FontSize = 16,
            MinHeight = 0, Margin = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Foreground = blue, Background = Brushes.Transparent, BorderThickness = new Thickness(0), ToolTip = "收起输入框" };
        close.Click += (_, _) => window.Close(); editor.Children.Add(close);
        void Send()
        {
            if (!McpInputAvailable || string.IsNullOrWhiteSpace(text.Text)) return;
            if (agent?.Connected != true || !agent.SendUser(text.Text)) { status.Text = preferences.Render(agent?.Detail ?? "Agent 尚未连接"); return; }
            PublishMcpInteraction("user_message", new { text = text.Text });
            chatLog.Add(true, text.Text);
            text.Clear(); status.Text = "已发送给 Agent"; text.Focus();
        }
        var send = ModernUI.Button("发送", Send, true); send.MinWidth = 58; send.MinHeight = 0; send.Margin = new Thickness(0); send.Padding = new Thickness(12, 5, 12, 5); send.FontSize = 12;
        var actions = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        actions.ColumnDefinitions.Add(new ColumnDefinition()); actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actions.Children.Add(status); actions.Children.Add(send); Grid.SetColumn(send, 1); content.Children.Add(actions);
        text.TextChanged += (_, _) => { placeholder.Visibility = text.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; send.IsEnabled = agent?.Connected == true && !string.IsNullOrWhiteSpace(text.Text); };
        window.PreviewKeyDown += (_, e) => {
            if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; window.Close(); }
            else if (e.Key == System.Windows.Input.Key.Enter && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control) { e.Handled = true; Send(); }
        };
        bool positioning = false;
        void Follow()
        {
            if (positioning || mcpInput != window) return;
            positioning = true;
            try {
                if (!IsVisible) { window.Hide(); return; }
                var area = CompanionEdgeLayout.WorkArea(this); var body = CompanionEdgeLayout.PetBounds(this);
                window.Width = Math.Min(354, Math.Max(160, area.Width - 16));
                double x = Left + body.Left - window.Width - 8;
                if (x < area.Left + 8) x = Left + body.Right + 8;
                double y = Top + body.Bottom - window.Height;
                window.Left = Math.Clamp(x, area.Left + 8, Math.Max(area.Left + 8, area.Right - window.Width - 8));
                window.Top = Math.Clamp(y, area.Top + 8, Math.Max(area.Top + 8, area.Bottom - window.Height - 8));
                if (!window.IsVisible) window.Show();
            } finally { positioning = false; }
        }
        (int, bool)? historyShown = null;
        void FillHistory()
        {
            if (historyShown == (chatLog.Version, preferences.ChatLogShowAll)) return;
            historyShown = (chatLog.Version, preferences.ChatLogShowAll);
            history.Children.Clear();
            foreach (var (user, line) in chatLog.Lines(preferences.ChatLogShowAll))
            {
                var block = new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = user ? Brushes.Black : blue, Margin = new Thickness(0, 4, 0, 4) };
                history.Children.Add(!user ? block : new Border { Child = block, Background = ownerBubble, CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(40, 4, 0, 4), HorizontalAlignment = HorizontalAlignment.Right });
            }
            if (history.Children.Count == 0) history.Children.Add(new TextBlock { Text = "还没有聊天记录", FontSize = 13, Foreground = Brushes.Gray });
            historyView.ScrollToEnd();
        }
        void ShowHistory(bool show)
        {
            if ((historyView.Visibility == Visibility.Visible) == show) return;
            historyView.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            window.Height += (show ? 1 : -1) * (historyView.Height + historyView.Margin.Bottom);
            if (show) { historyShown = null; FillHistory(); }
            Follow();
        }
        window.PreviewMouseWheel += (_, e) => { if (e.Delta > 0 && historyView.Visibility != Visibility.Visible) { e.Handled = true; ShowHistory(true); } };
        historyView.PreviewMouseWheel += (_, e) => { if (e.Delta < 0 && historyView.VerticalOffset >= historyView.ScrollableHeight) { e.Handled = true; ShowHistory(false); } };
        EventHandler moved = (_, _) => Follow();
        SizeChangedEventHandler resized = (_, _) => Follow();
        DependencyPropertyChangedEventHandler visibility = (_, _) => Follow();
        DpiChangedEventHandler dpiChanged = (_, _) => Follow();
        LocationChanged += moved; SizeChanged += resized; IsVisibleChanged += visibility; DpiChanged += dpiChanged;
        var clock = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        clock.Tick += (_, _) => {
            if (!preferences.McpEnabled || !preferences.McpChatEnabled) { window.Close(); return; }
            Follow();
            if (historyView.Visibility == Visibility.Visible) FillHistory();
            send.IsEnabled = agent?.Connected == true && !string.IsNullOrWhiteSpace(text.Text);
            if (agent?.Connected != true) status.Text = preferences.Render(agent?.Status ?? "Agent 尚未连接");
            else if (status.Text != "已发送给 Agent") status.Text = agent.Busy ? "Agent 正在处理…" : "Ctrl+Enter 发送";
        };
        clock.Start(); mcpInput = window;
        window.Closed += (_, _) => { clock.Stop(); LocationChanged -= moved; SizeChanged -= resized; IsVisibleChanged -= visibility; DpiChanged -= dpiChanged; mcpInput = null; };
        window.Loaded += (_, _) => { text.Focus(); send.IsEnabled = false; };
        Follow(); window.Activate(); return true;
    }
#endif
}
