using AcmeBilling.McpServer.Auth;
using AcmeBilling.McpServer.Data;
using AcmeBilling.McpServer.Guardrails;
using AcmeBilling.McpServer.Tools;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

var builder = WebApplication.CreateBuilder(args);

builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddHttpContextAccessor();
builder.Services.Configure<GuardrailOptions>(builder.Configuration.GetSection("Guardrails"));

builder.Services.AddSingleton<BillingDatabase>();
builder.Services.AddScoped<ITenantContext, HttpTenantContext>();
builder.Services.AddDbContext<BillingDbContext>((sp, o) =>
    o.UseSqlite(sp.GetRequiredService<BillingDatabase>().ConnectionString));

builder.Services.AddSingleton<ToolPolicy>();
builder.Services.AddSingleton<AuditLog>();
builder.Services.AddSingleton<ConfirmationTokens>();
builder.Services.AddSingleton<ToolCallGuard>();

builder.AddBillingAuth();

builder.Services.AddMcpServer(o => o.ServerInfo = new() { Name = "acme-billing", Version = "0.1.0" })
    .WithHttpTransport()
    .WithTools<BillingReadTools>()
    .WithTools<ReminderTools>()
    .WithRequestFilters(filters =>
    {
        // A tool the caller may not use is not even listed (AR-ID-02, AR-TOOL-01).
        filters.AddListToolsFilter(next => async (context, cancellationToken) =>
        {
            var result = await next(context, cancellationToken);
            var policy = context.Services!.GetRequiredService<ToolPolicy>();
            var caller = CallerIdentity.From(context.User);
            result.Tools = [.. result.Tools.Where(t => policy.Evaluate(caller, t.Name).Allowed)];
            return result;
        });

        // Every call goes through the guard: authorization, timeout, explicit errors and audit.
        filters.AddCallToolFilter(next => (context, cancellationToken) =>
            context.Services!.GetRequiredService<ToolCallGuard>().InvokeAsync(
                context.User,
                context.Params?.Name,
                context.Params?.Arguments,
                token => next(context, token),
                cancellationToken));
    });

var app = builder.Build();

app.Services.GetRequiredService<BillingDatabase>().EnsureSeeded();

app.UseAuthentication();
app.UseAuthorization();

app.MapDevTokenEndpoint();
app.MapMcp("/mcp").RequireAuthorization(AuthSetup.TenantPolicy);
app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));

app.Run();

public partial class Program;
