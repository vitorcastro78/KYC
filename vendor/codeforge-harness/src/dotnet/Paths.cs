using System.Security.Cryptography;
using System.Text;

namespace Kortexio.CodeForge.Harness;

public static class Paths
{
    public static string HomeRoot()
    {
        var fromSession = SessionScope.Current?.Home?.Trim();
        if (!string.IsNullOrEmpty(fromSession)) return fromSession;
        var env = Environment.GetEnvironmentVariable("CODEFORGE_HOME")?.Trim();
        if (!string.IsNullOrEmpty(env)) return env;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".CodeForge");
    }

    public static string CatalogHome() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".CodeForge");

    public static string SettingsFile() => Path.Combine(HomeRoot(), "ai", "settings.json");
    public static string PrefsFile() => Path.Combine(HomeRoot(), "ai", "prefs.json");
    public static string SecretsFile() => Path.Combine(HomeRoot(), "ai", "secrets.json");
    public static string StateDbFile() => Path.Combine(HomeRoot(), "ai", "state.db");
    public static string SessionsDir() => Path.Combine(HomeRoot(), "ai", "sessions");
    public static string SessionDir(string id) => Path.Combine(SessionsDir(), id);
    public static string SessionWikiDir(string id) => Path.Combine(SessionDir(id), "wiki");
    public static string ProjectMemoryDir(string? workspace) =>
        string.IsNullOrEmpty(workspace)
            ? Path.Combine(HomeRoot(), "ai", "memory", "default")
            : Path.Combine(workspace, ".CodeForge", "memory");
    public static string OracleFile(string workspace) => Path.Combine(workspace, ".CodeForge", "oracle.json");

    public static string WorkspaceHash(string workspace)
    {
        var key = workspace.Replace('\\', '/').ToLowerInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hash).ToLowerInvariant()[..16];
    }

    public static void EnsureHomeLayout()
    {
        foreach (var rel in new[]
                 {
                     Path.Combine("ai", "sessions"), Path.Combine("ai", "artifacts"), Path.Combine("ai", "traces"),
                     Path.Combine("ai", "policies"), Path.Combine("ai", "memory"), Path.Combine("ai", "model-profiles"),
                     "skills", "rules", "hooks", "agents", "automations", "code-index", "model-cache",
                 })
        {
            Directory.CreateDirectory(Path.Combine(HomeRoot(), rel));
        }
    }

    public static string PackageRoot()
    {
        var asmDir = Path.GetDirectoryName(typeof(Paths).Assembly.Location);
        if (!string.IsNullOrEmpty(asmDir) && Directory.Exists(Path.Combine(asmDir, "resources", "skills")))
        {
            return asmDir;
        }
        return AppContext.BaseDirectory;
    }

    public static string ContractDir() => Path.Combine(PackageRoot(), "contract");
    public static string SkillsDir() => Path.Combine(PackageRoot(), "resources", "skills");
}
