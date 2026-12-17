using System.Text.Json;

namespace BigBlueFish.Agent;

public static class HarnessContext
{
    public static bool Supported(string harness) => harness is "dsh" or "dsh-desktop";

    internal static IEnumerable<string> Arguments( string root, string harness, int limit)
    {
        if (!Supported(harness)) return [];
        var path = Path.Combine(Path.GetFullPath(root), "context", harness);
        Directory.CreateDirectory(path);
        string Install(string file, string content)
        {
            string target = Path.Combine(path, file);
            if (!File.Exists(target) || File.ReadAllText(target) != content) AtomicText.Write(target, content);
            return target;
        }
        string Embedded(string name)
        {
            using var reader = new StreamReader(typeof(HarnessContext).Assembly.GetManifestResourceStream(name)!);
            return reader.ReadToEnd();
        }
        Install("package.json", Embedded("fish-context.json"));
        string module = Install("index.mjs", Embedded("fish-context.mjs")).Replace('\\', '/');
        var overlay = new object[] {
            new { insert = new[] { new { id = "fish-context", name = module, config = new { contextWindow = limit } } } },
            new { id = "acp", inject = new[] { "acpAppStartup", "fishContext" } }
        };
        return ["--patch", Install("context.yml", JsonSerializer.Serialize(overlay))];
    }
}
