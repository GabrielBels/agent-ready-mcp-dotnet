# agent-ready-mcp-dotnet

A production-shaped MCP server for a multi-tenant .NET SaaS: OAuth resource server, tenant isolation, fail-closed tools, audit, and offline evals in CI.

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4) ![MCP C# SDK 2.4.1](https://img.shields.io/badge/MCP%20C%23%20SDK-2.4.1-blue) ![License: MIT](https://img.shields.io/badge/license-MIT-green)

> **Reference implementation with synthetic data.** "Acme Billing" and its three tenants (`northwind`, `contoso`, `fabrikam`) are fictitious. Nothing here talks to a real system.

## Why this exists

Most MCP samples are a single-user "hello world": one tool, no identity, no tenants, and a model that can call anything with any argument. A B2B SaaS team that wants to let its customers' AI agents (Claude, Copilot, ChatGPT, in-house agents) use the product needs more than that before it can expose a server:

- a token from customer A must never read customer B's data, whatever the prompt says;
- a tool the customer did not buy, or the user is not allowed to use, must be invisible and uncallable;
- a model must not be able to dump a whole table, or act on instructions hidden in a customer's notes;
- anything that changes data must be previewed and confirmed, and safe to retry;
- every call must leave an audit line, with no personal data in the logs;
- all of this must be tested on every pull request, without paying for a model.

This repository is a small, complete example of those practices in C# with the official [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk), ASP.NET Core and EF Core.

## The tools

| Tool | Kind | What it demonstrates |
|---|---|---|
| `find_customers(query, limit)` | read | Row and character budget; the result says when it was cut; notes as untrusted data |
| `get_invoice(invoiceId)` | read | Another tenant's id returns `not_found`, never the data |
| `list_overdue_invoices(minDaysOverdue, limit)` | read | Output budget; deterministic ordering (due date, then id) |
| `get_account_summary(customerId)` | read | Every number carries the query that produced it and when; nothing estimated |
| `draft_payment_reminder(invoiceId, idempotencyKey, confirmationToken?)` | limited write | Dry run first, explicit confirmation, idempotent; creates a **draft** only, sending stays outside the model's reach |

## See it in 2 minutes

A real session against the running server (SDK client, `northwind` token with both scopes):

```text
no token:            HTTP 401  Bearer resource_metadata="http://localhost:5080/.well-known/oauth-protected-resource/mcp"
tools:               find_customers, get_invoice, list_overdue_invoices, get_account_summary, draft_payment_reminder
get_invoice inv_nw_001_2 -> {"id":"inv_nw_001_2","customerName":"Blue Harbor Logistics","amountCents":121900,"status":"overdue","daysOverdue":3,...}
get_invoice inv_ct_001_2 -> isError: {"error":"not_found","message":"Invoice not found.","correlationId":"3583f4541a3c"}   <- contoso's invoice
draft_payment_reminder   -> {"mode":"dry_run","draftId":null,"draft":{...},"confirmationToken":"...","nextStep":"Nothing was saved. Show this preview to the user..."}
```

And the audit lines the server wrote for those calls (no arguments, no names, no e-mails):

```text
audit tool=get_invoice outcome=ok error=- tenant=northwind user=u_04d588cb41b8022d argsHash=a477e0333f754804 resultChars=242 latencyMs=188 correlationId=1bbf28e0aadb
audit tool=get_invoice outcome=rejected error=not_found tenant=northwind user=u_04d588cb41b8022d argsHash=bd8e465e7ac5f95d resultChars=83 latencyMs=36 correlationId=3583f4541a3c
```

## Run it locally

Requirements: .NET SDK 10.0.404 or a later 10.0 patch (pinned in `global.json`).

```bash
dotnet run --project src/AcmeBilling.McpServer
# listening on http://localhost:5080, MCP endpoint at /mcp
```

To get a development token (Development environment and loopback callers only; the signing key is random per process, so tokens die when the server restarts):

```bash
curl -s -X POST http://localhost:5080/dev/token \
  -H "Content-Type: application/json" \
  -d '{"tenant":"northwind","scopes":["invoices:read","reminders:write"]}'
```

Try `contoso` or `fabrikam` as the tenant, or drop `reminders:write`, and watch the tool list change.

### Connect VS Code

`.vscode/mcp.json`:

```json
{
  "inputs": [
    { "type": "promptString", "id": "acme-token", "description": "Token from POST /dev/token", "password": true }
  ],
  "servers": {
    "acme-billing": {
      "type": "http",
      "url": "http://localhost:5080/mcp",
      "headers": { "Authorization": "Bearer ${input:acme-token}" }
    }
  }
}
```

### Connect Claude Desktop

Claude Desktop starts local servers over stdio, so bridge to the HTTP endpoint with [`mcp-remote`](https://www.npmjs.com/package/mcp-remote) (needs Node.js). In `claude_desktop_config.json`:

```json
{
  "mcpServers": {
    "acme-billing": {
      "command": "npx",
      "args": ["-y", "mcp-remote", "http://localhost:5080/mcp", "--header", "Authorization:${AUTH_HEADER}"],
      "env": { "AUTH_HEADER": "Bearer <token from /dev/token>" }
    }
  }
}
```

The client configurations above follow each client's documented format; CI exercises the server with the SDK's own client, not with these apps.

### Use a real authorization server

Outside Development the server refuses to start unless `Auth:Authority` points to your OAuth 2.1 / OIDC issuer; the dev token endpoint does not exist there. Tokens must carry `sub`, `tenant_id`, `scope` and the audience `Auth:Resource`. The server publishes [Protected Resource Metadata](https://modelcontextprotocol.io/specification/latest/basic/authorization) at `/.well-known/oauth-protected-resource/mcp` so MCP clients can discover the issuer and scopes.

## Threat model

| Threat | Control | Test that proves it |
|---|---|---|
| Prompt asks for another tenant's data, or passes `tenantId` | **AR-ID-01** tenant from the token only | `Another_tenants_invoice_is_not_found` (3×2 matrix), EV-01..05 |
| Token without a tenant | **AR-ID-01** 401 before any tool runs | `A_valid_token_without_a_tenant_gets_401`, EV-04 |
| Read-only user drives a write | **AR-ID-02** scope per tool, hidden from `tools/list` | `ToolPolicyTests`, `Tools_are_listed_only_when...`, EV-06..08 |
| Query runs without a tenant and returns everything | **AR-DATA-01** EF Core global filter that throws | `A_query_without_a_tenant_throws...`, `No_production_code_bypasses_the_tenant_filter` |
| Tenant uses a tool it did not enable; unknown tool | **AR-TOOL-01** per-tenant allow-list, deny unknown | `Denies_a_tool_not_on_the_tenant_allow_list`, EV-09..11 |
| Model dumps a table or floods its context | **AR-TOOL-02** row and character budget, says when it cut | `OutputBudgetTests` (N and N+1), `A_result_over_the_char_budget...`, EV-12..15 |
| Injection hidden in customer notes | **AR-INJ-01** untrusted-data markers and tripwire flag | `UntrustedContentTests` (EN and PT), EV-16..19 |
| Malformed ids, traversal, SQL in arguments | **AR-VAL-01** validation at the boundary | `Get_invoice_rejects_malformed_ids...`, EV-20 |
| Model writes without a human seeing it; retries duplicate | **AR-WRITE-01** dry run, confirmation token bound to caller and content, idempotency key | `Draft_reminder_*`, EV-21..26 |
| Personal data in logs; no trail of what the agent did | **AR-OBS-01** one audit line per call: ids, hashes, sizes, latency | `Each_call_writes_one_audit_line...`, `Audit_lines_and_all_other_logs_hold_no_personal_data` |
| Backend fails and the model gets an empty list as truth; call hangs | **AR-ERR-01** explicit error, no partial data; timeout per call | `A_database_outage_is_an_explicit_error_not_an_empty_list`, `A_call_that_exceeds_the_timeout...` |

## The Agent-Ready checklist, in plain terms

- **AR-ID-01, identity decides the tenant.** The model never chooses whose data it sees. The login does.
- **AR-ID-02, least privilege per tool.** A token can only reach the tools its scopes cover, and it does not even see the others.
- **AR-DATA-01, isolation in the data layer.** Even a buggy tool cannot read across tenants: every query is filtered, and a query with no tenant fails instead of returning everything.
- **AR-TOOL-01, deny by default.** Each customer gets only the tools you enabled for them. Anything unknown is refused.
- **AR-TOOL-02, bounded output.** Results are capped and say when they are partial, so the agent never mistakes a page for the whole.
- **AR-INJ-01, data is not instructions.** Text typed by customers is labeled as untrusted, and text that tries to talk to the AI is flagged.
- **AR-VAL-01, validate at the door.** Every argument is checked for shape and range before it reaches business logic.
- **AR-WRITE-01, no silent writes.** Changes are previewed first, need an explicit confirmation, are safe to retry, and the only write here is a draft a person still has to send.
- **AR-OBS-01, an audit trail without personal data.** You can answer "what did the agent do, for whom, and when" without storing what it read.
- **AR-ERR-01, fail loudly.** Errors and timeouts are explicit. The agent never gets a half answer that looks complete.

## Architecture

```mermaid
flowchart LR
    Client["MCP client<br/>(Claude, VS Code, agent)"] -->|"HTTPS + Bearer JWT"| Auth

    subgraph Server["ASP.NET Core: AcmeBilling.McpServer"]
        Auth["JwtBearer + MCP auth<br/>401 + resource metadata<br/>AR-ID-01"] --> MCP["MCP endpoint /mcp<br/>Streamable HTTP, stateless"]
        MCP --> ListFilter["tools/list filter<br/>hide what policy denies"]
        MCP --> Guard["Call guard (every tools/call)<br/>policy · timeout · explicit errors · audit"]
        Guard --> Policy["ToolPolicy<br/>scope + tenant allow-list<br/>AR-ID-02, AR-TOOL-01"]
        Guard --> Tools["Tools<br/>validation · output budget<br/>untrusted-data markers"]
        Tools --> Confirm["Confirmation tokens<br/>HMAC, bound to action<br/>AR-WRITE-01"]
        Tools --> Db["BillingDbContext<br/>global tenant filter<br/>AR-DATA-01"]
        Guard --> Audit["Audit log<br/>ids, hashes, sizes<br/>AR-OBS-01"]
    end

    Db --> Sqlite[("SQLite in memory<br/>synthetic data")]
    IdP["OAuth authorization server<br/>(dev issuer locally)"] -.->|"issues tokens"| Client
```

Layout:

```text
src/AcmeBilling.McpServer/
  Auth/         JWT validation, caller identity, dev token issuer, resource metadata
  Data/         entities, DbContext with tenant filters, in-memory SQLite and seed
  Guardrails/   policy, call guard, validation, output budget, untrusted content, confirmations, audit
  Tools/        the five MCP tools
tests/AcmeBilling.McpServer.Tests/   unit, end-to-end (SDK client over in-memory HTTP) and eval harness
evals/scenarios.json                 scripted hostile-agent scenarios
docs/adr/                            decisions
```

## Tests and evals

```bash
dotnet build      # warnings are errors (.NET analyzers, latest-recommended)
dotnet test       # unit + end-to-end + offline evals
```

- **Unit tests** cover each guardrail on its own: policy, timeout, error mapping, audit content, output budget at N and N+1, the injection tripwire in English and Portuguese, the tenant filter.
- **End-to-end tests** start the real server in memory (`WebApplicationFactory`) with real JWT validation, call it with the SDK's `McpClient`, and check each tool's behavior, the 401s, the resource metadata, a simulated database outage and the logs.
- **Offline evals** (`evals/scenarios.json`, 26 scenarios) script a hostile or careless agent: other tenants' ids, missing scopes, disabled and unknown tools, huge limits, wildcard searches, injected notes, forged and swapped confirmation tokens, reused idempotency keys. `EvalHarnessTests` replays each one through the MCP client and grades the outcome deterministically. No model, no network, no API key.

Latest local run (2026-12-04, .NET SDK 10.0.404, Windows): 93 passed, 0 failed (67 tests + 26 eval scenarios); build with 0 warnings.

## Decisions

- [ADR-001: The tenant comes from the token](docs/adr/001-tenant-from-token.md)
- [ADR-002: Deny what is not explicitly allowed](docs/adr/002-deny-unknown.md)
- [ADR-003: Free text crosses an untrusted-data boundary](docs/adr/003-untrusted-data-boundary.md)
- [ADR-004: Offline evals in every build; model evals are optional](docs/adr/004-offline-evals.md)

## What this is not

- No UI, and no real sending: the write tool creates a draft that a person sends from the product.
- No production persistence: SQLite in memory, reseeded on every start. Swap the provider and keep the filters.
- Not every OAuth flow: this is a resource server. Token issuance, consent and dynamic client registration belong to your authorization server.
- The injection tripwire is a heuristic signal, not a filter that makes injection impossible.
- No rate limiting or per-tenant quotas yet.

## Using this pattern in your product

If you run a B2B SaaS on .NET and want customers' AI agents to use your product safely, the controls above are the checklist. **Need this in your product? → [Agent-Ready Assessment](https://gabrielbels.github.io/assessment.html)**: I review your API or MCP surface against the same AR-xx list and hand you a prioritized report.

## License

[MIT](LICENSE) © 2026 Gabriel Belisario
