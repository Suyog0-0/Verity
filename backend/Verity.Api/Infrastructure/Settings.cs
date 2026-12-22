using Microsoft.Extensions.Configuration.Memory;

namespace Verity.Api.Infrastructure;

public static class Settings
{
    // Everything the API may read from .env. It has no business knowing the SMTP password,
    // the database owner's password or the private data seed, so those are never loaded.
    private static readonly HashSet<string> Allowed =
    [
        "VERITY_API_DB", "SUPABASE_URL", "SUPABASE_PUBLISHABLE_KEY", "NOTIFY_EMAIL_TO",
        "SUPABASE_S3_ENDPOINT", "SUPABASE_S3_REGION", "SUPABASE_S3_ACCESS_KEY_ID", "SUPABASE_S3_SECRET_ACCESS_KEY",
        "VERITY_READER_DB", "GEMINI_API_KEY", "MODEL_CHAIN", "OLLAMA_BASE_URL", // Ask
    ];

    /// <summary>Development only: reads the allowed names from the repository's .env. Hosting uses real environment variables.</summary>
    public static void AddLocalEnvFile(this ConfigurationManager config, string path)
    {
        if (!File.Exists(path)) return;
        // First in the list, so a real environment variable always wins over the file.
        config.Sources.Insert(0, new MemoryConfigurationSource { InitialData = File.ReadLines(path)
            .Select(line => line.Split('=', 2))
            .Where(pair => pair.Length == 2 && Allowed.Contains(pair[0].Trim()))
            .Select(pair => KeyValuePair.Create(pair[0].Trim(), (string?)pair[1].Trim().Trim('"', '\''))) });
    }

    public static string Required(this IConfiguration config, string name) =>
        config[name] is { Length: > 0 } value ? value : throw new InvalidOperationException($"{name} is not set. See .env.example.");
}
