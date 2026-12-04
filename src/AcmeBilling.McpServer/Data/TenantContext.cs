using AcmeBilling.McpServer.Auth;

namespace AcmeBilling.McpServer.Data;

/// <summary>The tenant of the current request. Resolved from the access token, never from tool arguments (AR-ID-01).</summary>
public interface ITenantContext
{
    string? TenantId { get; }
}

public sealed class TenantNotResolvedException()
    : InvalidOperationException("No tenant is resolved for this operation; tenant-owned data is not accessible.");

/// <summary>Reads the tenant from the authenticated principal of the current HTTP request.</summary>
public sealed class HttpTenantContext(IHttpContextAccessor accessor) : ITenantContext
{
    public string? TenantId => CallerIdentity.From(accessor.HttpContext?.User)?.TenantId;
}

/// <summary>A fixed tenant, used for seeding and tests.</summary>
public sealed class FixedTenantContext(string? tenantId) : ITenantContext
{
    public string? TenantId { get; } = tenantId;
}
