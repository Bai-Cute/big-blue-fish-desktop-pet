using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using BigBlueFish.Agent;
using BigBlueFish.Control;
using BigBlueFish.Diagnostics;

if (args.Contains("--fixture-login")) { File.WriteAllText("fixture-terminal-authenticated", Environment.GetEnvironmentVariable("FISH_LOGIN_TEST") ?? "missing"); return; }
if (args.Contains("--fixture")) { await Fixture.Run(); return; }
if (args.Length >= 5 && args[0] == "--speech-alignment") { Environment.ExitCode = await SpeechAlignmentProbe.Run(args[1], args[2], args[3], args[4]); return; }
if (args.Length >= 3 && args[0] == "--auth-inventory")
{
    var harness = HarnessCatalog.Get(args[1]); var adapters = new AgentAdapterStore(args[2]);
    string executable = adapters.FindExecutable(harness) ?? throw new IOException("CLI not installed");
    var command = await adapters.Resolve(harness, executable, CancellationToken.None, Console.WriteLine);
    var start = AgentProcess.StartInfo(command.Path, command.Arguments, Path.GetFullPath(".work"));
    if (harness.Id == "codex") start.Environment["CODEX_PATH"] = executable;
    await using var client = new AcpConnection(start, (_, _) => Task.FromResult<string?>(null));
    await client.Initialize(CancellationToken.None);
    Console.WriteLine(JsonSerializer.Serialize(new {harness = harness.Id, agent = client.AgentName, version = client.AgentVersion, methods = client.AuthenticationMethods}));
    return;
}
if (args.Length >= 3 && args[0] == "--probe") { Environment.ExitCode = await LiveProbe.Run(args[1], args[2], args.Contains("--prompt"), args.Contains("--configure"), args.Contains("--wakeup")); return; }
if (args.Length >= 2 && args[0] == "--dsh-desktop") { Environment.ExitCode = await DshDesktopProbe.Run(args[1]); return; }
int passed = 0;
void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL " + label); passed++; Console.WriteLine("PASS " + label); }
async Task Until(Func<bool> predicate, string label, int seconds = 30)
{
    var limit = DateTime.UtcNow.AddSeconds(seconds);
    while (!predicate() && DateTime.UtcNow < limit) await Task.Delay(30);
    Check(predicate(), label);
}
string root = Path.GetFullPath(args.FirstOrDefault(a => !a.StartsWith("--")) ?? Path.Combine(".work", "agent-verification-" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
WorkspaceVerification.Run(Path.Combine(root, "workspace-rules"), Check);
Check(HarnessCatalog.All.Count == 22 && HarnessCatalog.All.Select(x => x.Id).Distinct().Count() == 22, "22 distinct selected harnesses");
var desktopHarness = HarnessCatalog.Get("dsh-desktop");
Check(desktopHarness.Arguments.SequenceEqual(["--profile", "acp"]) && desktopHarness.Commands.Length == 0
    && desktopHarness.DesktopBundle == "dsh/node_modules/@deepseek-ai/dsh/lib/bin.js", "desktop DSH launches the CLI bundled in its own app");
string desktopExecutable = Path.Combine(root, OperatingSystem.IsWindows() ? "DeepSeek Harness.exe" : "DeepSeek Harness");
var desktopArguments = HarnessDesktopLocator.Arguments(desktopExecutable, desktopHarness.DesktopBundle!, ["--profile", "acp"]);
Check(desktopArguments.Length == 3 && desktopArguments[0] == HarnessDesktopLocator.BundlePath(desktopExecutable, desktopHarness.DesktopBundle!)
    && desktopArguments[0].EndsWith(Path.Combine("app.asar", "dsh", "node_modules", "@deepseek-ai", "dsh", "lib", "bin.js"))
    && desktopArguments[1] == "--profile" && desktopArguments[2] == "acp", "desktop launch passes the bundled entry script before the ACP arguments");
Check(!HarnessDesktopLocator.TryValidate(desktopExecutable, desktopHarness.DesktopBundle!, out _), "an app without desktop-runtime.json is not accepted");
string fakeDesktop = Path.Combine(root, "fake-desktop");
string fakeExecutable = Path.Combine(fakeDesktop, "DeepSeek Harness" + (OperatingSystem.IsWindows() ? ".exe" : ""));
string fakeArchive = Path.Combine(HarnessDesktopLocator.ResourcesDirectory(fakeExecutable), "app.asar");
Directory.CreateDirectory(Path.GetDirectoryName(fakeArchive)!);
Check(!HarnessDesktopLocator.TryValidate(fakeExecutable, desktopHarness.DesktopBundle!, out _), "a desktop app without app.asar is not accepted");
WriteAsar(fakeArchive, "dsh/desktop-runtime.json");
Check(!HarnessDesktopLocator.TryValidate(fakeExecutable, desktopHarness.DesktopBundle!, out string? noHarness) && noHarness != null, "an asar without the harness packages is rejected");
WriteAsar(fakeArchive, "dsh/desktop-runtime.json", "dsh/node_modules/@deepseek-ai/dsh/package.json");
Check(!HarnessDesktopLocator.TryValidate(fakeExecutable, desktopHarness.DesktopBundle!, out string? noBridge)
    && noBridge != null && noBridge.Contains("ACP"), "a desktop app without the ACP bundle is reported as too old");
WriteAsar(fakeArchive, "dsh/desktop-runtime.json", "dsh/node_modules/@deepseek-ai/dsh/package.json", "dsh/node_modules/@deepseek-ai/dsh-acp-app/package.json");
Check(!HarnessDesktopLocator.TryValidate(fakeExecutable, desktopHarness.DesktopBundle!, out string? noEntry)
    && noEntry != null && noEntry.Contains("入口"), "an asar without the bundled CLI entry is rejected as incomplete");
WriteAsar(fakeArchive, "dsh/desktop-runtime.json", "dsh/node_modules/@deepseek-ai/dsh/package.json", "dsh/node_modules/@deepseek-ai/dsh-acp-app/package.json", desktopHarness.DesktopBundle!);
Check(HarnessDesktopLocator.TryValidate(fakeExecutable, desktopHarness.DesktopBundle!, out string? accepted) && accepted == null, "a complete desktop archive is accepted");
foreach (string malformed in new[] { "[]", "{\"files\":{\"dsh\":[]}}", "{\"files\":{\"dsh\":{\"files\":{\"desktop-runtime.json\":{\"size\":-1}}}}}" })
{
    byte[] json = Encoding.UTF8.GetBytes(malformed);
    using (var writer = new BinaryWriter(File.Create(fakeArchive)))
    { writer.Write(4u); writer.Write((uint)(json.Length + 8)); writer.Write((uint)(json.Length + 4)); writer.Write((uint)json.Length); writer.Write(json); }
    Check(!HarnessDesktopLocator.TryValidate(fakeExecutable, desktopHarness.DesktopBundle!, out _), "malformed desktop ASAR structure degrades to not detected without throwing");
}
Check(HarnessCatalog.Get("kimi").Arguments.SequenceEqual(["acp"]), "Kimi native ACP launch");
Check(HarnessCatalog.Get("codex").AdapterPackage != null && HarnessCatalog.Get("claude").AdapterPackage != null && HarnessCatalog.Get("pi").AdapterPackage != null, "three explicit ACP adapters");
Check(HarnessCatalog.FindExecutable("fish-no-such-cli", root) == null, "missing CLI is not invented");
var legacyAuth = AgentAuthenticationMethod.Parse(JsonSerializer.SerializeToElement(new {authMethods = new[] {new {id="login",name="Kimi login",_meta=new Dictionary<string,object>{["terminal-auth"]=new {command="untrusted-command",args=new[]{"login"},env=new Dictionary<string,string>(),type="terminal"}}}}}), true);
Check(legacyAuth.Length == 1 && legacyAuth[0].Type == "terminal" && legacyAuth[0].ReplaceArguments && legacyAuth[0].Arguments.SequenceEqual(["login"]), "Kimi legacy terminal-auth normalized without adopting server command");
Check(AgentAuthenticationMethod.Parse(JsonSerializer.SerializeToElement(new {authMethods = new[] {new {id="login",type="terminal"}}}), false).Length == 0, "terminal authentication omitted where interactive terminal cannot be provided");
Check(new AcpException(JsonSerializer.SerializeToElement(new {code=-32603,message="Session expired",data=new {errorKind="authentication_failed"}})).AuthenticationRequired
    && !new AcpException(JsonSerializer.SerializeToElement(new {code=-32603,message="Session expired",data=new {errorKind="authentication_failed"}})).SessionMissing, "structured expired authentication never mistaken for a missing conversation");
var skills = new AgentSkillStore(Path.Combine(root, "skill-test"), HarnessCatalog.Get("claude")); skills.Install();
Check(File.Exists(skills.SkillPath) && File.ReadAllText(skills.SkillPath).Contains("name: big-blue-fish"), "actual workspace skill installed");
Check(skills.DirectoryPath.Contains(".claude"), "Claude skill uses project discovery directory");
// The newer copy wins; on a fast runner both writes can land in the same file-time tick.
File.SetLastWriteTimeUtc(skills.SharedPersonaPath, DateTime.UtcNow.AddMinutes(-1));
AtomicText.Write(skills.PersonaPath, "user persona"); skills.Install();
Check(File.ReadAllText(skills.PersonaPath) == "user persona", "user persona preserved on repeated install");
var jobsRoot = Path.Combine(root, "jobs"); var jobs = new AgentWakeups(jobsRoot);
var now = new DateTimeOffset(2026, 10, 30, 12, 0, 0, TimeSpan.FromHours(8));
var one = jobs.Schedule("kimi", "one", "care", 30, null, null, now);
var repeated = jobs.Schedule("kimi", "one", "care again", 60, 60, "repeat", now);
Check(jobs.PeekDue("kimi", "one", now.AddSeconds(29)).Length == 0, "reservation not early");
Check(jobs.PeekDue("kimi", "two", now.AddHours(2)).Length == 0, "reservations isolated by conversation");
Check(jobs.PeekDue("qwen", "one", now.AddHours(2)).Length == 0, "reservations isolated by harness");
jobs.Acknowledge(one, now.AddSeconds(30));
Check(jobs.List("kimi", "one").All(x => x.Id != one.Id), "one-shot delivered once");
jobs.Acknowledge(repeated, now.AddHours(8));
Check(jobs.List("kimi", "one").Single().Due == now.AddHours(8).AddSeconds(60), "sleep coalesces missed intervals without catch-up burst");
Check(new AgentWakeups(jobsRoot).List("kimi", "one").Length == 1, "reservation persists across host reconstruction");
bool bad = false; try { jobs.Schedule("kimi", "one", "x", 0, null, null, now); } catch (ArgumentException) { bad = true; }
Check(bad, "zero-delay runaway scheduling rejected");
jobs.Clear("kimi"); Check(jobs.List("kimi", "one").Length == 0, "daily-care disable can clear reservations");

string fixtureExe = Environment.ProcessPath!;
if (Path.GetFileNameWithoutExtension(fixtureExe) == "dotnet") throw new Exception("Run the generated apphost for process tests.");
string shimDirectory = Path.Combine(root, "shims"); Directory.CreateDirectory(shimDirectory);
string wrapper = Path.Combine(shimDirectory, OperatingSystem.IsWindows() ? "opencode.cmd" : "opencode");
AtomicText.Write(Path.Combine(shimDirectory, "fixture.cjs"), "require('child_process').spawn(" + JsonSerializer.Serialize(fixtureExe) + ",['--fixture',...process.argv.slice(2)],{stdio:'inherit'}).on('exit',c=>process.exit(c??1));");
AtomicText.Write(wrapper, OperatingSystem.IsWindows() ? "@echo off\r\nnode \"%~dp0\\fixture.cjs\" %*\r\n" : "#!/bin/sh\nexec \"" + fixtureExe + "\" --fixture\n");
if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
foreach (string raw in new[]{"null","false","[]","42","\"error\"","{\"code\":\"x\",\"message\":42}"})
{
    using var doc = JsonDocument.Parse(raw);
    Check(new AcpException(doc.RootElement).Code == -32603, "non-standard ACP error " + raw);
}
if (OperatingSystem.IsWindows())
{
    Check(HarnessCatalog.FindExecutable(Path.Combine(shimDirectory, "opencode")) == wrapper, "absolute path without extension");
    var probe = Path.Combine(shimDirectory,"probe.cmd");
    AtomicText.Write(probe, "@echo off\r\nendLocal & goto #_undefined_# 2>NUL || title %COMSPEC% & \"%_prog%\" \"%dp0%\\fixture.cjs\" %*\r\n");
    Check(AgentProcess.StartInfo(probe, [], shimDirectory).ArgumentList.FirstOrDefault() == Path.Combine(shimDirectory,"fixture.cjs"), "npm variable shim");
    AtomicText.Write(probe, "@echo off\r\nother.exe \"%~dp0\\fixture.cjs\" %*\r\n");
    Check(AgentProcess.StartInfo(probe, [], shimDirectory).ArgumentList.Count == 0, "non-node launcher retained");
}
var oldPath = Environment.GetEnvironmentVariable("PATH");
Environment.SetEnvironmentVariable("PATH", shimDirectory + Path.PathSeparator + oldPath);
string pipe = "BigBlueFish.AgentVerification." + Guid.NewGuid().ToString("N");
string fakeBridge = Path.Combine(root, "bridge-placeholder"); File.WriteAllText(fakeBridge, "fixture uses the configured pipe directly");
AgentCoordinator? host = null;
var said = new List<string>(); int permissions = 0, authentications = 0;
using var server = new ControlServer((name, values, token) => {
    if (name == "say") { host?.MarkSpoken(); lock (said) said.Add(values.GetProperty("text").GetString()!); return Task.FromResult(ControlTools.Text(new { displayed = true })); }
    if (name == "say_next") return Task.FromResult(ControlTools.Text(new { pending = true }));
    return Task.FromResult(ControlTools.Text(host!.ExecuteTool(name, values)));
}, pipe);
try
{
    host = new AgentCoordinator(Path.Combine(root, "host"), fakeBridge, pipe, (request, token) => {
        if (request.Kind == "authentication")
        {
            authentications++; Check(request.Options.Count == 1 && request.Options[0].Id is "oauth-personal" or "terminal-login", "only supported advertised authentication method offered");
            if (File.Exists(Path.Combine(host!.Workspaces.Current, "fixture-auth-cancel"))) return Task.FromResult<string?>(null);
            return Task.FromResult<string?>(request.Options[0].Id);
        }
        permissions++; return Task.FromResult<string?>(request.Options.First(x => x.Kind == "allow_once").Id);
    }, Path.Combine(root, "workspace"));
    host.Changed += () => Console.WriteLine("STATE " + host.Status + " " + host.Detail);
    host.Configure("opencode", new(true, false, false));
    await Until(() => host.Connected, "ACP initialize + session/new from actual subprocess");
    string firstSession = host.SessionId;
    int OwnedPid()
    {
        var connection = typeof(AgentCoordinator).GetField("connection", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(host)!;
        return ((Process)typeof(AcpConnection).GetField("process", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(connection)!).Id;
    }
    bool Gone(int pid) { try { using var p = Process.GetProcessById(pid); return p.HasExited; } catch (ArgumentException) { return true; } }
    using (var unrelated = Process.Start(AgentProcess.StartInfo(Environment.ProcessPath!, ["--fixture"], root))!)
    {
        try
        {
            Check(host.SendUser("wait"), "power test starts a real ACP turn");
            await Until(() => host.Busy, "power test has an active turn");
            Check(host.SendUser("queued before power pause"), "power test queues a second request");
            int ownedPid = OwnedPid();
            host.SetPowerPaused(true);
            await Until(() => Gone(ownedPid) && !host.Busy, "power pause closes the fish-owned process and active turn");
            Check(!unrelated.HasExited, "power pause preserves separately started user Agent process");
            Check(!host.SendUser("blocked") && !host.ManualSpeech(false) && !host.ManualSpeech(true) && !host.Reconnect() && !host.NewConversation(), "power pause blocks dialogue, tests, weather and reconnect");
            host.Tick(DateTimeOffset.Now.AddHours(2), true); await Task.Delay(250);
            Check(host.PowerPaused && !host.Connected && said.Count == 0, "timer cannot reconnect or drain queued requests while power paused");
            host.SetPowerPaused(false);
            await Until(() => host.Connected && !host.Busy, "power restoration reconnects the owned Agent");
            Check(host.SessionId == firstSession && said.Count == 0, "power restoration preserves conversation and discards abandoned queue");
        }
        finally { if (!unrelated.HasExited) unrelated.Kill(entireProcessTree: true); }
    }
    Check(host.Configuration.Options.Length == 4, "Agent session exposes live model mode thought and boolean options");
    await host.SetConfiguration("model", "accurate");
    Check(host.CurrentModel == "accurate" && host.Configuration.Options.Single(o => o.Id == "thought").Choices.Length == 3, "model ACK updates dependent reasoning choices");
    await host.SetConfiguration("permission_flag", "true");
    Check(host.Configuration.Options.Single(o => o.Id == "permission_flag").CurrentValue == "true", "boolean configuration uses ACP boolean request");
    bool invalid = false; try { await host.SetConfiguration("model", "invented"); } catch (ArgumentException) { invalid = true; }
    Check(invalid && host.CurrentModel == "accurate", "invalid unadvertised model rejected without optimistic success");
    Check(File.Exists(host.Skills.SkillPath), "skill installed before session prompt");
    Check(host.SendUser("hello"), "user message accepted");
    await Until(() => said.Count == 1 && !host.Busy, "actual MCP say controls visible text path");
    Check(said[0] == "tool-only response", "ordinary assistant output never becomes say");
    await Until(() => server.Connections > 0, "ACP session configured internal MCP connection");
    Check(host.SendUser("permission"), "permission turn accepted");
    await Until(() => permissions == 1 && said.Count == 2 && !host.Busy, "permission JSON-RPC response completes tool turn");
    string pidFile = Path.Combine(host.Workspaces.Current, "fixture-pid");
    string beforeReconnectPid = File.ReadAllText(pidFile);
    host.Reconnect();
    await Until(() => host.Connected && host.SessionId == firstSession && !host.Busy && File.ReadAllText(pidFile) != beforeReconnectPid, "reconnect retains fish session");
    await Until(() => host.CurrentModel == "accurate" && host.Configuration.Options.Single(o => o.Id == "permission_flag").CurrentValue == "true", "fish-selected configuration reapplied over harness defaults after reconnect");
    await Task.Delay(250);
    Check(said.Count == 2, "replayed assistant history does not speak again");
    host.Configure("opencode", new(true, true, true));
    await Until(() => host.Wakeups.List("opencode", host.SessionId).Length == 1 && !host.Busy, "puppet plus daily care asks Agent to reserve wakeup");
    var reservation = host.Wakeups.List("opencode", host.SessionId).Single();
    host.Tick(reservation.Due.AddSeconds(1), true);
    // Host checks the real clock on dispatch, so replace the reservation with a deterministic due item for the integration turn.
    host.Wakeups.Clear();
    host.Wakeups.Schedule("opencode", host.SessionId, "test wake", 30, null, null, DateTimeOffset.Now.AddMinutes(-1));
    host.Tick(DateTimeOffset.Now, true);
    await Until(() => said.Count >= 3 && !host.Busy, "host clock starts a new ACP turn for reserved care");
    host.Configure("opencode", new(true, true, false));
    await Until(() => host.Wakeups.List("opencode", host.SessionId).Length == 1 && !host.Busy, "Agent timing remains enabled with local model as writer");
    int localRequests = 0; host.LocalSpeechRequested = _ => { localRequests++; return Task.CompletedTask; };
    host.Wakeups.Clear();
    host.Wakeups.Schedule("opencode", host.SessionId, "local generation", 30, null, null, DateTimeOffset.Now.AddMinutes(-1));
    int repliesBeforeLocal = said.Count;
    host.Tick(DateTimeOffset.Now, true);
    await Until(() => localRequests == 1 && !host.Busy, "Agent reservation invokes host local-generation callback");
    Check(said.Count == repliesBeforeLocal, "local-writer wakeup does not request an Agent-authored reply");
    int before = said.Count;
    Check(!host.DailyCare(), "puppet-only mode never starts ordinary daily care");
    Check(!host.ManualSpeech(false), "local writer does not send manual test to Agent");
    host.Configure("opencode", new(true, false, true)); host.DailyCare();
    Check(host.Wakeups.List("opencode", host.SessionId).Length == 0, "returning timing to fish clears Agent reservations");
    await Until(() => said.Count > before && !host.Busy, "ordinary host daily rhythm can delegate to Agent");
    host.Configure("opencode", new(true, true, true));
    await Until(() => !host.Busy && host.Wakeups.List("opencode", host.SessionId).Length == 1, "Agent trigger mode ready for manual entry tests");
    host.SpeechBrief = (kind, _, _) => Task.FromResult(new AgentSpeechBrief("host brief for " + kind));
    int manualBefore = said.Count;
    Check(host.ManualSpeech(false), "manual Agent speech test accepted while automatic timing is controlled by Agent");
    await Until(() => said.Count == manualBefore + 1 && !host.Busy, "manual Agent speech test reaches say tool");
    Check(host.ManualSpeech(true, "verified weather context"), "manual Agent weather accepted while automatic timing is controlled by Agent");
    await Until(() => said.Count == manualBefore + 2 && !host.Busy, "manual Agent weather reaches say tool");
    Check(File.ReadAllText(Path.Combine(host.Workspaces.Current, "fixture-last-prompt.txt")).Contains("verified weather context"), "Agent weather event includes actual host weather context");
    Check(File.ReadAllText(Path.Combine(host.Workspaces.Current, "fixture-last-prompt.txt")).Contains("host brief for weather_request"), "Agent-written speech event carries the host speech brief");
    Check(!DiagnosticLog.ExportText().Contains("verified weather context") && !DiagnosticLog.ExportText().Contains("host brief for weather_request"), "actual Agent weather/persona exchange excludes all bodies from shareable diagnostics");
    Check(host.SendUser("brief check"), "user message accepted after speech brief");
    await Until(() => said.Count == manualBefore + 3 && !host.Busy, "user message completes after speech brief");
    Check(!File.ReadAllText(Path.Combine(host.Workspaces.Current, "fixture-last-prompt.txt")).Contains("host brief"), "user conversation does not receive the spontaneous speech brief");
    const string samplePng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jB9sAAAAASUVORK5CYII=";
    host.SpeechBrief = (kind, allowImages, _) => Task.FromResult(allowImages
        ? new AgentSpeechBrief("host visual brief", new("image/png", samplePng), "image")
        : new AgentSpeechBrief("host ocr fallback brief for " + kind, null, "ocr"));
    int visualBefore = said.Count;
    Check(host.ManualSpeech(false), "visual care accepted");
    await Until(() => said.Count == visualBefore + 1 && !host.Busy, "visual care completes through say");
    using (var visual = JsonDocument.Parse(File.ReadAllText(Path.Combine(host.Workspaces.Current, "fixture-last-prompt.json"))))
    {
        var prompt = visual.RootElement.GetProperty("prompt");
        Check(prompt.GetArrayLength() == 2 && prompt[1].GetProperty("type").GetString() == "image"
            && prompt[1].GetProperty("data").GetString() == samplePng && prompt[1].GetProperty("mimeType").GetString() == "image/png", "ACP receives the actual image content block without OCR substitution");
        Check(prompt[0].GetProperty("text").GetString()!.Contains("本轮要求可以安排"), "normal host instructions explain per-turn tone changes separately from observed material");
        Check(prompt[0].GetProperty("text").GetString()!.Contains("【当前人设卡 persona.md】"), "every event carries the shared persona card");
    }
    File.WriteAllText(Path.Combine(host.Workspaces.Current, "fixture-no-images"), ""); host.Reconnect();
    await Until(() => host.Connected && !host.SupportsImages && !host.Busy, "reconnect observes missing image capability");
    int fallbackBefore = said.Count;
    Check(host.ManualSpeech(false), "non-image Agent speech test degrades automatically");
    await Until(() => said.Count == fallbackBefore + 1 && !host.Busy, "non-image Agent completes speech test via text/OCR brief");
    using (var noImgDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(host.Workspaces.Current, "fixture-last-prompt.json"))))
    {
        var prompt = noImgDoc.RootElement.GetProperty("prompt");
        Check(prompt.GetArrayLength() == 1 && prompt[0].GetProperty("text").GetString()!.Contains("host ocr fallback brief for speech_test"), "missing image capability uses non-image brief without IOException");
    }
    host.SpeechBrief = (_, _, _) => Task.FromResult(new AgentSpeechBrief("forced visual brief", new("image/png", samplePng)));
    host.Wakeups.Clear();
    host.Wakeups.Schedule("opencode", host.SessionId, "dsh style wakeup", 30, null, null, DateTimeOffset.Now.AddMinutes(-1));
    host.Tick(DateTimeOffset.Now, true);
    await Until(() => said.Count == fallbackBefore + 2 && !host.Busy, "wakeup with forced image brief strips unsupported image and delivers event");
    File.Delete(Path.Combine(host.Workspaces.Current, "fixture-no-images")); host.Reconnect();
    await Until(() => host.Connected && host.SupportsImages && !host.Busy, "image capability restored");
    string promptWorkspace = host.Workspaces.Current, lastPrompt = Path.Combine(promptWorkspace, "fixture-last-prompt.txt");
    File.WriteAllText(Path.Combine(promptWorkspace, "fixture-system-prompt"), ""); host.Reconnect();
    await Until(() => host.Connected && host.SystemPromptActive && !host.Busy, "Agent advertising ACP systemPrompt receives the persona at session open");
    Check(File.ReadAllText(Path.Combine(promptWorkspace, "fixture-system-prompt.txt")).Contains("【当前人设卡 persona.md】"), "persona card sent as append-mode ACP system prompt");
    int systemBefore = said.Count; Check(host.SendUser("system prompt check"), "user message accepted with system prompt persona");
    await Until(() => said.Count == systemBefore + 1 && !host.Busy, "system prompt session completes a turn");
    Check(!File.ReadAllText(lastPrompt).Contains("【当前人设卡"), "per-turn card skipped while the system prompt carries the same persona");
    AtomicText.Write(host.Skills.SharedPersonaPath, "自称鲸鲸"); Check(host.SendUser("edited persona check"), "user message accepted after persona edit");
    await Until(() => said.Count == systemBefore + 2 && !host.Busy, "edited persona turn completes");
    Check(File.ReadAllText(lastPrompt).Contains("【当前人设卡") && File.ReadAllText(lastPrompt).Contains("自称鲸鲸"), "mid-session persona edit falls back to the per-turn card");
    File.WriteAllText(Path.Combine(promptWorkspace, "fixture-reject-system-prompt"), ""); host.Reconnect();
    await Until(() => File.Exists(Path.Combine(promptWorkspace, "fixture-system-prompt-rejected")) && host.Connected && !host.Busy, "refused system prompt still opens the session");
    Check(!host.SystemPromptActive && host.SendUser("refused prompt check"), "refused system prompt leaves per-turn fallback active");
    await Until(() => said.Count == systemBefore + 3 && !host.Busy, "refused system prompt session completes a turn");
    Check(File.ReadAllText(lastPrompt).Contains("自称鲸鲸"), "per-turn card carries the persona when the system prompt is refused");
    foreach (var flag in new[] { "fixture-system-prompt", "fixture-reject-system-prompt", "fixture-system-prompt-rejected" }) File.Delete(Path.Combine(promptWorkspace, flag));
    host.Reconnect(); await Until(() => host.Connected && !host.SystemPromptActive && host.SupportsImages && !host.Busy, "Agent without systemPrompt capability restored");
    AtomicText.Write(host.Skills.SharedPersonaPath, "你自称“{{自称}}”。"); host.PersonaRenderer = card => "你的自称是“鲸鲸”。\n" + card.Replace("{{自称}}", "鲸鲸");
    Check(host.SendUser("self name check"), "user message accepted after renderer change");
    await Until(() => said.Count == systemBefore + 4 && !host.Busy, "renderer turn completes");
    string namedCard = File.ReadAllText(lastPrompt); namedCard = namedCard[namedCard.IndexOf("【当前人设卡", StringComparison.Ordinal)..];
    Check(namedCard.Contains("你的自称是“鲸鲸”") && namedCard.Contains("你自称“鲸鲸”") && !namedCard.Contains("{{自称}}"), "host renderer fills the persona card the Agent receives");
    host.PersonaRenderer = card => card;
    File.WriteAllText(Path.Combine(host.Workspaces.Current, "fixture-reject-images"), "");
    host.SpeechBrief = (kind, allowImages, _) => Task.FromResult(allowImages
        ? new AgentSpeechBrief("host visual brief", new("image/png", samplePng), "image")
        : new AgentSpeechBrief("host retry fallback brief for " + kind, null, "ocr"));
    int rejectBefore = said.Count;
    Check(host.ManualSpeech(false), "runtime image-rejection fallback accepted");
    await Until(() => said.Count == rejectBefore + 1 && !host.Busy, "runtime image error retries with text/OCR brief and completes say");
    Check(File.ReadAllText(Path.Combine(host.Workspaces.Current, "fixture-last-prompt.txt")).Contains("host retry fallback brief for speech_test"), "runtime image rejection retried using non-image brief");
    File.Delete(Path.Combine(host.Workspaces.Current, "fixture-reject-images"));
    File.WriteAllText(Path.Combine(host.Workspaces.Current, "fixture-prompt-auth"), "");
    File.Delete(Path.Combine(host.Workspaces.Current, "fixture-prompt-auth-used"));
    File.WriteAllText(Path.Combine(host.Workspaces.Current, "fixture-reject-images"), "");
    int authImageBefore = said.Count;
    Check(host.ManualSpeech(false), "authentication followed by image rejection accepted");
    await Until(() => said.Count == authImageBefore + 1 && !host.Busy, "authentication recovery can still degrade rejected image and finish exactly once");
    File.Delete(Path.Combine(host.Workspaces.Current, "fixture-prompt-auth"));
    File.Delete(Path.Combine(host.Workspaces.Current, "fixture-reject-images"));
    string lastVisual = File.ReadAllText(Path.Combine(host.Workspaces.Current, "fixture-last-prompt.json"));
    var preparation = new TaskCompletionSource<AgentSpeechBrief>(TaskCreationOptions.RunContinuationsAsynchronously);
    host.SpeechBrief = (_, _, _) => preparation.Task;
    Check(host.ManualSpeech(false), "slow material preparation accepted");
    await Until(() => host.Busy && host.AwaitingSpeech, "preparing a screenshot activates loading status");
    host.Cancel(); await Until(() => !host.Busy && host.Status == "请求已取消", "material preparation is cancellable before prompt dispatch");
    preparation.SetResult(new("abandoned material", new("image/png", samplePng)));
    await Task.Delay(100);
    Check(File.ReadAllText(Path.Combine(host.Workspaces.Current, "fixture-last-prompt.json")) == lastVisual, "cancelled screenshot preparation never leaks into the next turn");
    host.SpeechBrief = (_, _, _) => throw new IOException("material fixture failure");
    Check(host.ManualSpeech(false), "failed material preparation accepted for validation");
    await Until(() => !host.Busy && host.Detail == "material fixture failure", "preparation failures are reported instead of swallowed");
    host.SpeechBrief = (kind, _, _) => Task.FromResult(new AgentSpeechBrief("host brief for " + kind));
    host.Configure("opencode", new(true, false, true));
    string previous = host.SessionId; host.NewConversation();
    await Until(() => host.Connected && host.SessionId != previous && !host.Busy, "new conversation receives different ID");
    string builtInId = host.SessionId;
    host.Configure("opencode", new(true, false, true), null, "custom");
    await Until(() => host.Connected && host.SessionId != builtInId && !host.Busy, "custom persona starts a separate conversation");
    string cardId = host.SessionId;
    host.Configure("opencode", new(true, false, true), "内置语气");
    await Until(() => host.Connected && host.SessionId == builtInId && !host.Busy, "built-in persona restores original conversation");
    Check(host.Skills.Persona() == "内置语气", "built-in mode ignores custom card");
    host.Configure("opencode", new(true, false, true), null, "custom");
    await Until(() => host.Connected && host.SessionId == cardId && !host.Busy, "custom persona restores its conversation");
    host.Configure("opencode", new(true, false, true));
    await Until(() => host.Connected && host.SessionId == builtInId && !host.Busy, "original conversation still intact");
    string home = host.Workspaces.Current; File.WriteAllText(Path.Combine(home, "office.txt"), "work persists");
    string savedHome = host.SessionId; string second = Path.Combine(root, "second-workspace"); Directory.CreateDirectory(second);
    File.WriteAllText(Path.Combine(second, "fixture-legacy.flag"), "");
    await host.OpenWorkspace(second); await Until(() => host.Connected && host.Skills.Workspace == second, "switch workspace reconnects using selected cwd");
    Check(host.Configuration.Options.All(o => o.Method != "session/set_config_option"), "legacy-only Agent produces compatibility selectors");
    await host.SetConfiguration("$legacy-mode", "code");
    Check(host.Configuration.Options.Single(o => o.Category == "mode").CurrentValue == "code", "legacy mode change acknowledged");
    await host.SetConfiguration("$legacy-mode", "ask");
    string configurationPath = Path.Combine(root, "host", "configuration", "opencode.json");
    string savedConfiguration = File.ReadAllText(configurationPath);
    File.WriteAllText(Path.Combine(second, "fixture-mode-override"), "");
    bool overrideReported = false;
    try { await host.SetConfiguration("$legacy-mode", "code"); }
    catch (InvalidOperationException error) { overrideReported = error.Message.Contains("本次选择未保存"); }
    Check(overrideReported, "Agent override is reported instead of treating the requested choice as applied");
    Check(host.Configuration.Options.Single(o => o.Category == "mode").CurrentValue == "ask", "Agent-reported mode takes precedence over requested value");
    Check(File.ReadAllText(configurationPath) == savedConfiguration, "unapplied choice preserves the previous saved configuration byte for byte");
    File.Delete(Path.Combine(second, "fixture-mode-override"));
    // A previous session may still report "ask" before the worker dequeues reconnect.
    string fixturePid = Path.Combine(second, "fixture-pid");
    string previousPid = File.ReadAllText(fixturePid);
    Check(host.Reconnect(), "reconnect queued");
    await Until(() => host.Connected && !host.Busy && host.Configuration.Options.Any(o => o.Category == "mode" && o.CurrentValue == "ask")
        && int.TryParse(File.ReadAllText(fixturePid), out var pid) && pid.ToString() != previousPid,
        "reconnect restores the last confirmed choice rather than the rejected request", 45);
    await host.SetConfiguration("$legacy-mode", "code");
    using (var restarted = new AgentCoordinator(Path.Combine(root, "host"), fakeBridge, pipe, (_, _) => Task.FromResult<string?>(null)))
    {
        restarted.Configure("opencode", new(true, false, false));
        await Until(() => restarted.Connected && !restarted.Busy && restarted.Configuration.Options.Any(o => o.Category == "mode" && o.CurrentValue == "code"), "a new coordinator restores confirmed settings from disk over harness defaults");
        string restoredSession = restarted.SessionId;
        restarted.NewConversation();
        await Until(() => restarted.Connected && restarted.SessionId != restoredSession && !restarted.Busy && restarted.Configuration.Options.Any(o => o.Category == "mode" && o.CurrentValue == "code"), "a fresh conversation reapplies confirmed settings without changing the saved choice");
    }
    await host.OpenWorkspace(home); await Until(() => host.Connected && host.SessionId == savedHome, "return to workspace restores its own conversation");
    Check(File.ReadAllText(Path.Combine(home, "office.txt")) == "work persists", "conversation and workspace switches preserve user project files");
    host.SendUser("wait"); await Until(() => host.Busy, "workspace-switch cancellation has an active turn");
    var pendingConfig = host.SetConfiguration("model", "fast");
    await host.OpenWorkspace(second); await Until(() => host.Connected && host.Skills.Workspace == second && !host.Busy, "switching workspaces cancels old running turn");
    await Until(() => pendingConfig.IsCanceled, "configuration queued for old workspace is cancelled rather than applied to new one");
    await host.OpenWorkspace(home); await Until(() => host.Connected && host.SessionId == savedHome, "workspace cancellation preserves restorable conversation binding");
    File.WriteAllText(Path.Combine(home, "fixture-missing-session"), ""); host.Reconnect();
    await Until(() => host.Connected && host.SessionId != savedHome, "missing old conversation automatically creates replacement");
    File.Delete(Path.Combine(home, "fixture-missing-session"));
    string replacement = host.SessionId; string savedText = File.ReadAllText(host.Workspaces.SessionPath("opencode"));
    File.WriteAllText(Path.Combine(home, "fixture-auth-error"), ""); host.Reconnect();
    await Until(() => host.Status.StartsWith("需要登录"), "restore authentication error shown distinctly");
    Check(File.ReadAllText(host.Workspaces.SessionPath("opencode")) == savedText, "restore auth failure preserves conversation record");
    File.Delete(Path.Combine(home, "fixture-auth-error")); host.Reconnect();
    await Until(() => host.Connected && host.SessionId == replacement, "login retry restores original conversation after auth failure");
    host.SendUser("wait"); await Until(() => host.Busy, "long turn started"); host.Cancel();
    await Until(() => !host.Busy, "cancellation releases request gate");
    host.SendUser("after cancel"); await Until(() => host.Connected && !host.Busy && said.Count > before + 1, "cancelled runner replaced and session resumes");
    string beforeClear = host.SessionId; await host.ClearWorkspace(home);
    await Until(() => host.Connected && host.SessionId != beforeClear, "clear restarts session after removing old conversation bindings");
    Check(!File.Exists(Path.Combine(home,"office.txt")) && File.Exists(host.Skills.SkillPath), "clear removes user work and prepares fresh operation skill");
    string authWorkspace = Path.Combine(root, "authentication-workspace"); Directory.CreateDirectory(authWorkspace);
    File.WriteAllText(Path.Combine(authWorkspace, "fixture-auth-methods"), "");
    await host.OpenWorkspace(authWorkspace);
    await Until(() => host.Connected && authentications == 1, "authentication challenge retries session/new after authenticate");
    string authenticatedSession = host.SessionId;
    host.Reconnect();
    await Until(() => host.Connected && host.SessionId == authenticatedSession && authentications == 2, "authentication challenge retries session/load without losing saved conversation");
    Check(File.ReadAllText(Path.Combine(authWorkspace, "fixture-authenticated")) == "oauth-personal", "selected method sent using ACP authenticate methodId");
    File.WriteAllText(Path.Combine(authWorkspace, "fixture-prompt-auth"), "");
    int repliesBeforeAuthentication = said.Count;
    host.SendUser("authentication expires before generation");
    await Until(() => host.Connected && !host.Busy && said.Count == repliesBeforeAuthentication + 1 && authentications == 3, "expired prompt authentication restores session and retries unstarted turn exactly once");
    if (OperatingSystem.IsWindows())
    {
        string terminalWorkspace = Path.Combine(root, "terminal-workspace"); Directory.CreateDirectory(terminalWorkspace);
        File.WriteAllText(Path.Combine(terminalWorkspace, "fixture-terminal-method"), "");
        await host.OpenWorkspace(terminalWorkspace);
        await Until(() => host.Connected && authentications == 4, "terminal authentication reconnects and initializes original ACP entry");
        Check(File.ReadAllText(Path.Combine(terminalWorkspace, "fixture-terminal-authenticated")) == "terminal-test", "terminal login preserves configured entry cwd and passes args plus environment");
        Check(!File.Exists(Path.Combine(terminalWorkspace, "fixture-authenticated")), "terminal method never sent to authenticate");
    }
    string noticeWorkspace = Path.Combine(root, "notice-workspace"); Directory.CreateDirectory(noticeWorkspace);
    var notices = new System.Collections.Concurrent.ConcurrentQueue<AgentNotice>();
    host.Notice += notices.Enqueue;
    host.Configure("opencode", new(true, false, true));
    await host.OpenWorkspace(noticeWorkspace);
    await Until(() => host.Connected && !host.Busy, "notice tests use a separate connected workspace");
    string noticeMode = Path.Combine(noticeWorkspace, "fixture-notice-mode");
    string compactMode = Path.Combine(noticeWorkspace, "fixture-context");
    string compactTrace = compactMode + ".trace";
    string trace() => File.Exists(compactTrace) ? File.ReadAllText(compactTrace) : "";
    host.Configure("opencode", new(true, false, true), limit: 100);
    async Task SubmitUsage(string usage, string expected)
    {
        File.WriteAllText(compactMode, usage);
        Check(host.SendUser("context test"), "accept context test");
        await Until(() => trace() == expected && !host.Busy, "usage " + usage + " trace " + expected);
    }
    await SubmitUsage("unsupported", "p");
    await SubmitUsage("foreign", "pp");
    await SubmitUsage("below", "ppp");
    File.WriteAllText(compactMode, "above");
    host.SendUser("trigger");
    await Until(() => trace() == "ppppc" && host.Busy, "native command runs only after prompt");
    Check(host.SendUser("queued"), "queue during compaction");
    await Until(() => trace() == "ppppcdp" && !host.Busy, "unchanged usage suppressed and queued message delivered");
    await SubmitUsage("below", "ppppcdpp");
    await SubmitUsage("error", "ppppcdpppc");
    await SubmitUsage("above", "ppppcdpppcp");
    await SubmitUsage("below", "ppppcdpppcpp");
    await SubmitUsage("shrink", "ppppcdpppcpppcd");
    Check(notices.IsEmpty && host.Connected, "maintenance never produces missing reply notices or disconnects on command rejection");
    File.Delete(compactMode);
    host.Configure("opencode", new(true, false, true));
    int originalSaid = said.Count;
    File.WriteAllText(noticeMode, "silent");
    host.SendUser("silent task");
    await Until(() => notices.Count == 1 && !host.Busy, "completed turn without say emits one visible missing reply notice");
    var firstNotice = notices.Single();
    Check(firstNotice.Text == "主人，Agent结束工作了但没有给予回复。" && host.CanDisplayNotice(firstNotice), "notice has fixed text and current request identity");
    Check(said.Count == originalSaid, "ordinary assistant output never substitutes for say or counts as a reply");
    string sentPrompt = File.ReadAllText(Path.Combine(noticeWorkspace, "fixture-last-prompt.txt"));
    Check(sentPrompt.Contains("长任务开始前") && sentPrompt.Contains("完成后再次用 say") && sentPrompt.Contains("say_next 也不能替代"), "every user turn requires start progress and completion reports via say");
    host.Interaction("click", new { });
    await Until(() => !host.CanDisplayNotice(firstNotice) && !host.Busy, "new turn invalidates delayed notices");
    Check(notices.Count == 1, "silent optional interaction does not produce an error");
    File.WriteAllText(noticeMode, "error");
    host.SendUser("API failure");
    await Until(() => notices.Count == 2 && !host.Busy, "explicit ACP request error without say emits a missing reply notice");
    Check(host.Connected, "API request error is distinguished from a lost connection");
    File.WriteAllText(noticeMode, "pending");
    host.SendUser("delayed speech only");
    await Until(() => notices.Count == 3 && !host.Busy, "say_next alone does not count as an immediate response");
    File.WriteAllText(noticeMode, "progress-error");
    host.SendUser("progress before failure");
    await Until(() => said.Count == originalSaid + 1 && !host.Busy, "visible progress is a real Agent utterance");
    Check(notices.Count == 3, "existing Agent speech is not overwritten with a false no reply notice");
    File.WriteAllText(noticeMode, "disconnect");
    host.SendUser("connection loss");
    await Until(() => notices.Count == 4 && !host.Busy && !host.Connected, "process loss during prompt emits one disconnected notice");
    Check(notices.Last().Text == "主人，Agent连接断开了。", "disconnect uses its own fixed bubble text");
    File.Delete(noticeMode); host.Reconnect();
    await Until(() => host.Connected && !host.Busy, "recover connection after notice");
    host.SendUser("wait");
    await Until(() => host.Busy && File.ReadAllText(Path.Combine(noticeWorkspace, "fixture-last-prompt.txt")).Contains("\"wait\""), "running request remains without an early error");
    Check(notices.Count == 4, "working Agent is not prematurely declared finished");
    host.Cancel(); await Until(() => !host.Busy && !host.Connected, "explicit cancellation completes");
    Check(notices.Count == 4, "deliberate cancellation does not emit a failure bubble");
    Check(host.Reconnect(), "idle reconnect queued");
    await Until(() => host.Connected && !host.Busy && host.Status.StartsWith("已连接"), "idle disconnect fixture reconnected");
    Process.GetProcessById(int.Parse(File.ReadAllText(Path.Combine(noticeWorkspace, "fixture-pid")))).Kill();
    await Until(() => notices.Count == 5 && !host.Connected, "unexpected idle disconnect also becomes visible once");
    var idleNotice = notices.Last();
    host.SetPowerPaused(true);
    Check(!host.CanDisplayNotice(idleNotice) && notices.Count == 5, "power pause invalidates queued notices and does not add an error");
    host.SetPowerPaused(false);
    await Until(() => host.Connected && !host.Busy, "resume after notification power test");
    string cancelledWorkspace = Path.Combine(root, "auth-cancel-workspace"); Directory.CreateDirectory(cancelledWorkspace);
    File.WriteAllText(Path.Combine(cancelledWorkspace, "fixture-auth-methods"), ""); File.WriteAllText(Path.Combine(cancelledWorkspace, "fixture-auth-cancel"), "");
    await host.OpenWorkspace(cancelledWorkspace);
    await Until(() => host.Status.StartsWith("需要登录") && !host.Busy, "cancelled authentication releases worker without claiming a connection");
    Check(!host.Connected && !File.Exists(host.Workspaces.SessionPath("opencode")), "cancelled login creates no false session binding");
    host.Configure("opencode", new(false, false, false));
    await Until(() => !host.Connected && server.Connections == 0, "disable closes owned ACP/MCP sessions");
}
finally { host?.Dispose(); Environment.SetEnvironmentVariable("PATH", oldPath); }
Console.WriteLine($"RESULT {passed} Agent checks passed; fixtures are not real model compatibility evidence.");

static void WriteAsar(string path, params string[] entries)
{
    var root = new Dictionary<string, object> { ["files"] = new Dictionary<string, object>() };
    foreach (string entry in entries)
    {
        var directory = (Dictionary<string, object>)root["files"];
        string[] segments = entry.Split('/');
        for (int index = 0; index < segments.Length; index++)
        {
            if (!directory.TryGetValue(segments[index], out object? node))
            {
                node = index == segments.Length - 1
                    ? new Dictionary<string, object> { ["size"] = 0, ["offset"] = "0" }
                    : new Dictionary<string, object> { ["files"] = new Dictionary<string, object>() };
                directory[segments[index]] = node;
            }
            if (index < segments.Length - 1 && node is Dictionary<string, object> folder)
                directory = (Dictionary<string, object>)folder["files"];
        }
    }
    byte[] json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(root));
    int padding = (4 - json.Length % 4) % 4;
    int payloadSize = 4 + json.Length + padding;
    using var stream = File.Create(path);
    var prefix = new byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(prefix, 4);
    BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(4), (uint)(payloadSize + 4));
    stream.Write(prefix);
    var sizes = new byte[8];
    BinaryPrimitives.WriteUInt32LittleEndian(sizes, (uint)payloadSize);
    BinaryPrimitives.WriteUInt32LittleEndian(sizes.AsSpan(4), (uint)json.Length);
    stream.Write(sizes);
    stream.Write(json);
    stream.Write(new byte[padding]);
}


static class Fixture
{
    static string model = "fast", mode = "ask", thought = "low"; static bool permissionFlag;
    static object State(string? session = null)
    {
        if (File.Exists("fixture-legacy.flag")) return new {sessionId=session, models=new{currentModelId=model,availableModels=new[]{new{modelId="fast",name="Fast"},new{modelId="accurate",name="Accurate"}}},modes=new{currentModeId=mode,availableModes=new[]{new{id="ask",name="Ask"},new{id="code",name="Code"}}}};
        return new {sessionId=session, configOptions=new object[]{
            new{id="model",name="Model",category="model",type="select",currentValue=model,options=new[]{new{value="fast",name="Fast"},new{value="accurate",name="Accurate"}}},
            new{id="mode",name="Mode",category="mode",type="select",currentValue=mode,options=new[]{new{value="ask",name="Ask"},new{value="code",name="Code"}}},
            new{id="thought",name="Reasoning",category="thought_level",type="select",currentValue=thought,options=(model=="accurate"?new[]{"low","medium","high"}:new[]{"low"}).Select(v=>new{value=v,name=v}).ToArray()},
            new{id="permission_flag",name="Permission flag",category="mode",type="boolean",currentValue=permissionFlag}
        }};
    }
    static StreamReader? mcpReader;
    static StreamWriter? mcpWriter;
    static NamedPipeClientStream? mcp;
    static long rpc;
    static async Task Send(object value) { await Console.Out.WriteLineAsync(JsonSerializer.Serialize(value)); await Console.Out.FlushAsync(); }
    static async Task<object> Tool(string name, object args)
    {
        long id = ++rpc;
        await mcpWriter!.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method = "tools/call", @params = new { name, arguments = args } }));
        while (true) { using var j = JsonDocument.Parse((await mcpReader!.ReadLineAsync())!); if (j.RootElement.TryGetProperty("id", out var i) && i.ToString() == id.ToString()) return j.RootElement.Clone(); }
    }
    static async Task Attach(JsonElement parameters)
    {
        mcp?.Dispose();
        string pipe = parameters.GetProperty("mcpServers")[0].GetProperty("args")[1].GetString()!;
        mcp = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly); await mcp.ConnectAsync(3000);
        mcpReader = new(mcp, Encoding.UTF8, false, 4096, true); mcpWriter = new(mcp, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
        await mcpWriter.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-11-25\"}}"); await mcpReader.ReadLineAsync();
        await mcpWriter.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
    }
    // Records an ACP systemPrompt, or refuses it with -32602 as an Agent over its prompt limit would.
    static async Task<bool> RefuseSystemPrompt(JsonElement id, JsonElement p)
    {
        if (!p.TryGetProperty("systemPrompt", out var prompt)) return false;
        if (prompt.GetProperty("mode").GetString() != "append") throw new Exception("host must only use the advertised append mode");
        if (File.Exists("fixture-reject-system-prompt")) { File.WriteAllText("fixture-system-prompt-rejected", ""); await Send(new { jsonrpc = "2.0", id, error = new { code = -32602, message = "System prompt too long" } }); return true; }
        File.WriteAllText("fixture-system-prompt.txt", prompt.GetProperty("content")[0].GetProperty("text").GetString()); return false;
    }
    public static async Task Run()
    {
        File.WriteAllText("fixture-pid", Environment.ProcessId.ToString());
        string session = ""; bool authenticated = false;
        while (await Console.In.ReadLineAsync() is string line)
        {
            using var json = JsonDocument.Parse(line); var msg = json.RootElement;
            if (!msg.TryGetProperty("method", out var method)) continue;
            var id = msg.TryGetProperty("id", out var i) ? i.Clone() : default;
            var p = msg.TryGetProperty("params", out var parameters) ? parameters : default;
            switch (method.GetString())
            {
                case "initialize": await Send(new { jsonrpc = "2.0", id, result = new { protocolVersion = 1, agentCapabilities = new { loadSession = true, promptCapabilities = new { image = !File.Exists("fixture-no-images") }, sessionCapabilities = File.Exists("fixture-system-prompt") ? (object)new { systemPrompt = new { } } : new { } }, agentInfo = new { name = "Fixture", version = "1" }, authMethods = File.Exists("fixture-terminal-method") ? new object[] { new { id = "terminal-login", name = "Terminal", type = "terminal", args = new[] { "--fixture-login" }, env = new Dictionary<string,string> { ["FISH_LOGIN_TEST"] = "terminal-test" } } } : File.Exists("fixture-auth-methods") ? new object[] { new { id = "oauth-personal", name = "Google account" }, new { id = "future-login", name = "Future", type = "future" } } : [] } }); break;
                case "authenticate":
                    if (p.GetProperty("methodId").GetString() != "oauth-personal") throw new Exception("Unexpected authentication method");
                    authenticated = true; File.WriteAllText("fixture-authenticated", p.GetProperty("methodId").GetString());
                    await Send(new { jsonrpc = "2.0", id, result = new { } }); break;
                case "session/new":
                    if (File.Exists("fixture-terminal-method") && !File.Exists("fixture-terminal-authenticated")) { await Send(new { jsonrpc = "2.0", id, error = new { code = -32000, message = "Login required" } }); break; }
                    if (File.Exists("fixture-auth-methods") && !authenticated) { await Send(new { jsonrpc = "2.0", id, error = new { code = -32000, message = "Authentication required" } }); break; }
                    if (await RefuseSystemPrompt(id, p)) break;
                    session = Guid.NewGuid().ToString("N"); File.WriteAllText("fixture-session.txt", session); await Attach(p); await Send(new { jsonrpc = "2.0", id, result = State(session) }); break;
                case "session/load":
                    if (File.Exists("fixture-auth-methods") && !authenticated) { await Send(new { jsonrpc = "2.0", id, error = new { code = -32000, message = "Authentication required" } }); break; }
                    if(File.Exists("fixture-auth-error")){await Send(new{jsonrpc="2.0",id,error=new{code=-32000,message="Authentication required"}});break;}
                    if(File.Exists("fixture-missing-session")){await Send(new{jsonrpc="2.0",id,error=new{code=-32002,message="Resource not found"}});break;}
                    if (await RefuseSystemPrompt(id, p)) break;
                    session = p.GetProperty("sessionId").GetString()!; await Attach(p);
                    await Send(new { jsonrpc = "2.0", method = "session/update", @params = new { sessionId = session, update = new { sessionUpdate = "agent_message_chunk", content = new { type = "text", text = "replayed text must stay hidden" } } } });
                    await Send(new { jsonrpc = "2.0", id, result = State(session) }); break;
                case "session/set_config_option":
                    string config=p.GetProperty("configId").GetString()!;
                    if(config=="permission_flag") {if(p.GetProperty("type").GetString()!="boolean")throw new Exception("missing boolean discriminator");permissionFlag=p.GetProperty("value").GetBoolean();}
                    else {string value=p.GetProperty("value").GetString()!;if(config=="model")model=value;else if(config=="mode")mode=value;else thought=value;}
                    await Send(new{jsonrpc="2.0",id,result=State(session)});break;
                case "session/set_mode":
                    mode=p.GetProperty("modeId").GetString()!;
                    if(File.Exists("fixture-mode-override")){mode="ask";await Send(new{jsonrpc="2.0",method="session/update",@params=new{sessionId=session,update=new{sessionUpdate="current_mode_update",currentModeId=mode}}});}
                    await Send(new{jsonrpc="2.0",id,result=new{}});break;
                case "session/set_model": model=p.GetProperty("modelId").GetString()!;await Send(new{jsonrpc="2.0",id,result=new{}});break;
                case "session/prompt":
                    File.WriteAllText("fixture-last-prompt.json", p.GetRawText());
                    File.WriteAllText("fixture-last-prompt.txt", p.GetProperty("prompt")[0].GetProperty("text").GetString());
                    if (File.Exists("fixture-prompt-auth") && !File.Exists("fixture-prompt-auth-used"))
                    { File.WriteAllText("fixture-prompt-auth-used", ""); await Send(new {jsonrpc="2.0",id,error=new {code=-32000,message="Authentication required"}}); break; }
                    if (File.Exists("fixture-reject-images") && p.GetProperty("prompt").EnumerateArray().Any(b => b.GetProperty("type").GetString() == "image"))
                    { await Send(new { jsonrpc = "2.0", id, error = new { code = -32602, message = "Upstream model does not support image content blocks" } }); break; }
                    string text = p.GetProperty("prompt")[0].GetProperty("text").GetString()!;
                    if (File.Exists("fixture-context"))
                    {
                        const string traceFile = "fixture-context.trace";
                        string behavior = File.ReadAllText("fixture-context");
                        Task Usage(string key, int tokens) => Send(new { jsonrpc="2.0", method="session/update",
                            @params=new { sessionId=key, update=new { sessionUpdate="usage_update", used=tokens, size=5000 } } });
                        if (text == "/compact")
                        {
                            File.AppendAllText(traceFile, "c");
                            if (behavior == "error") { await Send(new { jsonrpc="2.0", id, error=new { code=-32603, message="failed" } }); break; }
                            await Task.Delay(450);
                            await Usage(session, behavior == "shrink" ? 10 : 100);
                            File.AppendAllText(traceFile, "d");
                        }
                        else
                        {
                            File.AppendAllText(traceFile, "p");
                            await Send(new { jsonrpc="2.0", method="session/update", @params=new { sessionId=session,
                                update=new { sessionUpdate="available_commands_update", availableCommands=new[] { new { name=behavior=="unsupported" ? "other" : "compact" } } } } });
                            // Keep the unsupported-capability case independent from usage state.
                            // Otherwise its valid session measurement would legitimately remain
                            // available during the following foreign-session fixture turn.
                            if (behavior != "unsupported")
                                await Usage(behavior=="foreign" ? "another" : session, behavior=="below" ? 99 : 100);
                            await Tool("say", new { text="tool-only response" });
                        }
                        await Send(new { jsonrpc="2.0", id, result=new { stopReason="end_turn" } });
                        break;
                    }
                    if (File.Exists("fixture-notice-mode"))
                    {
                        string behavior = File.ReadAllText("fixture-notice-mode");
                        if (behavior == "disconnect") Environment.Exit(0);
                        if (behavior == "pending") await Tool("say_next", new { text = "pending only" });
                        if (behavior == "progress-error") await Tool("say", new { text = "starting task" });
                        await Send(new { jsonrpc = "2.0", method = "session/update", @params = new { sessionId = session, update = new { sessionUpdate = "agent_message_chunk", content = new { type = "text", text = "ordinary internal answer" } } } });
                        if (behavior is "error" or "progress-error") await Send(new { jsonrpc = "2.0", id, error = new { code = -32603, message = "fixture API request failed" } });
                        else await Send(new { jsonrpc = "2.0", id, result = new { stopReason = "end_turn" } });
                        break;
                    }
                    if (text.Contains("permission"))
                    {
                        await Send(new { jsonrpc = "2.0", id = "permission-1", method = "session/request_permission", @params = new { sessionId = session, toolCall = new { title = "fixture permission", rawInput = new { command = "fixture" } }, options = new[] { new { optionId = "once", name = "允许一次", kind = "allow_once" } } } });
                        await Console.In.ReadLineAsync();
                    }
                    if (text.Contains("\"wait\"")) { await Console.In.ReadLineAsync(); await Send(new { jsonrpc = "2.0", id, result = new { stopReason = "cancelled" } }); break; }
                    await Tool("get_operation_guide", new { });
                    if (text.Contains("事件：start_care")) await Tool("schedule_wakeup", new { delay_seconds = 30, purpose = "fixture care" });
                    else await Tool("say", new { text = "tool-only response" });
                    await Send(new { jsonrpc = "2.0", method = "session/update", @params = new { sessionId = session, update = new { sessionUpdate = "agent_message_chunk", content = new { type = "text", text = "internal bookkeeping never visible" } } } });
                    await Send(new { jsonrpc = "2.0", id, result = new { stopReason = "end_turn" } }); break;
            }
        }
        mcp?.Dispose();
    }
}
