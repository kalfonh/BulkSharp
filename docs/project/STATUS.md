# BulkSharp status

> **Last reviewed:** 2026-12-20 against `main` at `bf07966`.
> **Evidence:** [system map](system-map.md) (Phase 1, code reading) and
> [Phase 2 reproduction tests and measurements](evidence/2026-12-20-phase2-repro.md) (run against SQL Server 2022).
> **Roadmap:** proposals that address these gaps are in [ROADMAP.md](../../ROADMAP.md).

## At a glance

| | |
|---|---|
| Latest release | 0.2.0 (2026-08-09) |
| Target frameworks | `net8.0` only. **.NET 8 reached end of support on 2026-11-10** ([dotnet/core releases index](https://github.com/dotnet/core/blob/main/release-notes/releases-index.json)); .NET 10 and 11 are the supported releases |
| Distribution | GitHub Packages only (`nuget.pkg.github.com/kalfonh`); nothing on nuget.org |
| Tests | 446, all passing, 3 runs without flakes; none use a real SQL Server or more than one instance |
| CI | Build, test, pack and sample validation on .NET 8; publish on `v*` tags |

## Verdict

**Not ready for general production use.** It is usable today only for a narrow workload: **one application instance**, trusted internal users, row processing that is **safe to run twice**, files of up to roughly 100k rows (about 75 s at 1 300 rows/s on SQL Server), and an operator who can fix a stuck operation by hand. It is not ready for horizontally scaled deployments, imports that must survive a deploy, or adopters who need nuget.org, a supported runtime, or a schema upgrade path.

## Scorecard

Ratings: **Ready** / **Partly** / **Not ready**. "R1" etc. refer to the [Phase 2 evidence](evidence/2026-12-20-phase2-repro.md); "Surprise N" to [system map §7](system-map.md#7-surprises-code-docs-and-tests-disagree).

| Dimension | Rating | Evidence | Gap | Last checked |
|---|---|---|---|---|
| Correctness | **Not ready** | 446 tests pass; R1, R3, R7 | When two instances pick up the same operation, 29 of 30 ended `Validating` (stuck) or `Failed` though all rows ran (R1). Cancel from another process is ignored: the worker processed all 100 rows after cancel (R3). A 150-char `createdBy` that the API accepts fails in SQL (R7a). No test covers SQL Server, multiple instances, or cancelling a running parallel operation. Reported by the R-007 test work and not yet in `main`: cancel is ignored during `Validating`, and cancelling a parallel operation marks in-flight and unstarted rows `Failed`. | 2026-12-20 |
| Durability and recovery | **Not ready** | R4, R5, R6, R7b; Surprises 4, 5, 11 | Host shutdown records in-flight operations as `Cancelled`, which is terminal and cannot be resumed (R4). Operations that crash in `Validating` are never recovered (R5). A long error message leaves the op `Validating` because the final write fails (R7b). Row side effects can run without a success record, so retry re-runs them (R6), and row idempotency is not documented as a requirement. Reported by the R-007 test work: every paged recovery loop (scheduler stuck-op recovery, orphaned-signal recovery passes 1 and 2) marks items `Failed` while paging on the same filter, so it skips items beyond the first page. | 2026-12-20 |
| Scalability | **Partly** | Throughput table; R1, R5; Surprises 8, 12 | Good: streaming is linear and memory stays bounded (530 MB peak, 100k rows, 8-way). Gaps: multiple instances sharing SQL Server are unsafe (R1, R5: a new instance fails a peer's running op); 1M rows ≈ 12.5 min parallel (projection); retry loads all row records into memory; signals only find the first 1000 waiting rows; row filtering caps at 10 000; in-memory stores are quadratic. | 2026-12-20 |
| Performance | **Not ready** | No benchmark project or load script in the repo | The only numbers are this review's manual baseline. Parsing, row persistence and flush batching have never been measured in the repo. | 2026-12-20 |
| Security | **Partly** | `WebApplicationExtensions.cs:54-84`; `BasicFileStorageProvider.cs:27-34`; vulnerability scan (system map §5); R9 | Good: separate read/operate policies, attribution from the principal, file name sanitizing and base-path check, 100 MB upload cap. Gaps: endpoints are **anonymous unless a policy is passed**; no per-operation ownership (any reader can download any file); EF Core 8.0.0 brings in `Microsoft.Data.SqlClient` 5.1.1 (High), `System.Formats.Asn1` 5.0.0 (High) and others; the gateway retries `POST /api/bulks` (3 POSTs for one request, R9), which can create duplicate operations; CI grants `packages: write` to PR builds. **(guess)** Kestrel's default 30 MB body limit blocks uploads under the 100 MB `MaxFileSizeBytes` unless the host raises it; not documented. | 2026-12-20 |
| Operability | **Partly** | 88 `LoggerMessage` definitions; `BulkSharpDiagnostics.cs`; Surprises 10, 13 | Good: structured, source-generated logging. Gaps: one trace span, no `Meter`/metrics, no health check for the processing host or database; event pruning cannot be called by hosts (internal class); row records and stored files have no retention at all. | 2026-12-20 |
| Data and schema | **Not ready** | `docs/guides/database-setup.md:7`; no migrations in repo; sample uses `EnsureCreated` | No supported way to create or upgrade the schema; no 0.1 → 0.2 upgrade step for `BulkOperationEvents`; column lengths disagree with API validation. | 2026-12-20 |
| API stability | **Partly** | OpenAPI with operation IDs; route conformance test; CHANGELOG marks breaking changes | No public API baseline (`PublicApiAnalyzers`); `CS1591` suppressed, so public members can ship undocumented; OpenAPI document is always `v1`; several dead public options (`HttpRetryCount`, circuit-breaker settings). | 2026-12-20 |
| Packaging and distribution | **Not ready** | `ci.yml` publish job; nuget.org 404; system map §5 | Not on nuget.org, so `dotnet add package BulkSharp` fails; only target is an end-of-support runtime; floating versions (`3.*`, `8.*`, `1.*`) make builds non-reproducible; symbol packages built but not pushed. Good: SourceLink, package README and metadata on all 8 packages. | 2026-12-20 |
| Developer experience | **Partly** | `README.md:16`; root build NETSDK1045; CI builds all samples | The quick start fails at step 1 (package not found); `dotnet build` at the root fails on the pinned SDK; several guides name APIs that do not exist (system map §6). Good: samples build in CI against packed packages; 29 guides and an API reference site. | 2026-12-20 |
| Project health | **Partly** | `CONTRIBUTING.md`, `SECURITY.md`, `CHANGELOG.md`, `.github/` | Good: contributing guide, security policy with private reporting, Keep a Changelog. Gaps: `SECURITY.md` lists only 0.1.x as supported; no "Unreleased" changelog section; no issue or PR templates; no Dependabot; no support policy for runtimes (proposed in [ADR 0004](decisions/0004-target-frameworks.md)). | 2026-12-20 |

## Top five risks for a production adopter

1. **Running more than one instance corrupts operation state.** Racing instances leave operations stuck in `Validating` or wrongly `Failed` (R1), and a starting instance fails its peers' running operations (R5). The production guide recommends horizontal scaling (`docs/guides/production.md:124`).
2. **A deploy or crash ends in-flight imports with no resume, and retry can repeat side effects.** Shutdown marks them `Cancelled` (R4), a crash in validation leaves them stuck (R5), and rows whose side effects ran without a success record are retried (R6).
3. **Unsupported runtime and known-vulnerable dependencies.** `net8.0` only, out of support since 2026-11-10; High-severity advisories in the SQL Server client stack, which CI does not catch because NuGet audit only checks direct references on this SDK.
4. **No schema lifecycle.** No migrations or scripts, no upgrade path between versions, and API/column mismatches that fail at write time (R7).
5. **Cannot be installed the way the docs say.** Packages are only on GitHub Packages, which needs a token even for public consumption, while every install instruction points to nuget.org.

## Phase 1 corrections

Two Phase 1 guesses were wrong or incomplete, and the system map has been corrected:

- *Surprise 1* guessed that rows would be processed twice; R1 shows rows ran once but the operation's state is corrupted.
- *Surprise 6* said row-record flush failures were silent; R6 shows the operation is failed. The real problem is that side effects already ran.
