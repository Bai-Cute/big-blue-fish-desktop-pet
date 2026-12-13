using System.Reflection;
using System.Text;

namespace BigBlueFish.Agent;

public sealed class AgentSkillStore
{
    public string Workspace { get; }
    public string DirectoryPath { get; }
    /// <summary>The one persona card every harness and workspace uses; PersonaPath is each harness's mirror of it.</summary>
    public string SharedPersonaPath { get; }
    public string PersonaPath => Path.Combine(DirectoryPath, "persona.md");
    public string SkillPath => Path.Combine(DirectoryPath, "SKILL.md");
    public AgentSkillStore(string root, HarnessDefinition harness, string? workspace = null)
    {
        SharedPersonaPath = Path.Combine(Path.GetFullPath(root), "persona.md");
        Workspace = Path.GetFullPath(workspace ?? Path.Combine(root, "workspaces", harness.Id));
        DirectoryPath = MirrorDirectory(harness.SkillDirectory);
    }
    private string MirrorDirectory(string skillDirectory) => Path.Combine(Workspace, skillDirectory.Replace('/', Path.DirectorySeparatorChar), "big-blue-fish");
    public string Persona() => File.ReadAllText(SharedPersonaPath);
    // The 1.1.0–1.1.8-beta.2 default card (hardcoded 鱼鱼); an untouched copy is upgraded to the placeholder card.
    private const string LegacyDefaultPersonaHash = "EC6828A228D3F67748BB2589312071F8A4374D4EEAC3A81815CBEED520768D10";
    public const string SelfNamePlaceholder = "{{自称}}";
    public void Install()
    {
        Directory.CreateDirectory(DirectoryPath);
        // Skills are installed inside the pet-owned workspace, never the user's global harness configuration.
        string receipt = Path.Combine(DirectoryPath, ".fish-skill.sha256");
        string? currentHash = File.Exists(SkillPath) ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(SkillPath))) : null;
        bool managed = currentHash == null || currentHash == "C48D05F6D922B1C7EF68C5E991E6E790484FA5916D8C85A429E0599A17CF03DF"
            || File.Exists(receipt) && File.ReadAllText(receipt) == currentHash;
        if (managed)
        {
            string content = Resource("SKILL.md");
            if (!File.Exists(SkillPath) || File.ReadAllText(SkillPath) != content) AtomicText.Write(SkillPath, content);
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(SkillPath)));
            if (!File.Exists(receipt) || File.ReadAllText(receipt) != hash) AtomicText.Write(receipt, hash);
        }
        SyncPersona();
    }
    private void SyncPersona()
    {
        string fallback = Resource("persona.md");
        bool Unedited(string text) => text == fallback || Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n").Trim().TrimStart('﻿')))) == LegacyDefaultPersonaHash;
        if (!File.Exists(SharedPersonaPath))
        {
            // Adopt the newest card edited before personas were shared; untouched defaults get the current default.
            string? legacy = HarnessCatalog.All.Select(h => Path.Combine(MirrorDirectory(h.SkillDirectory), "persona.md")).Distinct().Where(File.Exists)
                .Where(p => !Unedited(File.ReadAllText(p))).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            AtomicText.Write(SharedPersonaPath, legacy == null ? fallback : File.ReadAllText(legacy));
        }
        else if (File.ReadAllText(SharedPersonaPath) is var current && current != fallback && Unedited(current)) AtomicText.Write(SharedPersonaPath, fallback);
        string shared = File.ReadAllText(SharedPersonaPath);
        string? local = File.Exists(PersonaPath) ? File.ReadAllText(PersonaPath) : null;
        if (local == shared) return;
        // The Agent may edit its own mirror when asked to; the newer edit becomes the shared card.
        if (local != null && File.GetLastWriteTimeUtc(PersonaPath) > File.GetLastWriteTimeUtc(SharedPersonaPath)) AtomicText.Write(SharedPersonaPath, local);
        else AtomicText.Write(PersonaPath, shared);
    }
    public string Guide() => File.ReadAllText(SkillPath) + "\n\n" + Persona();
    private static string Resource(string name)
    {
        using var stream = typeof(AgentSkillStore).Assembly.GetManifestResourceStream("BigBlueFish.Agent.Skills." + name)!;
        using var reader = new StreamReader(stream, Encoding.UTF8); return reader.ReadToEnd();
    }
}

public static class AtomicText
{
    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, text, new UTF8Encoding(false)); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
