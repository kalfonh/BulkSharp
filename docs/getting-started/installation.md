# Installation

BulkSharp packages are published to **GitHub Packages**. Support for nuget.org is coming soon; until then, add the GitHub Packages feed once before running `dotnet add package`.

## 1. Create a token

GitHub Packages requires authentication, even for public packages. Create a [personal access token (classic)](https://github.com/settings/tokens) with the `read:packages` scope.

## 2. Add the feed

Either register it from the command line:

```bash
dotnet nuget add source "https://nuget.pkg.github.com/kalfonh/index.json" \
  --name bulksharp \
  --username YOUR_GITHUB_USERNAME \
  --password YOUR_TOKEN \
  --store-password-in-clear-text
```

Or add it to a `nuget.config` next to your solution, reading the token from an environment variable so it stays out of source control:

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    <add key="bulksharp" value="https://nuget.pkg.github.com/kalfonh/index.json" />
  </packageSources>
  <packageSourceCredentials>
    <bulksharp>
      <add key="Username" value="YOUR_GITHUB_USERNAME" />
      <add key="ClearTextPassword" value="%BULKSHARP_FEED_TOKEN%" />
    </bulksharp>
  </packageSourceCredentials>
</configuration>
```

In CI, store the token as a secret and expose it as `BULKSHARP_FEED_TOKEN`.

## 3. Add the packages

```bash
dotnet add package BulkSharp
```

Add the other packages you need the same way:

| Package | Use it for |
|---|---|
| `BulkSharp` | Core library and in-process processing (start here) |
| `BulkSharp.Api` | REST endpoints for building your own UI |
| `BulkSharp.Dashboard` | Built-in Blazor dashboard |
| `BulkSharp.Data.EntityFramework` | SQL Server persistence |
| `BulkSharp.Files.S3` | Amazon S3 file storage |
| `BulkSharp.Gateway` | Gateway in front of several BulkSharp services |

Next: [Quick Start](quick-start.md).
