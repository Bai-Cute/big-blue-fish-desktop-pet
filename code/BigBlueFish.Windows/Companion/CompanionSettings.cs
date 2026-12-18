using Microsoft.Win32;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BigBlueFish.Deployment;

namespace BigBlueFish.Windows;
public partial class MainWindow
{
    private Action? refreshCompanionSettings;
    private Action? disposeCompanionSettingsContent;
    private void OpenCompanionSettings()
    {
        if (exitAnimation || companionClosed || exitReady) return;
        if (companionSettings != null)
        {
            ActivateCompanionSettings(companionSettings);
            return;
        }

        CancelMovement();
        var w = new Window
        {
            Title = "大肥鱼设置",
            Width = Math.Min(860, SystemParameters.WorkArea.Width - 32),
            Height = Math.Min(690, SystemParameters.WorkArea.Height - 32),
            MinWidth = Math.Min(680, SystemParameters.WorkArea.Width - 32),
            MinHeight = Math.Min(450, SystemParameters.WorkArea.Height - 32),
            ResizeMode = ResizeMode.CanResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Background = new SolidColorBrush(Color.FromRgb(246, 248, 252)),
            FontFamily = new FontFamily("Microsoft YaHei UI"),
            FontSize = 14,
            ShowInTaskbar = true,
            Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "BigBlueFish.ico"))),
            ShowActivated = true,
            Topmost = false
        };
        w.Resources.MergedDictionaries.Add(new ResourceDictionary
        { Source = new Uri("/BigBlueFish;component/Companion/CompanionSettingsStyles.xaml", UriKind.Relative) });
        companionSettings = w;
        DiagnosticLog.Write(DiagnosticEvent.SettingsOpened);
        BuildCompanionSettingsContent(w);
        w.Closed += (_, _) =>
        {
            disposeCompanionSettingsContent?.Invoke();
            disposeCompanionSettingsContent = refreshCompanionSettings = null;
            companionSettings = null;
            DiagnosticLog.Write(DiagnosticEvent.SettingsClosed);
            SaveCompanion();
        };
        ActivateCompanionSettings(w);
    }

    private void BuildCompanionSettingsContent(Window w, int selectedPage = 0, double[]? scrollOffsets = null)
    {
        disposeCompanionSettingsContent?.Invoke();
        var shell = new Grid { Background = w.Background };
        shell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        shell.ColumnDefinitions.Add(new ColumnDefinition());
        w.Content = shell;
        var sidebar = new StackPanel { Margin = new Thickness(18, 24, 18, 18) };
        var sidebarFrame = new Border { Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(226, 233, 243)), BorderThickness = new Thickness(0, 0, 1, 0), Child = sidebar };
        shell.Children.Add(sidebarFrame);
        sidebar.Children.Add(new TextBlock { Text = "蓝色大肥鱼", FontSize = 22, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(53, 76, 129)), Margin = new Thickness(5, 0, 0, 8) });
        var version = typeof(MainWindow).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().First().InformationalVersion.Split('+')[0];
#if COMPANION_SAFE
        version += " · 无MCP版";
#endif
        sidebar.Children.Add(new TextBlock { Text = version, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.SlateGray, Margin = new Thickness(5, 0, 0, 28) });
#if COMPANION_SAFE
        var titles = new[] { "陪伴与外观", "说话与天气", "模型与供电", "兼容与排障", "日志控制台" };
#else
        var titles = new[] { "陪伴与外观", "说话与天气", "模型与供电", "连接 Agent", "兼容与排障", "日志控制台" };
#endif
        var pages = new StackPanel[titles.Length];
        var views = new ScrollViewer[titles.Length];
        var navigation = new Button[titles.Length];
        for (int i = 0; i < pages.Length; i++)
        {
            pages[i] = new StackPanel { Margin = new Thickness(26, 24, 26, 24) };
            pages[i].Children.Add(new TextBlock { Text = titles[i], FontSize = 25, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromRgb(42, 56, 83)), Margin = new Thickness(0, 0, 0, 20) });
            views[i] = new ScrollViewer { Content = pages[i], VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = i == selectedPage ? Visibility.Visible : Visibility.Collapsed };
            Grid.SetColumn(views[i], 1); shell.Children.Add(views[i]);
            int selected = i;
            var button = navigation[i] = new Button { Content = titles[i], HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10), BorderThickness = new Thickness(0), Background = i == selectedPage ? new SolidColorBrush(Color.FromRgb(220, 234, 255)) : Brushes.Transparent };
            button.Click += (_, _) =>
            {
                selectedPage = selected;
                for (int n = 0; n < views.Length; n++)
                { views[n].Visibility = n == selected ? Visibility.Visible : Visibility.Collapsed; navigation[n].Background = n == selected ? new SolidColorBrush(Color.FromRgb(220, 234, 255)) : Brushes.Transparent; }
            };
            sidebar.Children.Add(button);
        }
        void Card(StackPanel panel)
        {
            var children = panel.Children.Cast<UIElement>().Skip(1).ToArray();
            foreach (var child in children) panel.Children.Remove(child);
            var inner = new StackPanel { Margin = new Thickness(20) };
            foreach (var child in children) inner.Children.Add(child);
            panel.Children.Add(new Border { Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(226, 233, 243)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Child = inner });
        }
        var p = pages[2];
        void Toggle(string label, bool value, Action<bool> change)
        {
            var c = new CheckBox
            {
                Content = label,
                IsChecked = value,
                Margin = new Thickness(0, 7, 0, 7)
            };
            c.Click += (_, _) =>
            {
                change(c.IsChecked == true);
                SaveCompanion();
            };
            p.Children.Add(c);
        }

        Toggle("启用本地大模型", preferences.ModelEnabled, v =>
        {
            preferences.ModelEnabled = v;
            if (!v)
                InvalidateSpeechRequests(true);
            else
            {
                nextWarmup = DateTime.MinValue;
                nextSpeech = DateTime.UtcNow.AddSeconds(20);
            }
        });
        Toggle(preferences.Render(CompanionPreferences.BatteryPauseLabel), preferences.StopModelOnBattery, v =>
        {
            preferences.StopModelOnBattery = v;
            ApplyCompanionPowerPolicy();
        });
        p = pages[^2];
        Toggle("使用显卡加速", preferences.GpuEnabled, v =>
        {
            preferences.GpuEnabled = v;
            InvalidateSpeechRequests(true);
            brain.UseGpu = v;
            nextWarmup = DateTime.MinValue;
        });
        void Hint(string text) => p.Children.Add(new TextBlock { Text = text, Foreground = Brushes.SlateGray,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14), FontSize = 13 });
        Hint("使用显卡运行内置大模型，关闭后使用 CPU。");
        void RestartVideo()
        {
            if (!companionReady || exitAnimation || companionClosed) return;
            if (sleeping) { PlaySpecial("熟睡", "Sleep"); return; }
            CancelMovement();
            PlayAnimation(animationPolicy.Find("待机呼吸休闲"), PuppetActive ? "PuppetIdle" : "Idle");
        }
        Toggle("使用软件解码视频", preferences.SoftwareVideo, value =>
        {
            preferences.SoftwareVideo = value;
            videoPlayer?.ResetHardwareFallback();
            RestartVideo();
        });
        Hint("如果桌宠出现灰框、花屏等画面异常，可以尝试开启。开启后使用 CPU 播放较低分辨率和帧率的动画。");
        p = pages[0];
        var outfitButtons = new RadioButton[2];
        var choices = new Grid();
        choices.ColumnDefinitions.Add(new ColumnDefinition());
        choices.ColumnDefinitions.Add(new ColumnDefinition());
        p.Children.Add(choices);
        foreach (bool winter in new[] { false, true })
        {
            var radio = new RadioButton { Style = (Style)w.FindResource("OutfitChoice"), Content = winter ? "冬装" : "常服", GroupName = "Outfit",
                IsChecked = preferences.WinterOutfit == winter, Foreground = Brushes.MidnightBlue, Margin = new Thickness(4) };
            outfitButtons[winter ? 1 : 0] = radio;
            var panel = new StackPanel();
            panel.Children.Add(radio);
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "assets/fish", winter ? "winter.png" : "regular.png");
            var icon = new System.Windows.Media.Imaging.BitmapImage(new Uri(path));
            panel.Children.Add(new Image { Source = icon, Height = 156, Stretch = Stretch.Uniform });
            var card = new Border { Child = panel, Background = Brushes.White, CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10), Margin = new Thickness(4, 0, 4, 12), BorderThickness = new Thickness(2) };
            void Paint() => card.BorderBrush = radio.IsChecked == true ? Brushes.RoyalBlue : Brushes.LightGray;
            Paint();
            radio.Unchecked += (_, _) => Paint();
            radio.Checked += (_, _) =>
            {
                Paint();
                if (radio.IsChecked != true || preferences.WinterOutfit == winter) return;
                preferences.WinterOutfit = winter;
                SaveCompanion();
                ChangeOutfit();
            };
            card.MouseLeftButtonUp += (_, _) => radio.IsChecked = true;
            Grid.SetColumn(card, winter ? 1 : 0);
            choices.Children.Add(card);
        }
        void SetWinter(bool enabled)
        {
            preferences.AutoWinter = enabled;
            preferences.AppliedSeason = 0;
            bool before = preferences.WinterOutfit;
            if (preferences.ApplySeason(DateTime.Now) && before != preferences.WinterOutfit)
            {
                outfitButtons[preferences.WinterOutfit ? 1 : 0].IsChecked = true;
                ChangeOutfit();
            }
        }
        void ResetSleep()
        {
            preferences.SleepOverride = null;
            UpdateRoutine();
            SaveCompanion();
        }
        Toggle("冬季自动换装", preferences.AutoWinter, SetWinter);
        Hint("12 月 1 日换上冬装，3 月 1 日换回常服。手动选择会保留到下次换季。");
        var times = new StackPanel { Orientation = Orientation.Horizontal };
        Toggle("按时睡觉和起床", preferences.SleepSchedule, enabled =>
        {
            preferences.SleepSchedule = enabled;
            times.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            ResetSleep();
        });
        times.Visibility = preferences.SleepSchedule ? Visibility.Visible : Visibility.Collapsed;
        p.Children.Add(times);
        void Clock(string label, int minute, Action<int> set)
        {
            var group = new StackPanel { Margin = new Thickness(0, 4, 16, 8), Width = 144 };
            group.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 5) });
            var combo = new ComboBox { MaxDropDownHeight = 250 };
            for (int m = 0; m < 1440; m += 15) combo.Items.Add($"{m/60:00}:{m%60:00}");
            combo.SelectedIndex = minute / 15;
            combo.SelectionChanged += (_, _) => { if (combo.SelectedIndex >= 0) { set(combo.SelectedIndex * 15); ResetSleep(); } };
            group.Children.Add(combo);
            times.Children.Add(group);
        }
        Clock("睡觉时间", preferences.BedMinute, v => preferences.BedMinute = v);
        Clock("起床时间", preferences.WakeMinute, v => preferences.WakeMinute = v);
        Hint("可跨午夜。两个时间相同时不自动入睡。右键可提前叫醒鱼鱼。");
        Toggle("全屏时自动隐藏桌宠", preferences.HideOnFullscreen, v =>
        {
            preferences.HideOnFullscreen = v;
            UpdateCompanionVisibility();
        });
        Toggle("截屏时隐藏大肥鱼", preferences.HideFromCapture, v =>
        {
            preferences.HideFromCapture = v;
            CompanionCaptureVisibility.Refresh();
        });
        p.Children.Add(new TextBlock { Text = "从支持 Windows 截屏排除功能的截图与录屏中隐藏角色、文字气泡和对话输入框，桌面上仍正常显示。",
            FontSize = 11, Foreground = Brushes.SlateGray, TextWrapping = TextWrapping.Wrap });
        Toggle("开机自动启动", StartupEnabled(), SetCompanionStartup);
        Toggle("启动时检查更新", preferences.CheckUpdatesOnStartup, v => preferences.CheckUpdatesOnStartup = v);
        p = pages[1];
        void PersonaChanged()
        {
#if !COMPANION_SAFE
            ConfigureAgent();
#endif
            InvalidateSpeechRequests(true);
        }
        Toggle("使用自定义人设卡", preferences.CustomPersona, value => { preferences.CustomPersona = value; PersonaChanged(); });
        Hint("关闭时使用鱼鱼的内置人设。开启后，内置模型和 Agent 共用一张人设卡。两种人设各自保留对话，共用工作区。");
        var names = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        names.ColumnDefinitions.Add(new ColumnDefinition());
        names.ColumnDefinitions.Add(new ColumnDefinition());
        p.Children.Add(names);
        void NameBox(int column, string label, string value, Action<string> set)
        {
            var field = new StackPanel { Margin = column == 0 ? new Thickness(0, 0, 5, 0) : new Thickness(5, 0, 0, 0) };
            Grid.SetColumn(field, column);
            names.Children.Add(field);
            field.Children.Add(new TextBlock { Text = label, Foreground = new SolidColorBrush(Color.FromRgb(49, 64, 94)), Margin = new Thickness(0, 0, 0, 5) });
            var box = new TextBox { Text = value, MaxLength = 8, Style = (Style)w.FindResource("SettingsInput") };
            System.Windows.Automation.AutomationProperties.SetName(box, label);
            box.LostFocus += (_, _) => PersonaChanged();
            box.TextChanged += (_, _) => { set(box.Text); SaveCompanion(); };
            field.Children.Add(box);
        }
        NameBox(0, "自称", preferences.SelfName, v => preferences.SelfName = CompanionPreferences.NormalizeName(v, CompanionPreferences.DefaultSelfName));
        NameBox(1, "称呼", preferences.UserAddress, v => preferences.UserAddress = CompanionPreferences.NormalizeName(v, CompanionPreferences.DefaultUserAddress));
        Hint("留空恢复“鱼鱼”和“主人”。人设卡中的 {{自称}}、{{称呼}} 会自动换成这两个名字。");
        var personaButton = new Button { Content = "编辑人设卡", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 0, 14) };
        personaButton.Click += (_, _) => EditPersona(w);
        p.Children.Add(personaButton);
        Toggle("自动获取天气和科技新闻", preferences.PublicInfo, v => preferences.PublicInfo = v);
        Toggle("感知当前应用", preferences.ForegroundEnabled, v => preferences.ForegroundEnabled = v);
#if !COMPANION_SAFE
        p.Children.Add(new TextBlock { Text = "本地吐字在本机读取屏幕；由 Agent 编写日常关心时，会向它提供前台截图。", FontSize = 11,
            Foreground = Brushes.SlateGray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4) });
#endif
        AddCompanionRegionSelectors(p);
        p = pages[0];
        var label = new TextBlock
        {
            Text = $"缩放：{preferences.Scale:P0}",
            Margin = new Thickness(0, 10, 0, 4)
        };
        p.Children.Add(label);
        var scale = new Slider
        {
            Minimum = .5,
            Maximum = 2.0,
            Value = preferences.Scale,
            TickFrequency = .05,
            IsSnapToTickEnabled = true
        };
        scale.ValueChanged += (_, _) =>
        {
            preferences.Scale = scale.Value;
            label.Text = $"缩放：{scale.Value:P0}";
            ApplyCompanionScale();
        };
        p.Children.Add(scale);
        p = pages[1];
        var bubbleScaleLabel = new TextBlock
        {
            Text = $"文字气泡大小：{preferences.BubbleScale:P0}",
            Margin = new Thickness(0, 18, 0, 4)
        };
        p.Children.Add(bubbleScaleLabel);
        var bubbleScale = new Slider
        {
            Minimum = .5, Maximum = 2.0, Value = preferences.BubbleScale,
            TickFrequency = .05, IsSnapToTickEnabled = true
        };
        System.Windows.Automation.AutomationProperties.SetName(bubbleScale, "文字气泡大小");
        bubbleScale.ValueChanged += (_, _) =>
        {
            preferences.BubbleScale = bubbleScale.Value;
            bubbleScaleLabel.Text = $"文字气泡大小：{bubbleScale.Value:P0}";
            ApplyCompanionBubbleScale();
        };
        p.Children.Add(bubbleScale);
        p = pages[0];
        var intervalLabel = new TextBlock { Text = $"动作触发间隔：{preferences.AnimationIntervalSeconds} 秒", Margin = new Thickness(0, 18, 0, 4) };
        p.Children.Add(intervalLabel);
        var interval = new Slider { Minimum = 30, Maximum = 300, Value = preferences.AnimationIntervalSeconds, TickFrequency = 10, IsSnapToTickEnabled = true };
        System.Windows.Automation.AutomationProperties.SetName(interval, "动作触发间隔");
        interval.ValueChanged += (_, _) =>
        {
            preferences.AnimationIntervalSeconds = (int)Math.Round(interval.Value);
            intervalLabel.Text = $"动作触发间隔：{preferences.AnimationIntervalSeconds} 秒";
            nextAction = DateTime.UtcNow.AddSeconds(preferences.AnimationIntervalSeconds);
            SaveCompanion();
        };
        p.Children.Add(interval);
        var meals = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 12) };
        void MealTime(string labelText, int initialHour, Action<int> change)
        {
            var column = new StackPanel { Margin = new Thickness(0, 0, 14, 0), Width = 110 };
            column.Children.Add(new TextBlock { Text = labelText, Margin = new Thickness(0, 0, 0, 6) });
            var selector = new ComboBox();
            for (int hour = 0; hour < 24; hour++) selector.Items.Add($"{hour:00}:00");
            selector.SelectedIndex = initialHour;
            selector.SelectionChanged += (_, _) => { if (selector.SelectedIndex >= 0) { change(selector.SelectedIndex); SaveCompanion(); } };
            column.Children.Add(selector); meals.Children.Add(column);
        }
        MealTime("早餐时间", preferences.BreakfastHour, h => preferences.BreakfastHour = h);
        MealTime("午餐时间", preferences.LunchHour, h => preferences.LunchHour = h);
        MealTime("晚餐时间", preferences.DinnerHour, h => preferences.DinnerHour = h);
        p.Children.Add(meals);
        p = pages[1];
        var freq = new ComboBox
        {
            Margin = new Thickness(0, 8, 0, 8)
        };
        foreach (var range in CompanionPreferences.SpeechRanges)
            freq.Items.Add($"说话间隔：{range.Min}–{range.Max} 分钟");
        freq.SelectedIndex = preferences.SpeechRangeIndex;
        freq.SelectionChanged += (_, _) =>
        {
            if (freq.SelectedIndex < 0) return;
            preferences.SpeechMinMinutes = CompanionPreferences.SpeechRanges[freq.SelectedIndex].Min;
            nextSpeech = DateTime.UtcNow.Add(preferences.NextSpeechDelay(companionRandom));
            SaveCompanion();
        };
        p.Children.Add(freq);
        var frequencyHint = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.SlateGray, Margin = new Thickness(0, 0, 0, 8) };
        p.Children.Add(frequencyHint);
        var dwellLabel = new TextBlock
        {
            Text = "气泡驻留时间：" + CompanionPreferences.BubbleDurationLabels[preferences.BubbleDurationIndex],
            Margin = new Thickness(0, 8, 0, 4)
        };
        p.Children.Add(dwellLabel);
        var dwell = new Slider
        {
            Minimum = 0,
            Maximum = 7,
            Value = preferences.BubbleDurationIndex,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            SmallChange = 1,
            LargeChange = 1,
            TickPlacement = System.Windows.Controls.Primitives.TickPlacement.BottomRight,
            ToolTip = dwellLabel.Text
        };
        System.Windows.Automation.AutomationProperties.SetName(dwell, "气泡驻留时间");
        dwell.ValueChanged += (_, _) =>
        {
            preferences.BubbleDurationIndex = (int)Math.Round(dwell.Value);
            dwellLabel.Text = "气泡驻留时间：" + CompanionPreferences.BubbleDurationLabels[preferences.BubbleDurationIndex];
            dwell.ToolTip = dwellLabel.Text;
            if (bubble.Visibility == Visibility.Visible)
                ResetBubbleDeadline();
            SaveCompanion();
        };
        p.Children.Add(dwell);
        p = pages[2];
        var installModel = new Button { Content = "安装模型", Margin = new Thickness(0, 8, 0, 8) };
        installModel.Click += (_, _) => OpenModelInstaller();
        p.Children.Add(installModel);
        var status = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.SlateGray,
            Margin = new Thickness(0, 8, 0, 8)
        };
        p.Children.Add(status);
        var timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        void UpdateStatus()
        {
            freq.IsEnabled = !PuppetActive;
            frequencyHint.Text = preferences.Render(PuppetActive ? "日常关心的触发时机已交给 Agent，此时说话间隔不可调节。关闭接管触发后恢复使用此设置。"
                : AgentDailyActive ? "鱼鱼仍按此间隔触发日常关心，由 Agent 编写吐字。" : "鱼鱼按此间隔触发日常关心，由本地模型编写吐字。");
            bool available = brain.ModelAvailable;
            installModel.Visibility = available ? Visibility.Collapsed : Visibility.Visible;
            status.Text = (CompanionNative.OnAC ? "已插电" :
                preferences.StopModelOnBattery ? preferences.Render("电池供电 · 鱼鱼的 AI 功能已暂停") : "电池供电 · 允许 AI 功能运行")
                + "\n" + (AgentDailyActive ? "日常吐字由 Agent 编写，本地模型不自动加载。" : PuppetActive ? "Agent 决定日常关心的时机，本地模型负责吐字。\n" : "")
                + (available ? brain.Status : "尚未安装模型")
                + "\n推理设备：" + brain.ExecutionDevice;
        }
        timer.Tick += (_, _) => UpdateStatus();
        UpdateStatus();
        timer.Start();
        void Button(string text, Action action)
        {
            var b = new Button
            {
                Content = text,
                Padding = new Thickness(8),
                Margin = new Thickness(0, 4, 0, 4)
            };
            b.Click += (_, _) => action();
            p.Children.Add(b);
        }

        p = pages[0];
        Button("检查更新", async () => await CheckForUpdates(true));
        var updates = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.SlateGray };
        p.Children.Add(updates);
        timer.Tick += (_, _) => updates.Text = updateStatus;
        Button("隐藏到任务栏通知区", HideCompanion);
        Button("回到右下角", () =>
        {
            var a = SystemParameters.WorkArea;
            Left = a.Right - Width - 8;
            Top = a.Bottom - Height + 12;
            ClampCompanion();
            anchor = new Point(Left, Top);
            SaveCompanion();
        });
        Button("关闭桌宠", () =>
        {
            w.Close();
            base.Close();
        });
        Action? disposeMcpSettings = titles.Contains("连接 Agent") ? AddMcpSettings(pages[3], w) : null;
        Action disposeLog = BuildLogConsole(pages[^1], w, () => views[^1].Visibility == Visibility.Visible);
        foreach (var panel in pages) Card(panel);
        disposeCompanionSettingsContent = () => { timer.Stop(); disposeMcpSettings?.Invoke(); disposeLog(); };
        refreshCompanionSettings = () => BuildCompanionSettingsContent(w, selectedPage, views.Select(v => v.VerticalOffset).ToArray());
        if (scrollOffsets != null) w.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (Action)(() =>
        {
            if (companionSettings != w || w.Content != shell) return;
            for (int i = 0; i < views.Length; i++) views[i].ScrollToVerticalOffset(scrollOffsets[i]);
        }));
    }

    private void EditPersona(Window owner)
    {
#if !COMPANION_SAFE
        agent?.Skills.Install(); // adopts an older per-Agent card before showing the shared one
#endif
        string path = CompanionDialogue.CardPath;
        var dialog = new ModernWindow("人设卡", "人设卡", "本地模型和 Agent 共用这张人设卡：只写身份、性格和语气演示，说话规则由桌宠补上。名字写作 {{自称}}、{{称呼}}。本地模型建议不超过 1000 字，越长回复越慢；关闭开关会保留已编辑的卡。", 700, 620) { Owner = owner };
        var editor = new TextBox { Text = System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path) : CompanionDialogue.DefaultCard, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 254, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var error = ModernUI.Text("");
        dialog.Body.Children.Add(editor);
        var restart = new CheckBox { Content = "保存后开始新的自定义人设对话" };
#if !COMPANION_SAFE
        dialog.Body.Children.Add(restart);
#endif
        dialog.Body.Children.Add(ModernUI.Button("恢复默认卡", () => editor.Text = CompanionDialogue.DefaultCard));
         dialog.Body.Children.Add(error);
        dialog.Actions.Children.Add(ModernUI.Button("保存", () =>
        {
            try
            {
                CompanionDialogue.SaveCard(editor.Text ?? "");
                if (restart.IsChecked == true) preferences.CustomConversation = System.Guid.NewGuid().ToString("N");
                SaveCompanion();
#if !COMPANION_SAFE
                if (preferences.CustomPersona) ConfigureAgent();
#endif
                if (preferences.CustomPersona) InvalidateSpeechRequests(true);
                dialog.Close();
            }
            // The card may be locked by an Agent or antivirus; keep the dialog open so the edit is not lost.
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { error.Text = "保存失败：" + e.Message; }
        }, true));
        dialog.Actions.Children.Add(ModernUI.Button("取消", dialog.Close)); dialog.Show();
    }
    private void ActivateCompanionSettings(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
            window.WindowState = WindowState.Normal;
        window.Topmost = false;
        window.Show();
        window.Activate();
        // Pet/tray menus finish restoring their previous foreground window after
        // the click handler. Activate once that input/menu work has completed.
        window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, (Action)(() =>
        {
            if (companionSettings == window && window.IsVisible && !companionClosed && !exitAnimation)
            {
                // This is only reached by an explicit user request. Keep the
                // ordinary window band even if a native topmost flag was left over.
                window.Topmost = false;
                var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                CompanionNative.SetWindowPos(handle, new IntPtr(-2), 0, 0, 0, 0, 0x0013);
                window.Activate();
            }
        }));
    }

}
