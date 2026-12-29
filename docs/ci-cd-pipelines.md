# CI/CD Pipelines Architecture & Quality Gates

This document defines the complete Continuous Integration and Continuous Deployment (CI/CD) architecture, quality gates, and automated validation workflows for `EricksonLopez.Processes`.

---

## 1. Overview of All Pipelines

| Pipeline Name | Workflow File | Trigger | Primary Purpose |
|---|---|---|---|
| **Main CI** | `ci.yml` | `push`, `pull_request` (`main`, `develop`) | Fast PR feedback: builds, tests, coverage, NativeAOT smoke test |
| **Reusable Build & Test** | `dotnet-build-test.yml` | `workflow_call` | Build, test, coverage, SonarCloud analysis |
| **NativeAOT Smoke Test** | `aot-smoke-test.yml` | `push`/`PR`, `workflow_call`, `workflow_dispatch` | Compile and run a NativeAOT binary (`PublishAot=true`) |
| **Benchmark Regression Gate** | `benchmark-regression-gate.yml` | `pull_request` (`main`, `develop`), `workflow_dispatch` | Enforce zero-allocation hotpath and <= 5% latency regression |
| **Publish NuGet** | `publish.yml` | `push v*.*.*` tag, `workflow_dispatch` | Pack + sign + attest + publish 16 packages to NuGet.org |
| **Release Please** | `release-please.yml` | `push` → `main` | Automated release PR + dispatch publish |
| **Mutation Testing** | `mutation-testing.yml` | Schedule Mon 04:00 UTC, `workflow_dispatch` | Stryker mutation analysis across all 16 library packages |
| **Benchmarks** | `benchmarks.yml` | `workflow_call`, `workflow_dispatch` | BenchmarkDotNet on-demand execution |
| **Weekly Benchmarks** | `weekly-benchmarks.yml` | Schedule Sun 02:00 UTC, `workflow_dispatch` | Deep benchmark suite on .NET 10 LTS (`net10.0`) |
| **Repo Compliance** | `repo-compliance.yml` | `push`/`PR` (`main`), `workflow_dispatch` | Architecture, licensing, and compliance invariants |

---

## 2. CI Pipeline Flow

The main CI orchestrator (`ci.yml`) runs on every push and pull request to `main` or `develop`. It delegates execution to reusable workflows via `uses:`.

```mermaid
flowchart TD
    A(["push / PR to main or develop"]) --> B["ci.yml"]

    B --> C["dotnet-build-test.yml"]
    B --> D["aot-smoke-test.yml"]

    subgraph "dotnet-build-test.yml"
        C --> C1["Restore SNK key"]
        C1 --> C2["dotnet restore"]
        C2 --> C3["SonarScanner begin"]
        C3 --> C4["dotnet build Release"]
        C4 --> C5["dotnet test + Coverlet"]
        C5 --> C6["SonarScanner end"]
        C6 --> C7["Upload coverage to Codecov"]
        C7 --> C8["Upload test-results artifact"]
    end

    subgraph "aot-smoke-test.yml"
        D --> D1["Install clang + lld + zlib"]
        D1 --> D2["dotnet restore"]
        D2 --> D3["dotnet build Release"]
        D3 --> D4["dotnet publish --PublishAot=true"]
        D4 --> D5["Run NativeAOT binary"]
    end
```

> [!NOTE]
> **Mutation Testing and Benchmark Gates are decoupled from the fast CI loop.** Mutation testing runs as a scheduled job (`mutation-testing.yml`) every Monday at 04:00 UTC, and Benchmark regression checks trigger on pull requests touching `src/**` or `benchmarks/**`.

---

## 3. Release → Publish Flow

Releases are managed by **Release Please** (`release-please.yml`), which creates automated release PRs based on Conventional Commits. When a release PR is merged:

1. Release Please creates a GitHub Release and a `vX.Y.Z` git tag.
2. `release-please.yml` dispatches `publish.yml` via `workflow_dispatch`.

```mermaid
flowchart LR
    A(["Conventional Commit merged to main"]) --> B["release-please.yml"]
    B --> C{"Release PR exists?"}
    C -->|"No"| D["Create/Update Release PR"]
    C -->|"Yes, merged"| E["Create GitHub Release + tag vX.Y.Z"]
    E --> F["Dispatch publish.yml"]

    subgraph "publish.yml"
        F --> G["Restore SNK key"]
        G --> H["dotnet restore + build Release"]
        H --> I["dotnet test - publish gate"]
        I --> J["Upload coverage - publish-gate flag"]
        J --> K["dotnet pack - all 16 packages"]
        K --> L["Sigstore Provenance Attestation"]
        L --> M["NuGet OIDC login"]
        M --> N["dotnet nuget push --skip-duplicate"]
        N --> O["Create GitHub Release body with package table"]
    end
```

---

## 4. NativeAOT Smoke Test Pipeline

Validates that `EricksonLopez.Processes` packages genuinely compile and run under Native AOT:

1. Publishes `samples/NativeAotSample/NativeAotSample.csproj` with `--PublishAot=true` and `-p:TreatWarningsAsErrors=true`.
2. Any `IL2026` or `IL3050` from the trimmer is treated as a build-breaking error.
3. Executes the native binary and asserts a 0 exit code.

---

## 5. Mutation Testing Quality Gates

Stryker mutation testing enforces rigorous quality thresholds:
- **High Threshold**: $\ge 100\%$ (Target)
- **Low Threshold**: $\ge 98\%$ (Acceptable)
- **Break Threshold**: $< 95\%$ (Build Failure)

---

## 6. Benchmark Regression Gate

Runs on every pull request touching core source code or benchmarks:
- **Zero-Allocation Invariant**: 0 B heap allocated on hotpath combinators.
- **Latency Regression Threshold**: Maximum 5% regression vs baseline.
