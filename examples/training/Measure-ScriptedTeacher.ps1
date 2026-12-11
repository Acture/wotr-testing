param(
    [ValidateRange(1, 10000)][int]$Episodes = 200,
    [ValidateRange(0, 2147473647)][int]$Seed = 1001,
    [string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $repo ('artifacts/teacher-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $OutputDirectory) { throw "Output already exists: $OutputDirectory" }
New-Item -ItemType Directory -Path $OutputDirectory | Out-Null
$project = Join-Path $repo 'tests/fixtures/BattleTests/WotR.Testing.BattleTests.csproj'
dotnet build $project -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
$names = @('WOTR_TEACHER_OUT', 'WOTR_TEACHER_EPISODES', 'WOTR_TEACHER_SEED0', 'WOTR_TEACHER_POLICY')
$previous = @{}
foreach ($name in $names) { $previous[$name] = [Environment]::GetEnvironmentVariable($name) }
try {
    $env:WOTR_TEACHER_OUT = $OutputDirectory
    $env:WOTR_TEACHER_EPISODES = "$Episodes"
    $env:WOTR_TEACHER_SEED0 = "$Seed"
    foreach ($policy in @('teacher', 'game-ai')) {
        $env:WOTR_TEACHER_POLICY = $policy
        $reports = Join-Path $OutputDirectory "$policy-reports"
        dotnet test $project -c Release --no-build --filter FullyQualifiedName~TeacherBenchmark.Measure `
            "-p:WotrReportDirectory=$reports" -p:WotrTestTimeoutSeconds=3600 --nologo
        if ($LASTEXITCODE -ne 0) { throw "$policy failed; inspect its reports, do not count this as a loss." }
    }
    python (Join-Path $PSScriptRoot 'teacher_summary.py') $OutputDirectory --expected $Episodes
    if ($LASTEXITCODE -ne 0) { throw 'Incomplete or inconsistent benchmark output.' }
} finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $previous[$name]) }
}
