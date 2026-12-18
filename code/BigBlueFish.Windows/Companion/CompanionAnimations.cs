using System;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BigBlueFish.Windows;
public partial class MainWindow
{
    private CompanionAnimationPolicy animationPolicy = null!;
    private CompanionVideoPlayer? videoPlayer;
    private Image? videoImage;
    private string animationPhase = "Startup";
    private CompanionAnimationRule? movementRule;
    private Point movementOrigin;
    private double movementEnd, movementStart;
    private bool movementMirrored;
    private bool exitAnimation, exitReady;
    private bool greetingNoticeActive;
    private int consecutiveAnimationFailures;
    private long animationRevision;
    private System.Windows.Threading.DispatcherTimer? animationRetry;
    private string WelcomeText(DateTime now)
    {
        string period = now.Hour switch { >= 5 and < 11 => "早上", >= 11 and < 14 => "中午", >= 14 and < 18 => "下午", _ => "晚上" };
        return $"主人{period}好，鱼鱼给主人请安啦~"; // ShowCompanionNotice fills in the names
    }
    private const string FarewellText = "主人再见~鱼鱼喜欢主人哦";
    private void ShowGreetingNotice(string text)
    {
        ShowCompanionNotice(text);
        greetingNoticeActive = true;
        bubbleUntil = DateTime.MaxValue;
    }
    private void EndGreetingNotice()
    {
        if (!greetingNoticeActive) return;
        greetingNoticeActive = false;
        if (!bubbleIsModelReply) { speech.Cancel(); bubble.Visibility = Visibility.Collapsed; }
    }
    private static string AnimationDirectory => Path.Combine(AppContext.BaseDirectory, "assets", "fish");
    internal Rect CompanionVisibleBounds => new(
        (Width - SpriteSize * 640 / 360) / 2 + SpriteSize * 208 / 360,
        Height - SpriteSize + SpriteSize * 58 / 360,
        SpriteSize * 220 / 360, SpriteSize * 278 / 360);

    private void StartVideoAnimations()
    {
        animationPolicy = CompanionAnimationPolicy.Load(AnimationDirectory);
        videoImage = new CompanionSpriteImage { Width = SpriteSize * 640 / 360, Height = SpriteSize,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Stretch = Stretch.Fill };
        companionLayout.Children.Insert(0, videoImage);
        videoPlayer = new(videoImage);
        videoPlayer.Failed += error =>
        {
            DiagnosticLog.Write(DiagnosticEvent.AnimationFailed, state: "failed", action: currentAction);
            if (exitAnimation) { exitReady = true; base.Close(); return; }
            if (++consecutiveAnimationFailures < 3 && !companionClosed)
            {
                animationRetry?.Stop();
                long failedRevision = animationRevision;
                var retry = animationRetry = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
                retry.Tick += (_, _) =>
                {
                    retry.Stop();
                    if (ReferenceEquals(animationRetry, retry)) animationRetry = null;
                    if (failedRevision == animationRevision && !companionClosed && !exitAnimation && companionReady) PlayIdle();
                };
                retry.Start();
                return;
            }
            companionReady = false;
            ShowCompanionNotice("动画未能播放，请检查动画组件是否完整。");
        };
        videoPlayer.FramePresented += seconds =>
        {
            if (videoPlayer.Frames >= 60 && seconds - videoPlayer.StartSeconds >= 1) consecutiveAnimationFailures = 0;
            MoveWithAnimation(seconds);
        };
        companionReady = true;
        UpdateRoutine(true);
        if (!sleeping)
        {
            if (PuppetActive) PlayAnimation(animationPolicy.Find("待机呼吸休闲"), "PuppetIdle");
            else { PlayAnimation(animationPolicy.Find("女仆屈膝礼仪"), "Startup"); ShowGreetingNotice(WelcomeText(DateTime.Now)); }
        }
        File.WriteAllText("ready.status", "ready");
    }
    private CompanionAnimationContext AnimationContext() => new(DateTime.Now,
        WorkRecognitionEnabled: false, BreakfastHour: preferences.BreakfastHour,
        LunchHour: preferences.LunchHour, DinnerHour: preferences.DinnerHour);
    private volatile bool sleeping;
#if !COMPANION_MAC
    private void PlaySpecial(string action, string stage)
    {
        CancelMovement();
        PlayAnimation(new CompanionAnimationRule { Id = action, File = action + ".webm" }, stage);
    }

    private void ChangeOutfit()
    {
        if (!companionReady || exitAnimation || companionClosed) return;
        PlaySpecial(preferences.WinterOutfit ? "常服转冬装" : "冬装转常服", "ChangeOutfit");
    }

    private void ManualSleep(bool value)
    {
        preferences.OverrideSleep(value, DateTime.Now);
        SaveCompanion();
        UpdateRoutine();
    }

    private void UpdateRoutine(bool startup = false)
    {
        if (!companionReady || exitAnimation || companionClosed) return;
        var local = DateTime.Now;
        bool want = preferences.ShouldSleep(local);
        if (preferences.SleepOverride.HasValue && local >= preferences.OverrideUntil)
        {
            preferences.SleepOverride = null;
            SaveCompanion();
        }
        if (preferences.AutoWinter && (startup || !sleeping && !dragging && animationPhase != "Wake"))
        {
            bool before = preferences.WinterOutfit;
            if (preferences.ApplySeason(local))
            {
                SaveCompanion();
                if (!startup && before != preferences.WinterOutfit && !want) ChangeOutfit();
            }
        }
        if (sleeping != want)
        {
            sleeping = want;
            if (want)
            {
                if (startup) PlaySpecial("熟睡", "Sleep");
                else PlaySpecial("入睡", "Bedtime");
            }
            else
            {
                nextAction = DateTime.UtcNow.AddSeconds(preferences.AnimationIntervalSeconds);
                nextSpeech = DateTime.UtcNow.Add(preferences.NextSpeechDelay(companionRandom));
                nextWarmup = DateTime.MinValue;
                PlaySpecial("起床", "Wake");
            }
        }
        if (sleeping && !brain.Busy && brain.RunnerPid != null) brain.Stop();
    }
#else
    private void UpdateRoutine(bool startup = false) { }
#endif
    private void PlayAnimation(CompanionAnimationRule rule, string phase, bool mirror = false)
    {
        if (!companionReady || companionClosed) return;
        if (sleeping && phase is not ("Bedtime" or "Sleep" or "Exit" or "ChangeOutfit")) return;
        animationRetry?.Stop(); animationRetry = null;
        animationRevision++;
        if (phase is not ("Startup" or "Exit")) EndGreetingNotice();
        DiagnosticLog.Write(DiagnosticEvent.AnimationStarted, kind: phase, action: rule.Id);
        currentAction = rule.Id; animationPhase = phase;
        bool suspendedDrag = phase == "Drag";
        videoPlayer!.ForceSoftware = preferences.SoftwareVideo;
        videoPlayer.Play(Path.Combine(AnimationDirectory, preferences.AnimationFile(rule.File)), mirror, AnimationFinished,
            startSeconds: suspendedDrag ? 1.5 : 0, endSeconds: suspendedDrag ? 6 : null,
            playbackRate: rule.Pool == "Greeting" ? 1.5 : 1);
    }
    private void PlayIdle()
    {
        if (sleeping) { PlaySpecial("熟睡", "Sleep"); return; }
        if (PuppetActive) PlayAnimation(animationPolicy.Find("待机呼吸休闲"), "PuppetIdle");
        else PlayAnimation(animationPolicy.Choose("Idle", AnimationContext(), companionRandom), "Idle");
    }
    private void AnimationFinished()
    {
        DiagnosticLog.Write(DiagnosticEvent.AnimationCompleted, kind: animationPhase, action: currentAction);
        if (companionClosed) return;
        if (exitAnimation) { exitReady = true; base.Close(); return; }
        if (sleeping) { PlayIdle(); return; }
        if (animationPhase is "ChangeOutfit" or "Wake") { PlayIdle(); return; }
        if (!dragging && !hiddenByUser && !fullscreenHidden && PlayQueuedMcpAction()) return;
        if (PuppetActive) { PlayAnimation(animationPolicy.Find("待机呼吸休闲"), "PuppetIdle"); return; }
        if (animationPhase == "Drag") return; // Hold the final suspended pose until mouse release.
        if (animationPhase == "Outbound" && movementRule != null)
        {
            Left = movementEnd;
            PlayAnimation(animationPolicy.Choose("Idle", AnimationContext(), companionRandom), "BetweenMoves");
            return;
        }
        if (animationPhase == "BetweenMoves" && movementRule != null)
        {
            movementStart = Left; movementEnd = movementOrigin.X;
            PlayAnimation(movementRule, "Return", !movementMirrored);
            return;
        }
        if (animationPhase == "Return") { Left = movementOrigin.X; movementRule = null; anchor = new(Left, Top); }
        if (animationPhase == "Startup")
        {
            EndGreetingNotice();
            nextAction = DateTime.UtcNow.AddSeconds(preferences.AnimationIntervalSeconds);
        }
        AnimationBoundary();
    }
    private void AnimationBoundary()
    {
        if (PuppetActive) { PlayAnimation(animationPolicy.Find("待机呼吸休闲"), "PuppetIdle"); return; }
        if (exitAnimation || dragging || hiddenByUser || fullscreenHidden || companionSettings != null) { PlayIdle(); return; }
        var local = DateTime.Now;
        var date = local.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        if (local.Hour == 23 && preferences.LastBrushDate != date)
        {
            preferences.LastBrushDate = date;
            SaveCompanion();
            PlayAnimation(animationPolicy.Find("晨间刷牙"), "Daily");
            return;
        }
        if (DateTime.UtcNow >= nextAction)
        {
            nextAction = DateTime.UtcNow.AddSeconds(preferences.AnimationIntervalSeconds);
            var rule = animationPolicy.Choose("Event", AnimationContext(), companionRandom);
            StartAnimationEvent(rule);
            return;
        }
        PlayIdle();
    }
    private void StartAnimationEvent(CompanionAnimationRule rule)
    {
        if (rule.MoveKind != null)
        {
            movementRule = rule; movementOrigin = new(Left, Top); movementStart = Left;
            // Pick a nearby destination using the visible body bounds, then restore the origin.
            Left -= 70 * preferences.Scale; ClampCompanion(); movementEnd = Left;
            if (Math.Abs(movementEnd - movementStart) < 15)
            { Left = movementStart + 70 * preferences.Scale; ClampCompanion(); movementEnd = Left; }
            Left = movementStart; movementMirrored = movementEnd > movementStart;
            PlayAnimation(rule, "Outbound", movementMirrored);
        }
        else PlayAnimation(rule, "Event");
    }
    private void MoveWithAnimation(double seconds)
    {
        if (movementRule == null || animationPhase is not ("Outbound" or "Return")) return;
        double lead = movementRule.MoveKind == "Run" ? 1.75 : 2;
        double tail = movementRule.MoveKind == "Run" ? 4.8 : 2;
        var fraction = Math.Clamp((seconds - lead) / (10 - lead - tail), 0, 1);
        Left = movementStart + (movementEnd - movementStart) * fraction;
    }
    private void CancelMovement() { movementRule = null; anchor = new(Left, Top); }
    private void ClickAnimation()
    {
        if (sleeping || animationPhase is "ChangeOutfit" or "Wake" || PuppetActive || !companionReady || exitAnimation) return;
        CancelMovement();
        PlayAnimation(animationPolicy.Choose("Click", AnimationContext(), companionRandom), "Click");
    }
    private void FinishDragAnimation()
    {
        if (sleeping || animationPhase is "ChangeOutfit" or "Wake" || PuppetActive) return;
        CancelMovement();
        if (companionReady && !exitAnimation)
        {
            if (!PlayQueuedMcpAction())
                if (PuppetActive) PlayAnimation(animationPolicy.Find("待机呼吸休闲"), "PuppetIdle"); else PlayIdle();
        }
    }
    private void CompanionClosing(object? sender, CancelEventArgs e)
    {
        if (companionClosed) return;
        if (PuppetActive || exitReady || !companionReady) { modelInstaller?.RequestClose(); updateWindow?.RequestClose(); return; }
        e.Cancel = true;
        if (exitAnimation) return;
        exitAnimation = true; CancelMovement();
        modelInstaller?.RequestClose();
        updateWindow?.RequestClose();
        speechRequestVersion++;
        dragging = false; ReleaseMouseCapture();
        companionSettings?.Close();
        brain.CancelGeneration(); EndModelSpeech();
        hiddenByUser = false; fullscreenHidden = false;
        // WPF is still inside Closing even when cancellation has been requested.
        // Defer showing a hidden pet until that event has returned.
        if (!IsVisible) Dispatcher.BeginInvoke(() => { if (!companionClosed && !exitReady) Show(); });
        videoPlayer!.Paused = false;
        PlayAnimation(animationPolicy.Find("女仆屈膝礼仪"), "Exit");
        ShowGreetingNotice(FarewellText);
    }
}
