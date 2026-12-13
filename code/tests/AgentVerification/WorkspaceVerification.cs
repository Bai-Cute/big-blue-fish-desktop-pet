using System.Text.Json;
using BigBlueFish.Agent;

static class WorkspaceVerification
{
    public static void Run(string root, Action<bool, string> check)
    {
        string data = Path.Combine(root, "control"), first = Path.Combine(root, "files");
        var store = new AgentWorkspaceStore(data, first); store.EnsureCurrent(); store.Open(first);
        check(new AgentWorkspaceStore(data, Path.Combine(root, "ignored")).Current == first, "current workspace survives host reconstruction");
        var claude = new AgentSkillStore(data, HarnessCatalog.Get("claude"), store.Current);
        var codex = new AgentSkillStore(data, HarnessCatalog.Get("codex"), store.Current); claude.Install(); codex.Install();
        check(claude.Workspace == codex.Workspace && claude.DirectoryPath != codex.DirectoryPath, "harnesses share user files with native skill discovery directories");
        string shipped = claude.Persona();
        check(shipped.Contains(AgentSkillStore.SelfNamePlaceholder) && !shipped.Contains("鱼鱼"), "shipped persona card uses the self-name placeholder, not a hardcoded name");
        string legacyDefault = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "legacy-default-persona.md"));
        AtomicText.Write(claude.SharedPersonaPath, legacyDefault.Replace("\n", "\r\n")); claude.Install();
        check(claude.Persona() == shipped, "untouched old default card is upgraded to the placeholder card");
        AtomicText.Write(claude.SharedPersonaPath, legacyDefault + "\n主人改过的一句。"); claude.Install();
        check(claude.Persona().EndsWith("主人改过的一句。"), "edited old card is kept");
        AtomicText.Write(claude.SharedPersonaPath, "自称鲸鲸"); codex.Install();
        check(File.ReadAllText(codex.PersonaPath) == "自称鲸鲸" && codex.Persona() == "自称鲸鲸", "one persona card is mirrored to every harness");
        File.SetLastWriteTimeUtc(codex.SharedPersonaPath, DateTime.UtcNow.AddMinutes(-1)); AtomicText.Write(codex.PersonaPath, "自称鲸鲸，Agent 改过"); codex.Install(); claude.Install();
        check(claude.Persona() == "自称鲸鲸，Agent 改过" && File.ReadAllText(claude.PersonaPath) == "自称鲸鲸，Agent 改过", "a newer edit to a harness mirror becomes the shared card");
        string legacyData = Path.Combine(root, "legacy-control"), legacyWork = Path.Combine(root, "legacy-files");
        var legacyCodex = new AgentSkillStore(legacyData, HarnessCatalog.Get("codex"), legacyWork);
        var legacyClaude = new AgentSkillStore(legacyData, HarnessCatalog.Get("claude"), legacyWork);
        legacyClaude.Install(); File.Delete(legacyClaude.SharedPersonaPath); // leaves a newer default copy, as old versions did
        AtomicText.Write(legacyCodex.PersonaPath, "旧版里改过的人设"); File.SetLastWriteTimeUtc(legacyCodex.PersonaPath, DateTime.UtcNow.AddDays(-1));
        legacyClaude.Install();
        check(legacyClaude.Persona() == "旧版里改过的人设", "upgrade adopts the edited per-harness persona over a newer default copy");
        check(store.SessionPath("claude") != store.SessionPath("codex"), "conversation bindings isolated by harness");
        string firstBinding = store.SessionPath("codex"); store.Create(root, "另一个工作区");
        check(store.Current != first && store.SessionPath("codex") != firstBinding, "new workspace creates independent conversation namespace");
        File.WriteAllText(Path.Combine(store.Current, "项目.txt"), "user work"); store.Open(first);
        check(store.SessionPath("codex") == firstBinding, "reopening workspace restores same conversation namespace");
        AtomicText.Write(firstBinding, "{}"); File.WriteAllText(Path.Combine(first, "report.txt"), "report");
        string outside = Path.Combine(root, "outside"); Directory.CreateDirectory(outside); File.WriteAllText(Path.Combine(outside, "model.gguf"), "not workspace data");
        bool linked = false;
        try { Directory.CreateSymbolicLink(Path.Combine(first, "outside-link"), outside); linked = true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { }
        store.Clear(first);
        check(Directory.Exists(first) && !Directory.EnumerateFileSystemEntries(first).Any(), "clear keeps workspace directory and removes its contents");
        check(!File.Exists(firstBinding) && File.Exists(Path.Combine(outside, "model.gguf")), "clear invalidates conversations and preserves files outside workspace" + (linked ? " including directory-link targets" : ""));
        bool rejected = false; try { store.ValidateClear(outside); } catch (IOException) { rejected = true; }
        check(rejected, "clear requires exact currently displayed workspace");
        store.Open(data); rejected = false; try { store.ValidateClear(data); } catch (IOException) { rejected = true; }
        check(rejected, "application control data cannot be cleared as workspace"); store.Open(first);
        var config = new AgentSessionConfiguration();
        config.Read(JsonSerializer.SerializeToElement(new { configOptions = new object[] {
            new {id="model",name="Model",category="model",type="select",currentValue="fast",options=new[]{new {group="provider",name="Provider",options=new[]{new {value="fast",name="Fast"}}}}},
            new {id="permission",name="Permission",type="boolean",currentValue=false},
            new {id="future",name="Future",type="future-widget",currentValue="x"}
        }}));
        check(config.Options.Length == 2 && config.Options[0].Choices[0].Group == "Provider", "grouped model and boolean config parsed; unknown widget ignored");
        config.Read(JsonSerializer.SerializeToElement(new { modes=new{currentModeId="fake",availableModes=new[]{new{id="fake",name="Fake"}}}}));
        check(config.Options.Length == 2, "modern config takes precedence over legacy modes");
        config.Notification(JsonSerializer.SerializeToElement(new {sessionUpdate="config_option_update",configOptions=Array.Empty<object>()}));
        check(config.Options.Length == 0, "configuration notification replaces entire list including removal");
        config.Reset(); config.Read(JsonSerializer.SerializeToElement(new {models=new {currentModelId="native", availableModels=new[]{new{modelId="native",name="Native"}}},modes=new{currentModeId="ask",availableModes=new[]{new{id="ask",name="Ask"}}}}));
        check(config.Options.Length == 2 && config.Options[0].Method == "session/set_model", "legacy model and mode selectors use native compatibility methods");
        check(new AcpException(JsonSerializer.SerializeToElement(new {code=-32002,message="Resource not found"})).SessionMissing, "missing saved session defaults to fresh session");
        check(!new AcpException(JsonSerializer.SerializeToElement(new {code=-32000,message="Session authentication expired"})).SessionMissing, "authentication error does not discard saved conversation");
        string[] claudeModels = ["default", "opus", "sonnet", "haiku", "claude-haiku-5-6", "claude-opus-5"], codexModels = ["gpt-6.2-sol", "gpt-6.2-astra", "gpt-6-sol", "gpt-5.6-luna"];
        check(AgentSessionConfiguration.Family("claude-haiku-5-5", claudeModels) == "haiku", "retired pinned model falls back to its family alias first");
        check(AgentSessionConfiguration.Family("claude-haiku-5-5", claudeModels.Where(c => c != "haiku")) == "claude-haiku-5-6", "without an alias the newest family member is chosen");
        check(AgentSessionConfiguration.Family("gpt-6.1-sol", codexModels) == "gpt-6.2-sol", "OpenAI model family picks newest version");
        check(AgentSessionConfiguration.Family("haiku", ["default", "opus", "sonnet"]) == null && AgentSessionConfiguration.Family("gpt-6.1-terra", codexModels) == null, "retired family without members keeps harness default");
    }
}
