using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Verity.Api.Infrastructure;

namespace Verity.Api.Tests;

/// <summary>Runs the real API against the throwaway database from scripts/test_db.sh, with Storage and sign-in faked.</summary>
public sealed class ApiFixture : WebApplicationFactory<Program>
{
    public const string Issuer = "https://test.supabase.co/auth/v1";
    public static readonly string? Database = Environment.GetEnvironmentVariable("VERITY_TEST_DB");
    private static readonly ECDsaSecurityKey SigningKey = new(ECDsa.Create(ECCurve.NamedCurves.nistP256)) { KeyId = "test" };

    public FakeStore Store { get; } = new();
    public LogCapture Logs { get; } = new();
    public FakeModels Models { get; } = new();

    public static string ConnectionString(string role)
    {
        Assert.SkipWhen(Database is null, "Needs a database. Run scripts/test_db.sh");
        var parts = Database!.Split(':');
        return $"Host={parts[0]};Port={parts[1]};Database=postgres;Username={role};Password=test-only";
    }

    // Not "Development": that would read the real .env and point tests at the hosted project.
    protected override void ConfigureWebHost(IWebHostBuilder builder) => builder
        .UseEnvironment("Testing")
        .UseSetting("VERITY_API_DB", ConnectionString("verity_api"))
        .UseSetting("VERITY_READER_DB", ConnectionString("verity_reader"))
        .UseSetting("MODEL_CHAIN", "gemini-test-1,gemini-test-2,ollama:not-set-up")
        .UseSetting("GEMINI_API_KEY", "test-gemini-key")
        .UseSetting("SUPABASE_URL", "https://test.supabase.co")
        .UseSetting("SUPABASE_PUBLISHABLE_KEY", "sb_publishable_test")
        .UseSetting("NOTIFY_EMAIL_TO", "owner@example.com")
        .UseSetting("FRONTEND_ORIGIN", "https://site.test")
        .ConfigureLogging(logging => logging.AddProvider(Logs))
        .ConfigureTestServices(services =>
        {
            services.AddSingleton<IObjectStore>(Store);
            services.AddHttpClient<ModelService>().ConfigurePrimaryHttpMessageHandler(() => Models).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                var metadata = new OpenIdConnectConfiguration { Issuer = Issuer };
                metadata.SigningKeys.Add(SigningKey);
                options.ConfigurationManager = new Microsoft.IdentityModel.Protocols.StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
            });
        });

    public static string Token(Guid user, string audience = "authenticated", string role = "authenticated", string issuer = Issuer, SecurityKey? key = null, int minutes = 5) =>
        new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            NotBefore = DateTime.UtcNow.AddHours(-1),
            Expires = DateTime.UtcNow.AddMinutes(minutes),
            Claims = new Dictionary<string, object> { ["sub"] = user.ToString(), ["role"] = role },
            SigningCredentials = new(key ?? SigningKey, key is SymmetricSecurityKey ? SecurityAlgorithms.HmacSha256 : SecurityAlgorithms.EcdsaSha256),
        });

    public HttpClient ClientFor(Guid user) => ClientWith(Token(user));

    public HttpClient ClientWith(string token)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>Looks at the tables as their superuser, past row-level security, to check what was really stored.</summary>
    public static async Task<T> ScalarAsync<T>(string sql, params object[] args)
    {
        await using var connection = new NpgsqlConnection(ConnectionString("supabase_admin"));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var arg in args) command.Parameters.Add(new NpgsqlParameter { Value = arg });
        return (T)(await command.ExecuteScalarAsync())!;
    }

    public sealed class FakeStore : IObjectStore
    {
        public ConcurrentDictionary<string, byte[]> Files { get; } = new();
        public Exception? Failure { get; set; }

        public string SignUpload(string path, long sizeBytes, TimeSpan lifetime) => $"https://storage.test/{path}?size={sizeBytes}&expires={lifetime.TotalSeconds}";

        public Task<Stream?> OpenAsync(string path, CancellationToken ct) =>
            Failure is not null ? throw Failure : Task.FromResult<Stream?>(Files.TryGetValue(path, out var bytes) ? new MemoryStream(bytes) : null);
    }

    /// <summary>Stands in for Gemini's address: gives the queued replies in order and keeps every prompt.</summary>
    public sealed class FakeModels : HttpMessageHandler
    {
        private readonly ConcurrentQueue<(HttpStatusCode Status, string Text)> _replies = new();
        public List<string> Prompts { get; } = [];

        private static string Draft(bool answerable, string reason, string sql) => JsonSerializer.Serialize(new { answerable, reason, sql, explanation = "Worked out from the claims.", followUps = new[] { "How many claims are pending?" } });
        public void Reply(string sql) => Raw(Draft(true, "", sql));
        public void Unanswerable(string reason) => Raw(Draft(false, reason, ""));
        public void Raw(string text) => _replies.Enqueue((HttpStatusCode.OK, text));
        public void Fail(HttpStatusCode status) => _replies.Enqueue((status, ""));
        public void Hang() => _replies.Enqueue((HttpStatusCode.RequestTimeout, "")); // no reply until the caller gives up
        public TaskCompletionSource GivenUp { get; } = new();
        public void Clear() => _replies.Clear();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("generativelanguage.googleapis.com", request.RequestUri!.Host);
            var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct)).RootElement;
            Prompts.Add(body.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!);
            Assert.True(_replies.TryDequeue(out var reply), "The model was called more often than the test expects.");
            if (reply.Status == HttpStatusCode.RequestTimeout)
            {
                await using var _ = ct.Register(() => GivenUp.TrySetResult());
                await Task.Delay(Timeout.Infinite, ct);
            }
            return new(reply.Status) { Content = JsonContent.Create(new { candidates = new[] { new { content = new { parts = new[] { new { text = reply.Text } } } } } }) };
        }
        protected override void Dispose(bool disposing) { } // shared by every client in the test
    }

    public sealed class LogCapture : ILoggerProvider, ILogger
    {
        private readonly StringBuilder _text = new();
        public string Text { get { lock (_text) return _text.ToString(); } }
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error, Func<TState, Exception?, string> format)
        {
            lock (_text) _text.AppendLine(format(state, error)).AppendLine(error?.ToString());
        }
        public void Dispose() { }
    }
}
