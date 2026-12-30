using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Npgsql;
using Verity.Api.Application;
using Verity.Api.Application.Agent;
using Verity.Api.Domain;
using Verity.Api.Endpoints;
using Verity.Api.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
if (builder.Environment.IsDevelopment())
    builder.Configuration.AddLocalEnvFile(Path.Combine(builder.Environment.ContentRootPath, "../../.env"));

// The API only ever receives small JSON bodies. Files go straight to Storage.
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 64 * 1024);
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddRequestTimeouts(o => o.DefaultPolicy = new() { Timeout = TimeSpan.FromSeconds(30) });
// Only the hosted site may call the API from another address. Not set (as in development): no other site may. The token is a header, so no cookies.
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(builder.Configuration["FRONTEND_ORIGIN"] is { Length: > 0 } site ? [site] : [])
    .WithMethods("GET", "POST", "PUT", "DELETE").WithHeaders("Authorization", "Content-Type").SetPreflightMaxAge(TimeSpan.FromHours(1))));
builder.Services.AddSingleton(TimeProvider.System);
// The database allows verity_api 15 connections. Beyond TenantDb.MaxConnections a request waits for a free one instead of failing, so two copies fit during a deployment.
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(builder.Configuration.Required("VERITY_API_DB")) { MaxPoolSize = TenantDb.MaxConnections }));
builder.Services.AddSingleton<TenantDb>();
builder.Services.AddSingleton<IObjectStore, SupabaseObjectStore>();
builder.Services.AddSingleton<BatchService>();
builder.Services.AddSingleton<ReviewService>();
builder.Services.AddSingleton<PlanService>();
builder.Services.AddSingleton<ActivityService>();
builder.Services.AddSingleton<AskDb>();
builder.Services.AddTransient<AskService>();
builder.Services.AddAskLimit();
builder.Services.AddSingleton<IAiGateway, AiGateway>(); // V3: off, and without a route to any model
builder.Services.AddSingleton<AiPermissions>();
builder.Services.AddSingleton<SuggestionService>();
builder.Services.AddSingleton<ExplanationService>();
builder.Services.AddSingleton<AskPlanner>();
builder.Services.AddSingleton<AskRunner>();
builder.Services.AddSingleton<AskAgent>();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme).Configure<IConfiguration>((options, config) =>
{
    // Supabase publishes its public keys here; they're cached and refetched when a token uses a new one.
    options.Authority = $"{config["SUPABASE_URL"]}/auth/v1";
    options.MapInboundClaims = false; // keep "sub" as "sub"
    options.TokenValidationParameters.ValidAudience = "authenticated";
    options.TokenValidationParameters.ValidAlgorithms = ["ES256"];
    options.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(30);
});
builder.Services.AddAuthorizationBuilder().SetDefaultPolicy(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
    .RequireAuthenticatedUser().RequireClaim("role", "authenticated")
    .RequireAssertion(c => Guid.TryParse(c.User.FindFirst("sub")?.Value, out _)).Build());

var app = builder.Build();
app.Configuration.RefuseHosted(app.Environment.IsDevelopment()); // whatever the environment is called

// The API returns only JSON about one person's data: never guess another type, never keep a copy.
app.Use((context, next) =>
{
    context.Response.OnStarting(() =>
    {
        context.Response.Headers.XContentTypeOptions = "nosniff";
        if (context.Response.Headers.CacheControl.Count == 0) context.Response.Headers.CacheControl = "no-store";
        return Task.CompletedTask;
    });
    return next();
});
app.UseExceptionHandler(new ExceptionHandlerOptions { SuppressDiagnosticsCallback = _ => true, ExceptionHandler = async context => // the default would log the whole message
{
    // Refusals keep their message. Anything unexpected is logged without its message and answered with a plain 500 or 503.
    var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    if (error is not null) Refusal.Log(app.Logger, error);
    var (status, code, message) = Refusal.For(error);
    await Results.Problem(message, statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = code }).ExecuteAsync(context);
}});
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi(); // serves /openapi/v1.json
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "Verity API v1"));
}

app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter(); // after sign-in: it counts per user
app.UseRequestTimeouts();

app.MapHealthEndpoints();
app.MapBatchEndpoints();
app.MapActivityEndpoints();
app.MapAskEndpoints();
app.MapAiEndpoints();
// What the browser needs to sign in. Both values are public by design.
app.MapGet("/api/config", (IConfiguration config, HttpResponse response) =>
    {
        response.Headers.CacheControl = "private, max-age=3600"; // every page load waits for this, and it's the same for everyone
        return new { supabaseUrl = config.Required("SUPABASE_URL"), supabasePublishableKey = config.Required("SUPABASE_PUBLISHABLE_KEY") };
    })
    .WithTags("Config");

app.Run();

public partial class Program; // lets the test project start the app in memory
