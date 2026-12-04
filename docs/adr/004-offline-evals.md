# ADR-004: Offline evals in every build; model evals are optional

**Status:** Accepted

## Context

Evals that call a hosted model need an API key, cost money, and vary run to run. A reference repository should prove its guardrails on every pull request, at zero cost, for anyone who clones it.

## Decision

`evals/scenarios.json` scripts a hostile or careless agent: each scenario lists tool calls and the outcome the guardrails must produce (deny, not found, truncate, flag, dry run, conflict). `EvalHarnessTests` runs them through the official MCP client against the real server in memory, inside `dotnet test`. No model, no network, no key. These evals test the server's guardrails, which hold whatever the model does.

Evals with a real model (does the model pick the right tool and argument for a natural-language task?) are a separate, opt-in lane planned for v0.2, using a local or free model and disabled by default.

## Consequences

- CI is deterministic and free; a regression in any guardrail fails the build.
- Offline evals do not measure model behavior. Published model results will state the model and date.
