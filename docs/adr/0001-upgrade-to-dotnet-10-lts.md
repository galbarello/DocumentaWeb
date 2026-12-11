# ADR-0001: Upgrade Solution to .NET 10 LTS & Modern Build System

- **Status:** Accepted
- **Date:** 2026-12-11

## Context

DocumentaWeb was originally created in October 2013 using MonoDevelop / Visual Studio 2010 (`ToolsVersion="4.0"`, non-SDK `.csproj`, `System.Web`, GAC-referenced NUnit, and `Documenta.userprefs`). It could not build on modern `.NET` SDKs, relied on removed APIs (`System.Web`, `BinaryFormatter` / `[Serializable]` `SYSLIB0051`), and had no NuGet package management.

At the time of evaluation, **.NET 10 (LTS)** (`10.0.401` SDK installed locally) and **.NET 11 (STS)** were active, both supported through November 14, 2028.

## Decision

1. **Archive legacy baseline:** Preserve the original 2013 codebase unmodified on the `net40` Git branch (`b0c5730`) before modernizing via Pull Requests into `master`.
2. **Target `.NET 10 LTS` (`net10.0`, C# 14):** Standardize all projects via root `Directory.Build.props` with `<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`, `<AnalysisLevel>latest</AnalysisLevel>`, and `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>`.
3. **Adopt SDK-style projects, `.slnx`, and Central Package Management:**
   - Replace `Documenta.sln`, `Documenta.userprefs`, and manual `Properties/AssemblyInfo.cs` files with `Documenta.slnx` and SDK-style `.csproj` files.
   - Manage all NuGet versions centrally in `Directory.Packages.props` with `<CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>` (including pinning `Microsoft.Extensions.Validation` `10.0.16` to remediate `GHSA-rqwp-67g9-2w53`).
4. **Upgrade test stack:** Adopt `Microsoft.NET.Test.Sdk 18.13.0`, `NUnit 4.6.1`, `NUnit3TestAdapter 6.4.0`, `NUnit.Analyzers 4.15.0`, and replace the 954-line vendored `CompareObjects.cs` with `CompareNETObjects 4.85.0`.

## Alternatives Considered

- **Target `.NET 11 STS`:** Requires installing a new local SDK first while offering the same end-of-support date (Nov 2028) as `.NET 10 LTS`. Deferred until `.NET 11` specific language/runtime features are needed.
- **Minimal lift-and-shift (keep `.sln`, sync APIs, and `Documenta.Infraestructure` spelling):** Preserves historical quirks and technical debt on a greenfield-sized codebase with no external downstream consumers.

## Consequences

### Positive
- Clean cross-platform builds and tests (`dotnet build` / `dotnet test`) with zero warnings and automated NuGet vulnerability auditing.
- Simplified `.csproj` files and deterministic builds.
- Historical `.NET 4.0` code remains permanently accessible on `origin/net40`.

### Trade-offs & Follow-ups
- Breaking namespace/API changes relative to the 2013 commit (acceptable since `net40` archives the legacy code and no external packages depend on it).
- Future `.NET 11` / `.NET 12` upgrades will only require updating `<TargetFramework>` in `Directory.Build.props` and base Docker image tags.
