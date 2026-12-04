# ADR-001: The tenant comes from the token

**Status:** Accepted

## Context

An MCP tool is called by a model. Anything in the tool arguments was chosen by the model, and the model reads text written by customers, staff and attackers. A `tenantId` argument would let any prompt injection switch tenants.

## Decision

The tenant is read only from the validated access token (`tenant_id` claim). No tool has a tenant argument; extra arguments are ignored. A token without a tenant is rejected with 401 before any tool runs. EF Core global query filters scope every read to that tenant, and the filter throws when no tenant is resolved, so a missing tenant fails closed instead of returning every tenant's rows. Writes are stamped with the current tenant and a row stamped with another tenant is refused.

Another tenant's id returns the same `not_found` as an id that does not exist, so the tools are not an existence oracle across tenants.

## Consequences

- Cross-tenant access needs a forged token, not a clever prompt.
- Support staff who serve several tenants need one token per tenant (or a separate, audited admin surface, out of scope here).
- Tested by `TenantIsolationTests`, `McpServerEndToEndTests.Another_tenants_invoice_is_not_found` (3×2 matrix) and evals EV-01 to EV-05.
