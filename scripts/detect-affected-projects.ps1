# Copyright (c) Erickson Lopez. MIT License.
<#
.SYNOPSIS
    Detects which packages are affected by a Git diff (e.g. Pull Request vs main).
.DESCRIPTION
    Analyzes changed files between a base commit and head commit.
    Categorizes changes to determine:
    1. Whether production C# code or tests were modified (skipping Stryker if docs-only).
    2. Which specific package(s) were modified, building a targeted matrix for Stryker.
.PARAMETER BaseRef
    Base git reference (default: "origin/main").
.PARAMETER HeadRef
    Head git reference (default: "HEAD").
.PARAMETER RunAll
    Forces inclusion of all packages regardless of git diff (useful for main push, schedule, or manual release).
.PARAMETER RunAllMode
    String boolean override for GitHub Actions expressions.
#>

[CmdletBinding()]
param (
    [string]$BaseRef = "origin/main",
    [string]$HeadRef = "HEAD",
    [switch]$RunAll,
    [string]$RunAllMode = "false"
)

$ErrorActionPreference = "Stop"

$shouldRunAll = $RunAll.IsPresent -or ($RunAllMode -eq "true" -or $RunAllMode -eq "True" -or $RunAllMode -eq "1" -or $RunAllMode -eq "all")

$packageMap = [ordered]@{
    "Core" = @{
        patterns = @("src/EricksonLopez.Processes/", "tests/EricksonLopez.Processes.Tests/")
        config = "stryker-config.json"
        outputDir = "StrykerOutput/core"
        artifact = "stryker-report-core"
    }
    "Abstractions" = @{
        patterns = @("src/EricksonLopez.Processes.Abstractions/", "tests/EricksonLopez.Processes.Tests/")
        config = "stryker-abstractions-config.json"
        outputDir = "StrykerOutput/abstractions"
        artifact = "stryker-report-abstractions"
    }
    "DependencyInjection" = @{
        patterns = @("src/EricksonLopez.Processes.DependencyInjection/", "tests/EricksonLopez.Processes.Tests/")
        config = "stryker-dependencyinjection-config.json"
        outputDir = "StrykerOutput/dependencyinjection"
        artifact = "stryker-report-dependencyinjection"
    }
    "Generator" = @{
        patterns = @("src/EricksonLopez.Processes.Generator/", "tests/EricksonLopez.Processes.Generator.Tests/")
        config = "stryker-generator-config.json"
        outputDir = "StrykerOutput/generator"
        artifact = "stryker-report-generator"
    }
    "SystemTextJson" = @{
        patterns = @("src/EricksonLopez.Processes.SystemTextJson/", "tests/EricksonLopez.Processes.Tests/")
        config = "stryker-systemtextjson-config.json"
        outputDir = "StrykerOutput/systemtextjson"
        artifact = "stryker-report-systemtextjson"
    }
    "Testing" = @{
        patterns = @("src/EricksonLopez.Processes.Testing/", "tests/EricksonLopez.Processes.Tests/")
        config = "stryker-testing-config.json"
        outputDir = "StrykerOutput/testing"
        artifact = "stryker-report-testing"
    }
    "Outbox" = @{
        patterns = @("src/EricksonLopez.Processes.Outbox/", "tests/EricksonLopez.Processes.Outbox.Tests/")
        config = "stryker-outbox-config.json"
        outputDir = "StrykerOutput/outbox"
        artifact = "stryker-report-outbox"
    }
    "Mediator" = @{
        patterns = @("src/EricksonLopez.Processes.Mediator/", "tests/EricksonLopez.Processes.Mediator.Tests/")
        config = "stryker-mediator-config.json"
        outputDir = "StrykerOutput/mediator"
        artifact = "stryker-report-mediator"
    }
    "Events" = @{
        patterns = @("src/EricksonLopez.Processes.Events/", "tests/EricksonLopez.Processes.Events.Tests/")
        config = "stryker-events-config.json"
        outputDir = "StrykerOutput/events"
        artifact = "stryker-report-events"
    }
    "StoragePostgreSql" = @{
        patterns = @("src/EricksonLopez.Processes.Storage.PostgreSql/", "tests/EricksonLopez.Processes.Storage.PostgreSql.Tests/")
        config = "stryker-storagepostgresql-config.json"
        outputDir = "StrykerOutput/storagepostgresql"
        artifact = "stryker-report-storagepostgresql"
    }
    "StorageSqlServer" = @{
        patterns = @("src/EricksonLopez.Processes.Storage.SqlServer/", "tests/EricksonLopez.Processes.Storage.SqlServer.Tests/")
        config = "stryker-storagesqlserver-config.json"
        outputDir = "StrykerOutput/storagesqlserver"
        artifact = "stryker-report-storagesqlserver"
    }
    "StorageSqlite" = @{
        patterns = @("src/EricksonLopez.Processes.Storage.Sqlite/", "tests/EricksonLopez.Processes.Storage.Sqlite.Tests/")
        config = "stryker-storagesqlite-config.json"
        outputDir = "StrykerOutput/storagesqlite"
        artifact = "stryker-report-storagesqlite"
    }
    "StorageMySql" = @{
        patterns = @("src/EricksonLopez.Processes.Storage.MySql/", "tests/EricksonLopez.Processes.Storage.MySql.Tests/")
        config = "stryker-storagemysql-config.json"
        outputDir = "StrykerOutput/storagemysql"
        artifact = "stryker-report-storagemysql"
    }
    "StorageMariaDb" = @{
        patterns = @("src/EricksonLopez.Processes.Storage.MariaDb/", "tests/EricksonLopez.Processes.Storage.MariaDb.Tests/")
        config = "stryker-storagemariadb-config.json"
        outputDir = "StrykerOutput/storagemariadb"
        artifact = "stryker-report-storagemariadb"
    }
    "StorageOracle" = @{
        patterns = @("src/EricksonLopez.Processes.Storage.Oracle/", "tests/EricksonLopez.Processes.Storage.Oracle.Tests/")
        config = "stryker-storageoracle-config.json"
        outputDir = "StrykerOutput/storageoracle"
        artifact = "stryker-report-storageoracle"
    }
    "Analyzers" = @{
        patterns = @("src/EricksonLopez.Processes.Analyzers/", "tests/EricksonLopez.Processes.Generator.Tests/")
        config = "stryker-analyzers-config.json"
        outputDir = "StrykerOutput/analyzers"
        artifact = "stryker-report-analyzers"
    }
}

$globalTriggers = @("Directory.Build.props", "Directory.Packages.props", "EricksonLopez.Processes.slnx", ".editorconfig")

$hasCodeChanges = $false
$allAffected = $false
$affectedPackages = [System.Collections.Generic.HashSet[string]]::new()

if ($shouldRunAll) {
    Write-Host "Forced RunAll mode enabled: running Stryker across all $($packageMap.Count) packages." -ForegroundColor Cyan
    $hasCodeChanges = $true
    $allAffected = $true
    foreach ($pkg in $packageMap.Keys) {
        [void]$affectedPackages.Add($pkg)
    }
} else {
    $changedFiles = @()
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = "Continue"

    try {
        $rawOutput = git diff --name-only "$BaseRef...$HeadRef" 2>&1
        $changedFiles = @($rawOutput | Where-Object { $_ -is [string] -and $_ -notmatch '^(warning:|fatal:)' -and $_.Trim() -ne "" })

        if ($LASTEXITCODE -ne 0 -or $changedFiles.Count -eq 0) {
            $rawOutput2 = git diff --name-only "$BaseRef" "$HeadRef" 2>&1
            $changedFiles = @($rawOutput2 | Where-Object { $_ -is [string] -and $_ -notmatch '^(warning:|fatal:)' -and $_.Trim() -ne "" })
        }
    } catch {
        $changedFiles = @()
    }

    if ($changedFiles.Count -eq 0) {
        try {
            $rawOutput3 = git diff --name-only HEAD 2>&1
            $changedFiles = @($rawOutput3 | Where-Object { $_ -is [string] -and $_ -notmatch '^(warning:|fatal:)' -and $_.Trim() -ne "" })
        } catch {
            $changedFiles = @()
        }
    }
    $ErrorActionPreference = $prevEap

    Write-Host "Evaluating $(($changedFiles | Measure-Object).Count) changed file(s)..." -ForegroundColor Cyan

    foreach ($file in $changedFiles) {
        $norm = $file.Replace("\", "/")

        foreach ($gt in $globalTriggers) {
            if ($norm -eq $gt) {
                $hasCodeChanges = $true
                $allAffected = $true
                Write-Host "  Trigger: Global file modified -> $norm" -ForegroundColor Yellow
            }
        }

        foreach ($pkg in $packageMap.Keys) {
            foreach ($pat in $packageMap[$pkg].patterns) {
                if ($norm.StartsWith($pat)) {
                    $hasCodeChanges = $true
                    [void]$affectedPackages.Add($pkg)
                    Write-Host "  Trigger: $pkg affected by -> $norm" -ForegroundColor Green
                }
            }
        }
    }

    if ($allAffected) {
        foreach ($pkg in $packageMap.Keys) {
            [void]$affectedPackages.Add($pkg)
        }
    }
}

$matrixInclude = @()
foreach ($pkg in $packageMap.Keys) {
    if ($affectedPackages.Contains($pkg)) {
        $info = $packageMap[$pkg]
        $matrixInclude += [ordered]@{
            name = $pkg
            config = $info.config
            "test-dir" = $info.patterns[1].TrimEnd('/')
            "output-dir" = $info.outputDir
            "artifact-name" = $info.artifact
        }
    }
}

if ($matrixInclude.Count -eq 0) {
    $matrixJson = "[]"
} elseif ($matrixInclude.Count -eq 1) {
    $singleJson = $matrixInclude[0] | ConvertTo-Json -Compress
    $matrixJson = "[$singleJson]"
} else {
    $matrixJson = $matrixInclude | ConvertTo-Json -Compress
}

Write-Host "`nSummary:" -ForegroundColor Cyan
Write-Host "  Has code changes        : $hasCodeChanges"
Write-Host "  Affected packages count : $($affectedPackages.Count)"
Write-Host "  Matrix JSON             : $matrixJson"

if ($env:GITHUB_OUTPUT) {
    $hasChangesStr = if ($hasCodeChanges) { "true" } else { "false" }
    $hasPkgsStr = if ($affectedPackages.Count -gt 0) { "true" } else { "false" }

    "has_code_changes=$hasChangesStr" | Out-File -FilePath $env:GITHUB_OUTPUT -Append -Encoding utf8
    "has_affected_packages=$hasPkgsStr" | Out-File -FilePath $env:GITHUB_OUTPUT -Append -Encoding utf8
    "affected_count=$($affectedPackages.Count)" | Out-File -FilePath $env:GITHUB_OUTPUT -Append -Encoding utf8
    "matrix=$matrixJson" | Out-File -FilePath $env:GITHUB_OUTPUT -Append -Encoding utf8
}
