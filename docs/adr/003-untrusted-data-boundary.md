# ADR-003: Free text crosses an untrusted-data boundary

**Status:** Accepted

## Context

Customer notes and similar fields are written by people outside the vendor's control. When a tool returns them, the model reads them in the same context as its instructions. That is the indirect prompt injection path.

## Decision

Every free-text field leaves the server wrapped in `<untrusted-data>` markers, with marker look-alikes in the text neutralized so it cannot close the boundary early. A tripwire looks for text that addresses an AI (instruction overrides, role changes, bulk exfiltration, prompt markup) in English and Portuguese, and sets `flagged` on the field and `untrustedContentFlagged` on the result. The text is still returned: the server never obeys it, and hiding it would also hide legitimate notes.

Tool descriptions tell the model to treat marked content as data.

## Consequences

- Detection is a heuristic tripwire, not a guarantee. The real defenses are structural: the tenant comes from the token, writes need confirmation, sending is outside the server.
- The flag gives the client (and its reviewers) a signal to log, highlight or block.
- Tested by `UntrustedContentTests` and evals EV-16 to EV-19.
