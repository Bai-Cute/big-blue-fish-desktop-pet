using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BigBlueFish.Windows;
internal sealed class CompanionPreferences
{
#if !COMPANION_MAC
    public bool WinterOutfit { get; set; }
    public bool SoftwareVideo { get; set; }

    internal string AnimationFile(string file) => WinterOutfit ? Path.Combine("winter", file) : file;

    public bool AutoWinter { get; set; }
    public int AppliedSeason { get; set; }
    public bool SleepSchedule { get; set; }
    public int BedMinute { get; set; } = 23 * 60 + 30;
    public int WakeMinute { get; set; } = 7 * 60 + 30;
    public bool? SleepOverride { get; set; }
    public DateTime OverrideUntil { get; set; }

    internal bool ApplySeason(DateTime local)
    {
        if (!AutoWinter) return false;
        bool winter = local.Month is 12 or 1 or 2;
        int period = local.Year * 2 + (local.Month == 12 ? 1 : local.Month <= 2 ? -1 : 0);
        if (period == AppliedSeason) return false;
        AppliedSeason = period;
        WinterOutfit = winter;
        return true;
    }
    internal bool ShouldSleep(DateTime local)
    {
        if (SleepOverride is bool manual && local < OverrideUntil) return manual;
        if (!SleepSchedule || BedMinute == WakeMinute) return false;
        int minute = local.Hour * 60 + local.Minute;
        return BedMinute < WakeMinute ? minute >= BedMinute && minute < WakeMinute
            : minute >= BedMinute || minute < WakeMinute;
    }
    internal void OverrideSleep(bool sleep, DateTime local)
    {
        SleepOverride = sleep;
        OverrideUntil = local.Date.AddMinutes(WakeMinute);
        if (OverrideUntil <= local) OverrideUntil = OverrideUntil.AddDays(1);
    }
#endif
    public bool ModelEnabled { get; set; } = true;
    public bool GpuEnabled { get; set; } = true;
    public bool PublicInfo { get; set; } = true;
    public bool ForegroundEnabled { get; set; } = true;
    public bool StopModelOnBattery { get; set; } = true;
    [JsonIgnore] public bool AiPausedOnBattery => StopModelOnBattery && !CompanionNative.OnAC;
    internal const string BatteryPauseLabel = "拔电时暂停鱼鱼的AI功能";
    public bool HideOnFullscreen { get; set; } = true;
    public bool HideFromCapture { get; set; }
    public bool CheckUpdatesOnStartup { get; set; } = true;
    public bool AgentEnabled { get; set; }
    public string AgentHarnessId { get; set; } = "codex";
    public bool CustomPersona { get; set; }
    public string CustomConversation { get; set; } = "custom";
    public System.Collections.Generic.Dictionary<string, int> AgentContextLimits { get; set; } = new();
    internal int ContextLimit => AgentContextLimits?.TryGetValue(AgentHarnessId, out int limit) == true && limit > 0 ? limit : 262144;
    internal void SetContextLimit(int limit) => (AgentContextLimits ??= new())[AgentHarnessId] = limit;
    internal string RenderCustom(string card) => $"你的自称是“{SelfName}”，称呼用户为“{UserAddress}”。\n"
        + card.Replace("{{自称}}", SelfName).Replace("{{称呼}}", UserAddress);
    public bool AgentDailySpeech { get; set; }
    public bool AgentRespondToClick { get; set; }
    public bool AgentRespondToDrag { get; set; }
    public bool ChatLogShowAll { get; set; }
    /// <summary>How the pet calls itself and the user; fills {{自称}}/{{称呼}} and the legacy 鱼鱼/主人 in the card and greetings.</summary>
    public string SelfName { get; set; } = DefaultSelfName;
    public string UserAddress { get; set; } = DefaultUserAddress;
    internal const string DefaultSelfName = "鱼鱼", DefaultUserAddress = "主人";
    internal static string NormalizeName(string? name, string fallback)
    {
        string value = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return value.Length == 0 ? fallback : value.Length > 8 ? value[..8] : value;
    }
    // Legacy words become placeholders first, so a name containing the other word is never rewritten.
    internal string Render(string text) => text.Replace(DefaultSelfName, "{{自称}}").Replace(DefaultUserAddress, "{{称呼}}")
        .Replace("{{自称}}", SelfName).Replace("{{称呼}}", UserAddress);
    /// <summary>The card as an Agent sees it: names stated up front, since host text calls the pet 桌宠 and the user 用户.</summary>
    internal string RenderAgentCard(string card) => $"你的自称是“{SelfName}”，称呼用户为“{UserAddress}”；宿主说明中的“桌宠”指你，“用户”指{UserAddress}，说话时只用这两个名字。\n" + (CustomPersona ? card.Replace("{{自称}}", SelfName).Replace("{{称呼}}", UserAddress) : Render(card));
    // Old UI/animation helpers use this internal alias. Legacy MCP settings do not turn on a new CLI connection.
    [JsonIgnore] public bool McpEnabled { get => AgentEnabled; set => AgentEnabled = value; }
    public bool PuppetMode { get; set; }
    [JsonIgnore] public bool McpChatEnabled { get => AgentEnabled; set { } }
    [JsonIgnore] public bool McpWakeEnabled { get => false; set { } }
    [JsonIgnore] public bool McpWakeOnText { get => true; set { } }
    [JsonIgnore] public bool McpWakeOnClick { get => AgentRespondToClick; set => AgentRespondToClick = value; }
    [JsonIgnore] public bool McpWakeOnDrag { get => AgentRespondToDrag; set => AgentRespondToDrag = value; }
    public string WeatherRegionCode { get; set; } = CompanionRegions.DefaultCode;
    public double Scale { get; set; } = 1;
    public double BubbleScale { get; set; } = 1;
    public int SpeechMinMinutes { get; set; } = 10;
    internal static readonly (int Min, int Max)[] SpeechRanges = [(2, 3), (3, 5), (5, 8), (10, 16), (15, 23), (20, 30)];
    internal int SpeechRangeIndex => Array.FindIndex(SpeechRanges, r => r.Min == NormalizeSpeechMinimum(SpeechMinMinutes));
    internal static int NormalizeSpeechMinimum(int value) => value switch
    {
        2 or 3 or 5 or 10 or 15 or 20 => value,
        <= 2 => 2,
        <= 4 => 3,
        <= 6 => 5,
        <= 12 => 10,
        <= 17 => 15,
        _ => 20
    };
    internal TimeSpan NextSpeechDelay(Random random)
    {
        var range = SpeechRanges[SpeechRangeIndex];
        return TimeSpan.FromMinutes(range.Min + random.NextDouble() * (range.Max - range.Min));
    }
    public int BubbleDurationIndex { get; set; } = 3;
    public int AnimationIntervalSeconds { get; set; } = 40;
    public int BreakfastHour { get; set; } = 8;
    public int LunchHour { get; set; } = 12;
    public int DinnerHour { get; set; } = 18;
    public string? LastBrushDate { get; set; }

    internal static readonly int[] BubbleDurations =
    {
        5,
        10,
        15,
        30,
        60,
        120,
        180,
        0
    };
    internal static readonly string[] BubbleDurationLabels =
    {
        "5秒",
        "10秒",
        "15秒",
        "30秒",
        "1分钟",
        "2分钟",
        "3分钟",
        "直至下一句"
    };
    public double? Left { get; set; }
    public double? Top { get; set; }

    public static CompanionPreferences Read()
    {
        foreach (var p in new[]
        {
            "preferences.json",
            "preferences.json.bak"
        }

        )
            try
            {
                var s = JsonSerializer.Deserialize<CompanionPreferences>(File.ReadAllText(p));
                if (s != null)
                {
#if COMPANION_SAFE
                    s.McpEnabled = false;
                    s.PuppetMode = false;
                    s.McpChatEnabled = false;
                    s.McpWakeEnabled = false;
                    s.AgentDailySpeech = false;
#endif
                    if (!s.McpEnabled) s.PuppetMode = false;
                    s.Scale = double.IsFinite(s.Scale) ? Math.Clamp(s.Scale, .5, 2.0) : 1;
                    if (s.Left.HasValue && !double.IsFinite(s.Left.Value)) s.Left = null;
                    if (s.Top.HasValue && !double.IsFinite(s.Top.Value)) s.Top = null;
                    s.BubbleScale = double.IsFinite(s.BubbleScale) ? Math.Clamp(s.BubbleScale, .5, 2.0) : 1;
                    s.AnimationIntervalSeconds = Math.Clamp(s.AnimationIntervalSeconds, 30, 300);
#if !COMPANION_MAC
                    s.BedMinute = Math.Clamp(s.BedMinute, 0, 1439);
                    s.WakeMinute = Math.Clamp(s.WakeMinute, 0, 1439);
#endif
                    s.BreakfastHour = Math.Clamp(s.BreakfastHour, 0, 23);
                    s.LunchHour = Math.Clamp(s.LunchHour, 0, 23);
                    s.DinnerHour = Math.Clamp(s.DinnerHour, 0, 23);
                    s.SpeechMinMinutes = NormalizeSpeechMinimum(s.SpeechMinMinutes);
                    s.BubbleDurationIndex = Math.Clamp(s.BubbleDurationIndex, 0, BubbleDurations.Length - 1);
                    s.WeatherRegionCode = CompanionRegions.District(s.WeatherRegionCode).Code;
                    s.SelfName = NormalizeName(s.SelfName, DefaultSelfName);
                    s.UserAddress = NormalizeName(s.UserAddress, DefaultUserAddress);
                    return s;
                }
            }
            catch
            {
            }

        return new();
    }

    public void Save()
    {
        var t = "preferences.json.tmp";
        File.WriteAllText(t, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        if (File.Exists("preferences.json"))
            File.Replace(t, "preferences.json", "preferences.json.bak");
        else
            File.Move(t, "preferences.json");
    }
}
