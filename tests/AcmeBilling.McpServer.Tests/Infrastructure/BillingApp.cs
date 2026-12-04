using System.Net.Http.Headers;
using System.Text.Json;
using AcmeBilling.McpServer.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AcmeBilling.McpServer.Tests.Infrastructure;

/// <summary>The real server in memory: real auth, real filters, real SQLite. No network, no model.</summary>
public sealed class BillingApp : WebApplicationFactory<Program>
{
    /// <summary>Fixed "now" so seeded due dates and overdue days are deterministic.</summary>
    public static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly Dictionary<string, string?> _settings;
    private readonly Action<IServiceCollection>? _configureServices;

    public BillingApp()
        : this(null, null)
    {
    }

    internal BillingApp(Dictionary<string, string?>? settings = null, Action<IServiceCollection>? configureServices = null)
    {
        _settings = settings ?? [];
        _configureServices = configureServices;
    }

    public CapturingLoggerProvider Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        foreach (var (key, value) in _settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureLogging(logging => logging.AddProvider(Logs));
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(new FixedTimeProvider(Now));
            _configureServices?.Invoke(services);
        });
    }

    public string IssueToken(string? tenant, string user = "user-1", params string[] scopes)
    {
        var issuer = Services.GetRequiredService<DevTokenIssuer>();
        var resource = Services.GetRequiredService<IOptions<AuthOptions>>().Value.Resource;
        return issuer.Issue(tenant, user, scopes, resource);
    }

    public Task<McpClient> ConnectAsync(string? tenant, params string[] scopes) =>
        ConnectWithTokenAsync(IssueToken(tenant, "user-1", scopes));

    public async Task<McpClient> ConnectWithTokenAsync(string? token)
    {
        var http = CreateDefaultClient();
        if (token is not null)
        {
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(Server.BaseAddress, "/mcp") },
            http,
            loggerFactory: null,
            ownsHttpClient: true);
        return await McpClient.CreateAsync(transport);
    }
}

public sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

/// <summary>What a tool call returned, as the model would see it.</summary>
public sealed record ToolOutcome(bool IsError, string Text)
{
    public JsonElement Json => JsonDocument.Parse(Text).RootElement;

    public string? ErrorCode => IsError && Json.TryGetProperty("error", out var e) ? e.GetString() : null;

    public static ToolOutcome From(CallToolResult result) =>
        new(result.IsError == true, string.Concat(result.Content.OfType<TextContentBlock>().Select(c => c.Text)));
}

public static class McpClientExtensions
{
    public static async Task<ToolOutcome> CallAsync(this McpClient client, string tool, object? arguments = null)
    {
        var args = arguments is null
            ? new Dictionary<string, object?>()
            : JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(arguments))!;
        var result = await client.CallToolAsync(tool, args);
        return ToolOutcome.From(result);
    }
}
