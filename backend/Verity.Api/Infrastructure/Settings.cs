using Microsoft.Extensions.Configuration.Memory;
using Npgsql;

namespace Verity.Api.Infrastructure;

public static class Settings
{
    // Everything the API may read from .env. It has no business knowing the SMTP password,
    // the database owner's password or the private data seed, so those are never loaded.
    private static readonly HashSet<string> Allowed =
    [
        "VERITY_API_DB", "SUPABASE_URL", "SUPABASE_PUBLISHABLE_KEY", "NOTIFY_EMAIL_TO",
        "SUPABASE_S3_ENDPOINT", "SUPABASE_S3_REGION", "SUPABASE_S3_ACCESS_KEY_ID", "SUPABASE_S3_SECRET_ACCESS_KEY",
        "VERITY_READER_DB", // Ask
        "AI_CLEANING_ENABLED", "AI_ASK_ENABLED", "AI_EXPLANATIONS_ENABLED", // V3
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

    /// <summary>
    /// V3: the API stops unless its database and its file storage are on this computer. A .env usually points at the live project.
    /// Only VERITY_ALLOW_HOSTED=yes lifts this, for the hosting itself. It isn't in Allowed, so a .env can't set it, and development has no way around it.
    /// </summary>
    public static void RefuseHosted(this IConfiguration config, bool development)
    {
        if (!development && config["VERITY_ALLOW_HOSTED"] == "yes") return;
        foreach (var name in (string[])["VERITY_API_DB", "VERITY_READER_DB", "SUPABASE_S3_ENDPOINT"])
        {
            if (config[name] is not { Length: > 0 } value) continue; // not set: nothing to reach
            string? host;
            try { host = name == "SUPABASE_S3_ENDPOINT" ? new Uri(value).Host : new NpgsqlConnectionStringBuilder(value).Host; }
            catch (Exception e) when (e is ArgumentException or FormatException or KeyNotFoundException) { host = null; } // unreadable, so not known to be local. The error could repeat the value
            if (host is not ("127.0.0.1" or "localhost" or "[::1]" or "::1"))
                throw new InvalidOperationException($"{name} doesn't point at this computer. V3 is developed against a local database only: ./scripts/workers.sh api");
        }
    }

    public static string Required(this IConfiguration config, string name) =>
        config[name] is { Length: > 0 } value ? value : throw new InvalidOperationException($"{name} is not set. See .env.example.");
}
