# Contributing to BulkSharp

We welcome contributions to BulkSharp! This document provides guidelines for contributing to the project.

## Getting Started

1. Fork the repository
2. Clone your fork locally
3. Create a feature branch from `main`
4. Make your changes
5. Add tests for your changes
6. Ensure all tests pass
7. Submit a pull request

## Development Setup

### Prerequisites

- .NET 10 SDK (pinned in `global.json`); install the .NET 8 and 9 runtimes as well to run the `net8.0` and `net9.0` tests
- Visual Studio 2022 or VS Code with C# extension

### Building the Project

```bash
dotnet restore
dotnet build
```

This builds every project in `BulkSharp.sln`, for every target framework (`net8.0`, `net9.0`, `net10.0`),
on the .NET 10 SDK. Add `-f net10.0` to `dotnet test` to run one framework only. The Aspire AppHost sample
(`samples/BulkSharp.Sample.Production.AppHost`) is left out of the solution's build configuration. It currently
fails the SDK's NuGet audit (advisories against Aspire 13.1.2) until its packages are updated; after that, build
or run it directly:

```bash
dotnet run --project samples/BulkSharp.Sample.Production.AppHost
```

### Package versions

Every package version lives in `Directory.Packages.props` (Central Package Management). Project files
reference packages without a `Version`. Use exact versions, never floating ones such as `8.*`. Packages that
ship with .NET (`Microsoft.Extensions.*`, EF Core, ASP.NET Core) have one version per target framework, in the
conditional groups of that file; add a group there when adding a framework.

Restore audits direct and transitive packages (`NuGetAuditMode=all`), and any advisory fails the build. Fix it
by raising the package, or the package that brings it in, to a patched version; don't suppress the advisory.

### Running Tests

```bash
dotnet test                              # All tests
dotnet test --filter Category=Unit       # Unit tests only
dotnet test --filter Category=Integration # Integration tests only
```

E2E tests require Docker with SQL Server. They are excluded from CI.

### Running Samples

```bash
dotnet run --project samples/BulkSharp.Sample.UserImport
dotnet run --project samples/BulkSharp.Sample.Dashboard
```

## Project Structure

```
src/
  BulkSharp/                          # Meta-package: entry point, builders, DI
  BulkSharp.Core/                     # Abstractions, domain models, attributes
  BulkSharp.Processing/               # Processing engine, data formats, storage, scheduling
  BulkSharp.Data.EntityFramework/  # EF Core repositories for SQL persistence
  BulkSharp.Files.S3/               # Amazon S3 file storage provider
  BulkSharp.Dashboard/                # Blazor Server monitoring UI (Razor Class Library)

samples/
  BulkSharp.Sample.UserImport/        # Console app with regular and step-based operations
  BulkSharp.Sample.Dashboard/         # ASP.NET Core app with dashboard integration
  BulkSharp.Sample.Production/        # Production-like app with Aspire, EF, S3, OpenTelemetry
  BulkSharp.Sample.Production.AppHost/ # Aspire AppHost orchestrator

tests/
  BulkSharp.UnitTests/
  BulkSharp.IntegrationTests/
  BulkSharp.E2ETests/
  BulkSharp.Dashboard.Tests/
  BulkSharp.ArchitectureTests/
```

## Key Abstractions

| Interface | Purpose |
|-----------|---------|
| `IBulkRowOperation<TMetadata, TRow>` | Define validation and processing for a bulk operation |
| `IBulkPipelineOperation<TMetadata, TRow>` | Multi-step operation with ordered steps and retry |
| `IBulkStep<TMetadata, TRow>` | A single processing step with name and retry count |
| `IBulkMetadata` | Marker interface for operation metadata |
| `IBulkRow` | Marker interface for row data |
| `IBulkOperationService` | Create, query, and cancel operations |
| `IFileStorageProvider` | File storage abstraction |
| `IBulkScheduler` | Operation scheduling abstraction |

## Code Style

- Follow Microsoft's C# coding conventions
- Use the provided `.editorconfig` settings
- Ensure code analysis warnings are addressed
- Add XML documentation for public APIs

## Pull Request Guidelines

1. **Keep PRs focused**: One feature or bug fix per PR
2. **Write clear commit messages**: Use conventional commit format
3. **Add tests**: All new functionality should have corresponding tests
4. **Update documentation**: Update relevant documentation for your changes, and add an entry under `## [Unreleased]` in CHANGELOG.md for anything a user would notice
5. **Follow the template**: Use the provided PR template (`.github/pull_request_template.md`)

## Commit Message Format

We follow the [Conventional Commits](https://www.conventionalcommits.org/) specification:

```
<type>[optional scope]: <description>

[optional body]

[optional footer(s)]
```

Types:
- `feat`: A new feature
- `fix`: A bug fix
- `docs`: Documentation only changes
- `style`: Changes that do not affect the meaning of the code
- `refactor`: A code change that neither fixes a bug nor adds a feature
- `perf`: A code change that improves performance
- `test`: Adding missing tests or correcting existing tests
- `chore`: Changes to the build process or auxiliary tools

## Testing Guidelines

- Write unit tests for all business logic
- Write integration tests for end-to-end scenarios
- Use meaningful test names that describe the scenario
- Follow the Arrange-Act-Assert pattern
- Mock external dependencies

## Documentation

- Update README.md for user-facing changes
- Add XML documentation for public APIs
- Include code examples in documentation

## Release Process

1. Update `Version` in `Directory.Build.props`
2. In CHANGELOG.md, rename `## [Unreleased]` to the new version and date, and start a new empty `## [Unreleased]` section above it
3. Create a release PR
4. Tag the release after merging (e.g., `git tag v0.9.0-beta.2`)
5. CI publishes NuGet packages to GitHub Packages automatically (nuget.org publishing is coming soon)

## Project Status and Planning

- [docs/project/STATUS.md](docs/project/STATUS.md): current readiness scorecard, risks and verdict. Update it in any PR that changes a rating.
- [ROADMAP.md](ROADMAP.md): ranked proposals and release plan. A PR that implements a roadmap item names its `R-` ID and updates its status in the same PR.
- Picking up a roadmap item: take only one whose `roadmap` issue has neither the `in progress` label nor a linked open PR. Add `in progress`, comment `Claimed by <your name or tool>`, push a branch named `r-<nnn>-<short-name>` and open a draft PR referencing the issue straight away. To release it, remove the label and comment. AI tools follow the same rule; they all work as the owner's account, so the assignee doesn't show who has an item.
- [docs/project/decisions/](docs/project/decisions/): architecture decision records. Dropped roadmap items get one too.
- [docs/project/system-map.md](docs/project/system-map.md): packages, runtime flow, durability and routes. Update it when the architecture changes.

## Questions?

If you have questions about contributing, please check existing issues or create a new one.