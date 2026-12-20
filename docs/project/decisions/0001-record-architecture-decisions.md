# 0001. Record architecture decisions

- **Status:** Accepted
- **Date:** 2026-12-20

## Context

BulkSharp's design choices have lived in commit messages, code comments and CHANGELOG notes. The
production-readiness review (see `docs/project/`) needs a durable place to record why a direction was
chosen and why a roadmap item was dropped.

## Decision

Record significant design decisions, and every `dropped` roadmap item, as short ADRs in
`docs/project/decisions/NNNN-title.md` with: status, date, context, decision, alternatives, consequences.
Statuses: `Proposed`, `Accepted`, `Superseded by NNNN`, `Rejected`. A PR that implements a decision moves it
from `Proposed` to `Accepted`.

## Alternatives

- GitHub Discussions or issues only: not versioned with the code, hard to find later.
- Design notes in the DocFX site: user-facing, wrong audience.

## Consequences

Contributors read `decisions/` before changing an area it covers. ROADMAP items link the ADR that shapes them.
