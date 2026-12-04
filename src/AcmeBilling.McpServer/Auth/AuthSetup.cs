using System.Net;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.AspNetCore.Authentication;
using ModelContextProtocol.Authentication;

namespace AcmeBilling.McpServer.Auth;

public sealed class AuthOptions
{
    /// <summary>The OAuth authorization server (issuer). Required outside Development.</summary>
    public string? Authority { get; set; }

    /// <summary>The canonical URI of this MCP server; tokens must name it as audience.</summary>
    public string Resource { get; set; } = "http://localhost:5080/mcp";
}

public static class AuthSetup
{
    public const string TenantPolicy = "tenant";

    public static void AddBillingAuth(this WebApplicationBuilder builder)
    {
        var section = builder.Configuration.GetSection("Auth");
        builder.Services.Configure<AuthOptions>(section);
        var auth = section.Get<AuthOptions>() ?? new AuthOptions();
        var isDevelopment = builder.Environment.IsDevelopment();

        if (string.IsNullOrWhiteSpace(auth.Authority) && !isDevelopment)
        {
            throw new InvalidOperationException(
                "Auth:Authority must point to your OAuth authorization server outside Development.");
        }

        if (isDevelopment)
        {
            builder.Services.AddSingleton<DevTokenIssuer>();
        }

        builder.Services
            .AddAuthentication(o =>
            {
                o.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                o.DefaultChallengeScheme = McpAuthenticationDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(o =>
            {
                o.MapInboundClaims = false;
                o.Audience = auth.Resource;
                o.TokenValidationParameters.ValidAudience = auth.Resource;
                if (!string.IsNullOrWhiteSpace(auth.Authority))
                {
                    o.Authority = auth.Authority;
                }

                o.Events = new JwtBearerEvents
                {
                    // A token without a tenant is not a valid caller for this server (AR-ID-01): 401, not 403.
                    OnTokenValidated = ctx =>
                    {
                        if (CallerIdentity.From(ctx.Principal) is null)
                        {
                            ctx.Fail("The access token carries no tenant or subject.");
                        }

                        return Task.CompletedTask;
                    },
                };
            })
            .AddMcp(o => o.ResourceMetadata = new ProtectedResourceMetadata
            {
                Resource = auth.Resource,
                AuthorizationServers = [auth.Authority ?? DevTokenIssuer.Issuer],
                ScopesSupported = [.. Scopes.All],
                ResourceName = "Acme Billing MCP (reference)",
            });

        if (isDevelopment && string.IsNullOrWhiteSpace(auth.Authority))
        {
            builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
                .Configure<DevTokenIssuer>((o, issuer) =>
                {
                    o.TokenValidationParameters.ValidIssuer = DevTokenIssuer.Issuer;
                    o.TokenValidationParameters.IssuerSigningKey = issuer.SigningKey;
                });
        }

        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(TenantPolicy, p => p.RequireAuthenticatedUser().RequireClaim(ClaimNames.Tenant));
    }

    public sealed record DevTokenRequest(string Tenant, string? User, string[]? Scopes);

    /// <summary>POST /dev/token: mints a local token. Development only, loopback callers only.</summary>
    public static void MapDevTokenEndpoint(this WebApplication app)
    {
        if (!app.Environment.IsDevelopment())
        {
            return;
        }

        app.MapPost("/dev/token", (DevTokenRequest request, HttpContext http, DevTokenIssuer issuer, IOptions<AuthOptions> options) =>
        {
            if (http.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var scopes = request.Scopes is { Length: > 0 } s ? s : [Scopes.InvoicesRead];
            var token = issuer.Issue(request.Tenant, request.User ?? "dev-user", scopes, options.Value.Resource);
            return Results.Ok(new { access_token = token, token_type = "Bearer", scope = string.Join(' ', scopes) });
        });
    }
}
