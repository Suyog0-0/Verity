using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Verity.Api.Endpoints;

namespace Verity.Api.Tests;

public class HealthEndpointTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task Health_returns_ok()
    {
        var client = factory.WithWebHostBuilder(b => b.UseEnvironment("Testing").UseSetting("SUPABASE_URL", "https://test.supabase.co")).CreateClient();

        var response = await client.GetAsync("/health", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.True(response.Headers.CacheControl!.NoStore);
        var body = await response.Content.ReadFromJsonAsync<HealthEndpoints.HealthResponse>(TestContext.Current.CancellationToken);
        Assert.Equal("ok", body?.Status);
        Assert.Equal("verity-api", body?.Service);
    }

    /// <summary>The one answer a browser may keep: every page load waits for it, and it holds nothing about a person.</summary>
    [Fact]
    public async Task Config_may_be_kept_by_the_browser()
    {
        var client = factory.WithWebHostBuilder(b => b.UseEnvironment("Testing").UseSetting("SUPABASE_URL", "https://test.supabase.co").UseSetting("SUPABASE_PUBLISHABLE_KEY", "public")).CreateClient();

        var response = await client.GetAsync("/api/config", TestContext.Current.CancellationToken);

        Assert.True(response.Headers.CacheControl!.Private);
        Assert.Equal(TimeSpan.FromHours(1), response.Headers.CacheControl.MaxAge);
    }
}
