using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;
#if !COMPANION_SAFE
using BigBlueFish.Control;
#endif

namespace BigBlueFish.Windows;

internal sealed partial class LinuxPetWindow
{
    bool consentOpen;
    Window? consentWindow;
    Action? refreshLinuxSettings;
    Action? disposeLogConsole;
    static string AutostartFile => OperatingSystem.IsMacOS() ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library/LaunchAgents/io.github.bai-cute.bigbluefish.plist")
        : Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "autostart/bigbluefish.desktop");
    bool StartupEnabled => File.Exists(AutostartFile);
    void SetStartup(bool on)
    {
        if (!on) { File.Delete(AutostartFile); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(AutostartFile)!);
        if (OperatingSystem.IsMacOS()) File.WriteAllText(AutostartFile, "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n<plist version=\"1.0\"><dict><key>Label</key><string>io.github.bai-cute.bigbluefish</string><key>ProgramArguments</key><array><string>"
            + System.Security.SecurityElement.Escape(Path.Combine(AppContext.BaseDirectory, "BigBlueFish.Mac")) + "</string></array><key>RunAtLoad</key><true/><key>ProcessType</key><string>Interactive</string></dict></plist>\n");
        else File.WriteAllText(AutostartFile, "[Desktop Entry]\nType=Application\nName=蓝色大肥鱼\nExec=\"" + Path.Combine(AppContext.BaseDirectory, "BigBlueFish.Linux").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"\nTerminal=false\n");
    }
    void ApplySettings(PixelPoint? requestedPosition = null)
    {
        speechVersion++; brain.Stop(); brain.UseGpu = Preferences.GpuEnabled; brain.StopOnBattery = Preferences.StopModelOnBattery; brain.WeatherRegionCode = Preferences.WeatherRegionCode;
        ConfigureAgent();
        Rescale(); var appliedPosition = Clamp(requestedPosition); nextSpeech = DateTime.UtcNow.Add(Preferences.NextSpeechDelay(random)); nextEvent = DateTime.UtcNow.AddSeconds(Preferences.AnimationIntervalSeconds); nextWarmup = DateTime.MinValue;
        if (!Preferences.HideOnFullscreen && fullscreenHidden) { fullscreenHidden = false; if (!hidden) Show(); }
        if (bubbleWindow.IsVisible) ResetDwell();
        Preferences.Left = appliedPosition.X; Preferences.Top = appliedPosition.Y; Preferences.Save(); DiagnosticLog.ObserveSettings(Preferences);
    }
    static Button ActionButton(string label, Action action)
    {
        var button = new Button { Content = label, Padding = new Thickness(18, 9), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 4, 10, 4), Background = Brushes.White, Foreground = Hair, BorderBrush = new SolidColorBrush(Color.FromRgb(222,226,237)), BorderThickness = new Thickness(1) };
        button.Click += (_, _) => action(); return button;
    }
    static TextBlock Paragraph(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12), Foreground = Brushes.SlateGray };
    static Window Dialog(string title, Avalonia.Controls.Control content, double width = 630, double height = 460) => new() {
        Title = title, Width = width, Height = height, MinWidth = 480, MinHeight = 360,
        FontFamily = new FontFamily("Noto Sans CJK SC"), FontSize = 14,
        WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = new SolidColorBrush(Color.FromRgb(247, 248, 251)),
        Content = new Border { Padding = new Thickness(28), Child = content } };
    async Task<bool> Confirm(string title, string message, string accept = "确定", CancellationToken token = default, string reject = "取消")
    {
        if (consentOpen) throw new InvalidOperationException("请先处理已打开的提示窗口。");
        consentOpen = true; bool accepted = false;
        try {
            var panel = new StackPanel { Spacing = 15 };
            panel.Children.Add(new TextBlock { Text = title, FontSize = 23, FontWeight = FontWeight.SemiBold }); panel.Children.Add(Paragraph(message));
            var dialog = Dialog(title, panel); var buttons = new WrapPanel();
            buttons.Children.Add(ActionButton(accept, () => { accepted = true; dialog.Close(); })); buttons.Children.Add(ActionButton(reject, dialog.Close)); panel.Children.Add(buttons);
            using var registration = token.Register(() => Dispatcher.UIThread.Post(() => { accepted = false; dialog.Close(); }));
            var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            dialog.Closed += (_, _) => finished.TrySetResult(accepted && !token.IsCancellationRequested);
            consentWindow = dialog;
            if (settings?.IsVisible == true) dialog.Show(settings); else dialog.Show();
            return await finished.Task;
        } finally { consentWindow = null; consentOpen = false; }
    }
    void OpenSettings()
    {
        if (settings != null) { if (settings.WindowState == WindowState.Minimized) settings.WindowState = WindowState.Normal; settings.Activate(); return; }
        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("180,*") };
        var navigation = new StackPanel { Spacing = 10, Margin = new Thickness(0, 0, 20, 0) };
        var body = new StackPanel { Spacing = 8 }; var scroll = new ScrollViewer { Content = body }; Grid.SetColumn(scroll, 1); root.Children.Add(navigation); root.Children.Add(scroll);
        settings = Dialog("蓝色大肥鱼 · 设置", root, 880, 700); settings.MinWidth = 780; settings.MinHeight = 600;
        settings.Closed += (_, _) => { disposeLogConsole?.Invoke(); disposeLogConsole = null; settings = null; refreshLinuxSettings = null; DiagnosticLog.Write(DiagnosticEvent.SettingsClosed); Save(); nextEvent = DateTime.UtcNow.AddSeconds(Preferences.AnimationIntervalSeconds); };
        Action selectedPage = General;
        void Navigate(Action page) { selectedPage = page; page(); }
        void Title(string text) { disposeLogConsole?.Invoke(); disposeLogConsole = null; body.Children.Clear(); body.Children.Add(new TextBlock { Text = text, FontSize = 25, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 16) }); }
        void Toggle(string text, bool value, Action<bool> set) { var box = new CheckBox { Content = text, IsChecked = value, Margin = new Thickness(0, 4) }; box.IsCheckedChanged += (_, _) => { set(box.IsChecked == true); Save(); }; body.Children.Add(box); }
        void Slider(string text, double value, double low, double high, Action<double> set, double tick = 1) {
            var label = new TextBlock { Text = text + "：" + value.ToString("0.##"), Margin = new Thickness(0, 12, 0, 0) };
            var slider = new Avalonia.Controls.Slider { Minimum = low, Maximum = high, Value = value, TickFrequency = tick, IsSnapToTickEnabled = true };
            slider.ValueChanged += (_, _) => { label.Text = text + "：" + slider.Value.ToString("0.##"); set(slider.Value); Save(); }; body.Children.Add(label); body.Children.Add(slider);
        }
        ComboBox Select(string label, string[] choices, int selected, Action<int> set) {
            body.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 10, 0, 4) }); var combo = new ComboBox { ItemsSource = choices, SelectedIndex = selected, HorizontalAlignment = HorizontalAlignment.Stretch };
            combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) { set(combo.SelectedIndex); Save(); } }; body.Children.Add(combo); return combo;
        }
#if !COMPANION_MAC
            void Switch(string label, string hint, bool value, Action<bool> apply)
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
                var toggle = new ToggleSwitch { IsChecked = value, OnContent = "", OffContent = "" };
                toggle.IsCheckedChanged += (_, _) => { apply(toggle.IsChecked == true); Save(); };
                Grid.SetColumn(toggle, 1);
                row.Children.Add(toggle);
                body.Children.Add(row);
                body.Children.Add(Paragraph(hint));
            }
#endif
        void General() {
#if COMPANION_MAC
            Title("桌宠与显示");
#else
            Title("陪伴与外观");
            var outfitButtons = new RadioButton[2];
            var choices = new Grid();
            choices.ColumnDefinitions.Add(new ColumnDefinition());
            choices.ColumnDefinitions.Add(new ColumnDefinition());
            body.Children.Add(choices);
            foreach (bool winter in new[] { false, true })
            {
                var radio = new RadioButton { Content = winter ? "冬装" : "常服", GroupName = "Outfit",
                    IsChecked = Preferences.WinterOutfit == winter, Foreground = Brushes.MidnightBlue, Margin = new Thickness(4) };
                var panel = new StackPanel();
                panel.Children.Add(radio);
                outfitButtons[winter ? 1 : 0] = radio;
                var path = System.IO.Path.Combine(AppContext.BaseDirectory, "assets/fish", winter ? "winter.png" : "regular.png");
                var icon = new Avalonia.Media.Imaging.Bitmap(path);
                panel.Children.Add(new Image { Source = icon, Height = 156, Stretch = Stretch.Uniform });
                var card = new Border { Child = panel, Background = Brushes.White, CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(10), Margin = new Thickness(4, 0, 4, 12), BorderThickness = new Thickness(2) };
                void Paint() => card.BorderBrush = radio.IsChecked == true ? Brushes.RoyalBlue : Brushes.LightGray;
                Paint();
                radio.IsCheckedChanged += (_, _) =>
                {
                    Paint();
                    if (radio.IsChecked != true || Preferences.WinterOutfit == winter) return;
                    Preferences.WinterOutfit = winter;
                Save();
                ChangeOutfit();
                };
                card.Tapped += (_, _) => radio.IsChecked = true;
                Grid.SetColumn(card, winter ? 1 : 0);
                choices.Children.Add(card);
            }
        void SetWinter(bool enabled)
        {
            Preferences.AutoWinter = enabled;
            Preferences.AppliedSeason = 0;
            bool before = Preferences.WinterOutfit;
            if (Preferences.ApplySeason(DateTime.Now) && before != Preferences.WinterOutfit)
            {
                outfitButtons[Preferences.WinterOutfit ? 1 : 0].IsChecked = true;
                ChangeOutfit();
            }
        }
        void ResetSleep()
        {
            Preferences.SleepOverride = null;
            UpdateRoutine();
            Save();
        }
        Switch("冬季自动换装", "12 月 1 日换上冬装，3 月 1 日换回常服。手动选择会保留到下次换季。", Preferences.AutoWinter, SetWinter);
        var times = new StackPanel { IsVisible = Preferences.SleepSchedule };
        Switch("按时睡觉和起床", "可跨午夜。两个时间相同时不自动入睡。右键可提前叫醒鱼鱼。", Preferences.SleepSchedule,
            enabled => { Preferences.SleepSchedule = times.IsVisible = enabled; ResetSleep(); });
        body.Children.Add(times);
        void Clock(string label, int minute, Action<int> set)
        {
            times.Children.Add(new TextBlock { Text = label });
            var combo = new ComboBox { ItemsSource = Enumerable.Range(0,96).Select(i => $"{i/4:00}:{i%4*15:00}").ToArray(), SelectedIndex = minute/15, Width = 160 };
            combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) { set(combo.SelectedIndex * 15); ResetSleep(); } };
            times.Children.Add(combo);
        }
        Clock("睡觉时间", Preferences.BedMinute, v => Preferences.BedMinute = v);
        Clock("起床时间", Preferences.WakeMinute, v => Preferences.WakeMinute = v);
#endif
                Slider("桌宠大小（%）", Preferences.Scale * 100, 50, 200, value => { Preferences.Scale = value / 100; Rescale(); Clamp(); }, 5);
            Slider("文字气泡大小（%）", Preferences.BubbleScale * 100, 50, 200, value => { Preferences.BubbleScale = value / 100; MoveBubble(); }, 5);
            Toggle("开机启动", StartupEnabled, SetStartup); Toggle("全屏时自动隐藏桌宠", Preferences.HideOnFullscreen, value => { Preferences.HideOnFullscreen = value; ApplySettings(); });
            Select("气泡驻留时间", CompanionPreferences.BubbleDurationLabels, Preferences.BubbleDurationIndex, value => { Preferences.BubbleDurationIndex = value; ResetDwell(); });
        }
        void Model() {
            Title("模型与供电"); Toggle("启用本地大模型", Preferences.ModelEnabled, value => { Preferences.ModelEnabled = value; ApplySettings(); });
#if COMPANION_MAC
            Toggle("使用 GPU 加速", Preferences.GpuEnabled, value => { Preferences.GpuEnabled = value; ApplySettings(); });
#endif
            var deviceStatus = Paragraph(""); body.Children.Add(deviceStatus);
            var deviceClock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            void UpdateDevice() => deviceStatus.Text = "推理设备：" + brain.ExecutionDevice;
            deviceClock.Tick += (_, _) => UpdateDevice();
            deviceStatus.AttachedToVisualTree += (_, _) => { UpdateDevice(); deviceClock.Start(); };
            deviceStatus.DetachedFromVisualTree += (_, _) => deviceClock.Stop();
            Toggle(Preferences.Render(CompanionPreferences.BatteryPauseLabel), Preferences.StopModelOnBattery, value => { Preferences.StopModelOnBattery = value; ApplySettings(); });
        }
        void Speech() {
            Title("说话与天气");
            var custom = new ToggleSwitch { IsChecked = Preferences.CustomPersona, OnContent = "使用自定义人设卡", OffContent = "使用自定义人设卡" };
            custom.IsCheckedChanged += (_, _) => { Preferences.CustomPersona = custom.IsChecked == true; ApplySettings(); Save(); };
            body.Children.Add(custom);
            body.Children.Add(Paragraph("关闭时使用鱼鱼的内置人设。可在这里查看并启用旧卡。开启后，内置模型和 Agent 共用自定义人设卡。两种人设的 Agent 对话相互独立，工作区不变。"));
            void NameBox(string label, string value, Action<string> set) {
                body.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 4, 0, 4) });
                var box = new TextBox { Text = value, MaxLength = 8, Width = 180, HorizontalAlignment = HorizontalAlignment.Left };
                box.LostFocus += (_, _) => ApplySettings();
                box.TextChanged += (_, _) => { set(box.Text ?? ""); Save(); }; body.Children.Add(box);
            }
            NameBox("自称", Preferences.SelfName, v => Preferences.SelfName = CompanionPreferences.NormalizeName(v, CompanionPreferences.DefaultSelfName));
            NameBox("称呼", Preferences.UserAddress, v => Preferences.UserAddress = CompanionPreferences.NormalizeName(v, CompanionPreferences.DefaultUserAddress));
            body.Children.Add(Paragraph("人设卡、问候和告别里的 {{自称}}、{{称呼}} 会换成这两个名字；留空恢复“鱼鱼”“主人”。"));
            body.Children.Add(ActionButton("编辑人设卡", () => {
#if !COMPANION_SAFE
                agent?.Skills.Install(); // adopts an older per-Agent card before showing the shared one
#endif
                string path = CompanionDialogue.CardPath;
                var editor = new TextBox { Text = File.Exists(path) ? File.ReadAllText(path) : CompanionDialogue.DefaultCard, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 254 };
                var content = new StackPanel { Spacing = 15 }; content.Children.Add(Paragraph("本地模型和 Agent 共用这张人设卡：只写身份、性格和语气演示，说话规则由桌宠补上。名字写作 {{自称}}、{{称呼}}。本地模型建议不超过 1000 字，越长回复越慢；关闭开关会保留已编辑的卡。")); content.Children.Add(editor);
                var restart = new CheckBox { Content = "保存后开始新的自定义人设对话" };
#if !COMPANION_SAFE
                content.Children.Add(restart);
#endif
                content.Children.Add(ActionButton("恢复默认卡", () => editor.Text = CompanionDialogue.DefaultCard));

                var window = Dialog("人设卡", content, 700, 560);
                var error = Paragraph("");
                content.Children.Add(ActionButton("保存", () => {
                    try
                    {
                        CompanionDialogue.SaveCard(editor.Text ?? "");
                        if (restart.IsChecked == true) Preferences.CustomConversation = System.Guid.NewGuid().ToString("N");
                        Save();
                        if (Preferences.CustomPersona) ApplySettings();
                        window.Close();
                    }
                    // The card may be locked by an Agent or antivirus; keep the dialog open so the edit is not lost.
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error.Text = "保存失败：" + e.Message; }
                })); content.Children.Add(error); window.Show(settings!);
            }));
            Toggle("联网获取天气和科技新闻", Preferences.PublicInfo, value => Preferences.PublicInfo = value);
            Toggle("感知当前前台应用", Preferences.ForegroundEnabled, value => Preferences.ForegroundEnabled = value);
#if !COMPANION_SAFE
            body.Children.Add(Paragraph("本地吐字在本机读取屏幕；由 Agent 编写日常关心时，会向它提供前台截图。"));
#endif
            body.Children.Add(ActionButton(brain.ModelAvailable ? "管理本地模型" : "安装模型", async () => await InstallModel()));
            var frequency = Select("自动说话间隔", CompanionPreferences.SpeechRanges.Select(r => $"{r.Min}–{r.Max} 分钟").ToArray(), Preferences.SpeechRangeIndex, value => { Preferences.SpeechMinMinutes = CompanionPreferences.SpeechRanges[value].Min; nextSpeech = DateTime.UtcNow.Add(Preferences.NextSpeechDelay(random)); });
            frequency.IsEnabled = !Puppet;
            body.Children.Add(Paragraph(Preferences.Render(Puppet ? "日常关心的触发时机已交给 Agent，此时说话间隔不可调节。关闭接管触发后恢复使用此设置。" : AgentDailyActive ? "鱼鱼按此间隔触发日常关心，由 Agent 编写吐字。" : "鱼鱼按此间隔触发日常关心，由本地模型编写吐字。")));
            body.Children.Add(new TextBlock { Text = "天气地区", Margin = new Thickness(0,12,0,4) });
            var regions = new StackPanel { Spacing = 8 }; body.Children.Add(regions);
            var country = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = CompanionRegions.Countries.Select(c => c.Name).ToArray() };
            regions.Children.Add(country);
            var levels = Enumerable.Range(0, 3).Select(_ => new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch }).ToArray();
            foreach (var level in levels) regions.Children.Add(level);
            var options = new CompanionRegion[levels.Length][];
            var selected = CompanionRegions.District(Preferences.WeatherRegionCode); var current = CompanionRegions.Country(selected); bool changing = true;
            void Fill(int from, string parentCode, CompanionRegion[] keep) {
                for (int i = from; i < levels.Length; i++) {
                    levels[i].IsVisible = i <= current.LeafLevel;
                    options[i] = i <= current.LeafLevel ? CompanionRegions.Children(parentCode) : [];
                    levels[i].ItemsSource = options[i].Select(r => r.Name).ToArray();
                    levels[i].SelectedIndex = options[i].Length == 0 ? -1 : Math.Max(0, Array.FindIndex(options[i], r => i < keep.Length && r.Code == keep[i].Code));
                    if (levels[i].SelectedIndex >= 0) parentCode = options[i][levels[i].SelectedIndex].Code;
                }
            }
            country.SelectedIndex = Array.IndexOf(CompanionRegions.Countries, current); Fill(0, current.Root, CompanionRegions.Chain(selected)); changing = false;
            void RegionChanged() { var leaf = levels[current.LeafLevel]; if (leaf.SelectedIndex >= 0 && leaf.SelectedIndex < options[current.LeafLevel].Length) { Preferences.WeatherRegionCode = options[current.LeafLevel][leaf.SelectedIndex].Code; ApplySettings(); } }
            country.SelectionChanged += (_,_) => { if (changing || country.SelectedIndex < 0 || CompanionRegions.Countries[country.SelectedIndex] == current) return; changing = true; current = CompanionRegions.Countries[country.SelectedIndex]; Fill(0, current.Root, current == CompanionRegions.China ? CompanionRegions.Chain(CompanionRegions.District(CompanionRegions.DefaultCode)) : []); changing = false; RegionChanged(); };
            for (int level = 0; level < levels.Length; level++) { var at = level; levels[at].SelectionChanged += (_,_) => { if (changing || levels[at].SelectedIndex < 0) return; changing = true; if (at < current.LeafLevel) Fill(at + 1, options[at][levels[at].SelectedIndex].Code, []); changing = false; RegionChanged(); }; }
            body.Children.Add(Paragraph("天气来自 Open-Meteo（Weather data by Open-Meteo.com）；美国地点使用华氏度和英里/小时。海外城市数据来自 GeoNames（CC BY 4.0）。"));
        }
        void Animation() {
            Title("动作与作息"); Slider("动作触发间隔（秒）", Preferences.AnimationIntervalSeconds, 30, 300, value => { Preferences.AnimationIntervalSeconds = (int)value; nextEvent = DateTime.UtcNow.AddSeconds(value); });
            foreach (var meal in new[] { ("早餐", "BreakfastHour"), ("午餐", "LunchHour"), ("晚餐", "DinnerHour") }) {
                var property = typeof(CompanionPreferences).GetProperty(meal.Item2)!;
                Slider(meal.Item1 + "时间（时）", (int)property.GetValue(Preferences)!, 0, 23, value => property.SetValue(Preferences, (int)value));
            }
        }
        void About() {
            Title("关于与更新"); body.Children.Add(Paragraph("蓝色大肥鱼 " + System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(LinuxPetWindow).Assembly)!.InformationalVersion.Split('+')[0] + (McpAvailable ? "" : " · 无MCP版")));
            Toggle("每次启动自动检查更新", Preferences.CheckUpdatesOnStartup, value => Preferences.CheckUpdatesOnStartup = value);
            body.Children.Add(ActionButton("检查更新", async () => await CheckUpdates(true)));
        }
#if COMPANION_MAC
        navigation.Children.Add(ActionButton("桌宠与显示", () => Navigate(General)));
#else
        void RestartVideo()
        {
            if (closed || phase == "Exit") return;
            if (sleeping) { PlaySpecial("熟睡", "Sleep"); return; }
            moveRule = null;
            Play(policy.Find("待机呼吸休闲"), Puppet ? "PuppetIdle" : "Idle");
        }
        void Compatibility()
        {
            Title("兼容与排障");
            Switch("使用显卡加速", "使用显卡运行内置大模型，关闭后使用 CPU。", Preferences.GpuEnabled,
                value => { Preferences.GpuEnabled = value; ApplySettings(); });
            Switch("使用软件解码视频", "如果桌宠出现灰框、花屏等画面异常，可以尝试开启。开启后使用 CPU 播放较低分辨率和帧率的动画。", Preferences.SoftwareVideo,
                value => { Preferences.SoftwareVideo = value; player.ResetHardwareFallback(); RestartVideo(); });
        }
        navigation.Children.Add(ActionButton("陪伴与外观", () => Navigate(General)));
#endif
        navigation.Children.Add(ActionButton("说话与天气", () => Navigate(Speech))); navigation.Children.Add(ActionButton("模型与供电", () => Navigate(Model))); navigation.Children.Add(ActionButton("动作与作息", () => Navigate(Animation)));
#if !COMPANION_SAFE
        void Agent() { Title("连接 Agent"); BuildAgentSettings(body); }
        navigation.Children.Add(ActionButton("连接 Agent", () => Navigate(Agent)));
#endif
#if !COMPANION_MAC
        navigation.Children.Add(ActionButton("兼容与排障", () => Navigate(Compatibility)));
#endif
        navigation.Children.Add(ActionButton("关于与更新", () => Navigate(About)));
        refreshLinuxSettings = () => { var offset = scroll.Offset; selectedPage(); scroll.Offset = offset; };
        void Logs() { Title("日志控制台"); disposeLogConsole = BuildLogConsole(body); }
        navigation.Children.Add(ActionButton("日志控制台", () => Navigate(Logs)));
        DiagnosticLog.Write(DiagnosticEvent.SettingsOpened);
        General(); settings.Show(); settings.Activate();
    }
}


