#if !COMPANION_SAFE
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BigBlueFish.Agent;
using BigBlueFish.Control;
using BigBlueFish.Deployment;

namespace BigBlueFish.Windows;

public partial class MainWindow
{
    private Action AddMcpSettings(StackPanel panel, Window owner)
    {
        var enabled = new CheckBox { Content = "连接本机兼容的 CLI Harness", IsChecked = preferences.AgentEnabled, Margin = new(0, 12, 0, 5) };
        panel.Children.Add(enabled);
        panel.Children.Add(ModernUI.Text(preferences.Render("通过已安装的 Agent 与鱼鱼对话，并控制鱼鱼的行为。")));
        var extra = new StackPanel { Visibility = preferences.AgentEnabled ? Visibility.Visible : Visibility.Collapsed };
        panel.Children.Add(extra);
        extra.Children.Add(new TextBlock { Text = "选择 Harness", FontWeight = FontWeights.SemiBold, Margin = new(0, 8, 0, 8) });
        var select = new ComboBox { MinHeight = 38, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var adapters = new AgentAdapterStore(Path.Combine(Environment.CurrentDirectory, "agent"));
        bool updating = false;
        void Detect()
        {
            updating = true; select.Items.Clear();
            foreach (var h in HarnessCatalog.All.OrderByDescending(h => adapters.FindExecutable(h) != null))
            {
                var item = new ComboBoxItem { Content = h.Name + (adapters.FindExecutable(h) == null ? h.Id == "antigravity" ? " · 连接时准备官方组件" : " · 未检测到" : " · 已检测到"), Tag = h.Id };
                select.Items.Add(item); if (h.Id == preferences.AgentHarnessId) select.SelectedItem = item;
            }
            updating = false;
        }
        Detect(); extra.Children.Add(select);
        var detectRow = new WrapPanel();
        detectRow.Children.Add(ModernUI.Button("重新检测", () => { HarnessEnvironment.Refresh(); HarnessDesktopLocator.Refresh(); Detect(); }));
        detectRow.Children.Add(ModernUI.Button("安装与登录说明", () => {
            Process.Start(new ProcessStartInfo(HarnessCatalog.Get(preferences.AgentHarnessId).Website) { UseShellExecute = true });
        }));
        extra.Children.Add(detectRow);
        var state = new TextBlock { Foreground = ModernUI.Blue, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 5) };
        var description = ModernUI.Text(""); extra.Children.Add(state); extra.Children.Add(description);
        var actions = new WrapPanel();
        actions.Children.Add(ModernUI.Button("重新连接", () => agent?.Reconnect()));
        actions.Children.Add(ModernUI.Button("开始新对话", async () => {
            if (await ConfirmMcp(owner, "开始新对话", preferences.Render("将建立新的鱼鱼对话，后续消息使用新的上下文。原对话由 Agent 自行保留。"))) agent?.NewConversation();
        }));
        actions.Children.Add(ModernUI.Button("取消当前请求", () => agent?.Cancel()));
        extra.Children.Add(actions);
        var refreshWorkspace = AddAgentWorkspaceSettings(extra, owner);
        var context = new TextBox { Width = 154, Style = (Style)owner.FindResource("SettingsInput") };
        System.Windows.Automation.AutomationProperties.SetName(context, "鱼鱼的上下文上限（Token）");
        var contextNote = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.SlateGray, FontSize = 13, Margin = new Thickness(0, 0, 0, 12) };
        var contextRow = new DockPanel { Margin = new Thickness(0, 12, 0, 7) };
        DockPanel.SetDock(context, Dock.Right);
        contextRow.Children.Add(context);
        contextRow.Children.Add(new TextBlock { Text = "鱼鱼的上下文上限（Token）", Foreground = new SolidColorBrush(Color.FromRgb(49, 64, 94)),
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0) });
        extra.Children.Add(contextRow);
        extra.Children.Add(contextNote);
        string? editing = null;
        void RefreshContext()
        {
            if (editing == preferences.AgentHarnessId) return;
            editing = preferences.AgentHarnessId;
            context.IsEnabled = HarnessContext.Supported(editing);
            context.Text = context.IsEnabled ? preferences.ContextLimit.ToString() : "暂不支持";
            contextNote.Text = context.IsEnabled ? "仅对鱼鱼生效，实际长度受模型限制。输入正整数，离开输入框后自动重连。"
                : "当前 Agent 暂不支持单独设置上下文上限。";
        }
        context.LostFocus += (_, _) =>
        {
            if (!context.IsEnabled || editing != preferences.AgentHarnessId) return;
            if (!int.TryParse(context.Text, out int value) || value <= 0)
            {
                context.Text = preferences.ContextLimit.ToString();
                contextNote.Text = "上限应为正整数，已保留原值。";
                return;
            }
            if (preferences.ContextLimit == value) return;
            preferences.SetContextLimit(value);
            SaveCompanion(); ConfigureAgent();
            editing = null; RefreshContext();
        };
        var refreshConfiguration = AddAgentConfigurationSettings(extra, owner);
        var daily = new CheckBox { Content = ControlTools.DailySpeechLabel, IsChecked = preferences.AgentDailySpeech, Margin = new(0, 18, 0, 5) };
        extra.Children.Add(daily); extra.Children.Add(ModernUI.Text(preferences.Render(ControlTools.DailySpeechDescription)));
        var puppet = new CheckBox { Content = ControlTools.BehaviorControlLabel, IsChecked = preferences.PuppetMode, Margin = new(0, 10, 0, 5) };
        extra.Children.Add(puppet); extra.Children.Add(ModernUI.Text(preferences.Render(ControlTools.BehaviorControlDescription)));
        var wake = ModernUI.Text(""); extra.Children.Add(wake);
        var chatLogAll = new CheckBox { Content = preferences.Render("聊天记录显示鱼鱼说过的所有话"), IsChecked = preferences.ChatLogShowAll, Margin = new(0, 10, 0, 5) };
        extra.Children.Add(chatLogAll); extra.Children.Add(ModernUI.Text(preferences.Render("在输入框上向上滚动可查看聊天记录。默认只显示主人说的话，以及它前后鱼鱼的那一句。")));
        chatLogAll.Click += (_, _) => { preferences.ChatLogShowAll = chatLogAll.IsChecked == true; SaveCompanion(); };
        var details = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.SlateGray };
        extra.Children.Add(new Expander { Header = "连接详情", Content = details, Margin = new(0, 10, 0, 8) });
        var clock = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        void Refresh()
        {
            refreshWorkspace(); refreshConfiguration(); RefreshContext();
            if (select.SelectedItem is ComboBoxItem { Tag: "antigravity" } selected)
                selected.Content = "Antigravity CLI" + (adapters.FindExecutable(HarnessCatalog.Get("antigravity")) == null ? " · 连接时准备官方组件" : " · 已检测到");
            state.Text = preferences.AiPausedOnBattery ? "电池供电 · 鱼鱼的 AI 功能已暂停" : agent?.Status ?? "尚未连接";
            description.Text = agent?.Detail ?? "选择已安装的 Harness，连接后双击鱼鱼即可对话。";
            details.Text = $"程序：{agent?.ExecutablePath ?? "尚未启动"}\nAgent 版本：{agent?.Version}\n模型：{agent?.CurrentModel}\n对话编号：{agent?.SessionId}\n内部工具连接：{mcpServer?.Connections ?? 0}\n输入会发起对话；点击响应：{preferences.AgentRespondToClick}；拖动响应：{preferences.AgentRespondToDrag}（可由 Agent 调整）";
            wake.Text = preferences.PuppetMode && preferences.AgentDailySpeech
                ? "下一次日常关心：" + (agent?.NextWake ?? "等待 Agent 安排")
                : preferences.PuppetMode ? "Agent 安排日常关心的时机，本地模型负责吐字。下一次关心：" + (agent?.NextWake ?? "等待 Agent 预约") : preferences.AgentDailySpeech ? "鱼鱼决定何时关心主人，Agent 编写关心的话。" : "鱼鱼按自己的节奏关心主人，日常说话使用内置模型。";
            if (preferences.AiPausedOnBattery) wake.Text = "鱼鱼的 AI 功能已按供电设置暂停，插电后恢复。";
            else if (preferences.PuppetMode && agent?.Connected != true) wake.Text += "\nAgent 未连接，鱼鱼保持待机；关闭第二个开关可恢复鱼鱼自己的安排。";
            state.Text = preferences.Render(state.Text); description.Text = preferences.Render(description.Text); wake.Text = preferences.Render(wake.Text);
        }
        select.SelectionChanged += (_, _) => {
            if (updating || select.SelectedItem is not ComboBoxItem { Tag: string id }) return;
            preferences.AgentHarnessId = id; ConfigureAgent(); SaveCompanion(); Refresh();
        };
        daily.Click += (_, _) => {
            preferences.AgentDailySpeech = daily.IsChecked == true;
            InvalidateSpeechRequests(true); ConfigureAgent(); nextSpeech = DateTime.UtcNow.Add(preferences.NextSpeechDelay(companionRandom)); SaveCompanion(); Refresh();
        };
        puppet.Click += async (_, _) => {
            puppet.IsEnabled = false;
            try
            {
                bool on = puppet.IsChecked == true;
                if (on && !await ConfirmMcp(owner, ControlTools.BehaviorControlTitle, preferences.Render(ControlTools.PuppetWarning))) { puppet.IsChecked = false; return; }
                SetPuppetMode(on); SaveCompanion(); Refresh();
            }
            finally { puppet.IsEnabled = true; }
        };
        enabled.Click += async (_, _) => {
            enabled.IsEnabled = false;
            try
            {
                bool on = enabled.IsChecked == true;
                if (on && !await ConfirmMcp(owner, "连接本机 Agent", preferences.Render(ControlTools.PrivacyWarning))) { enabled.IsChecked = false; return; }
                if (!on) SetPuppetMode(false);
                preferences.AgentEnabled = on;
                if (on) InitializeMcp(); else StopMcp();
                extra.Visibility = on ? Visibility.Visible : Visibility.Collapsed; puppet.IsChecked = preferences.PuppetMode;
                SaveCompanion(); Refresh();
            }
            catch (Exception e) { ModernUI.Error(owner, "连接设置失败", e); }
            finally { enabled.IsEnabled = true; }
        };
        clock.Tick += (_, _) => Refresh(); Refresh(); clock.Start(); return clock.Stop;
    }

    private async Task<string?> RequestAgentPermission(AgentPermission request, CancellationToken token)
    {
        return await Dispatcher.InvokeAsync(async () => {
            if (companionClosed || !preferences.AgentEnabled || token.IsCancellationRequested) return null;
            string heading = request.Title.Length > 80 || request.Title.StartsWith('{') ? "Agent 请求执行操作" : request.Title;
            var dialog = new ModernWindow(request.Kind == "authentication" ? "Agent 登录认证" : "Agent 请求权限", heading,
                request.Detail.Length > 8000 ? request.Detail[..8000] : request.Detail, 700, 540);
            if (companionSettings?.IsVisible == true) dialog.Owner = companionSettings;
            string? selected = null;
            var finished = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            foreach (var option in request.Options)
                dialog.Actions.Children.Add(ModernUI.Button(option.Name, () => { selected = option.Id; dialog.Close(); }));
            dialog.Actions.Children.Add(ModernUI.Button("取消", dialog.Close));
            dialog.Closed += (_, _) => finished.TrySetResult(token.IsCancellationRequested ? null : selected);
            using var registration = token.Register(() => Dispatcher.BeginInvoke(() => dialog.Close()));
            dialog.Show(); return await finished.Task;
        }).Task.Unwrap();
    }
}
#endif
