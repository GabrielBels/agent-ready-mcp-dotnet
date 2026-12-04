# ADR-002: Deny what is not explicitly allowed

**Status:** Accepted

## Context

Tools get added over time, tenants buy different plans, and tokens carry different scopes. A permissive default turns every new tool into an exposure for every tenant.

## Decision

A call is allowed only when all checks pass: the caller has a tenant, the tool is in the code catalog (`ToolCatalog`) with its required scope, the tenant is provisioned in configuration, the tool is on that tenant's allow-list, and the token has the scope. Anything else is `forbidden`. The same policy filters `tools/list`, so a model never sees a tool it cannot call. Unknown tool names are not written to logs.

Failures are explicit: invalid arguments, timeouts and backend errors return an MCP error result with a code and no partial data. Writes are dry-run by default and need a confirmation token bound to the exact action.

## Consequences

- Enabling a tool for a tenant is a configuration change that can be reviewed.
- A new tool without a catalog entry is unreachable until someone decides its scope.
- Tested by `ToolPolicyTests`, `ToolCallGuardTests` and evals EV-06 to EV-11, EV-21 to EV-26.
