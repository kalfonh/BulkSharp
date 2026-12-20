# 0003. Publish packages to nuget.org

- **Status:** Proposed
- **Date:** 2026-12-20
- **Roadmap:** R-001

## Context

CI pushes packages only to GitHub Packages (`.github/workflows/ci.yml`, publish job). Every install instruction
(`README.md:16`, the getting-started guides, the docs site) uses `dotnet add package BulkSharp`, which resolves
against nuget.org, where no BulkSharp package exists (flat-container index returns 404). GitHub Packages requires
authentication even to consume public packages. Symbol packages are built but not pushed.

## Decision

Publish all packages and `.snupkg` symbols to nuget.org on `v*` tags, using an API key scoped to the `BulkSharp.*`
prefix (or nuget.org trusted publishing). Keep pushing to GitHub Packages as a secondary feed. Reserve the
`BulkSharp` ID prefix on nuget.org. Validate the pipeline with a prerelease (`0.3.0-preview.1`) first.

## Alternatives

- **GitHub Packages only, and change the docs:** every consumer needs a PAT and a `nuget.config` change; a
  serious barrier for a library. Rejected.
- **Manual pushes:** not repeatable or auditable. Rejected.

## Consequences

- Owner action: create the nuget.org account or organization, reserve the prefix, add the secret.
- nuget.org versions are permanent (they can only be unlisted), so the release checklist must be followed.
- Install docs become correct without per-consumer setup.
