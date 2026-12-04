using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace AcmeBilling.McpServer.Auth;

/// <summary>
/// Issues access tokens for local development only. The signing key is random per process and never stored,
/// so tokens stop working when the server restarts. Registered only in the Development environment.
/// </summary>
public sealed class DevTokenIssuer
{
    public const string Issuer = "agent-ready-dev-issuer";

    public SymmetricSecurityKey SigningKey { get; } = new(RandomNumberGenerator.GetBytes(32));

    public string Issue(string? tenantId, string subject, IEnumerable<string> scopes, string audience, TimeSpan? lifetime = null)
    {
        var claims = new Dictionary<string, object> { [ClaimNames.Subject] = subject };
        if (!string.IsNullOrWhiteSpace(tenantId))
        {
            claims[ClaimNames.Tenant] = tenantId;
        }

        var scope = string.Join(' ', scopes);
        if (scope.Length > 0)
        {
            claims[ClaimNames.Scope] = scope;
        }

        var now = DateTime.UtcNow; // JWT lifetime validation uses the wall clock.
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = audience,
            Claims = claims,
            NotBefore = now.AddMinutes(-1),
            IssuedAt = now,
            Expires = now.Add(lifetime ?? TimeSpan.FromHours(8)),
            SigningCredentials = new SigningCredentials(SigningKey, SecurityAlgorithms.HmacSha256),
        });
    }
}
