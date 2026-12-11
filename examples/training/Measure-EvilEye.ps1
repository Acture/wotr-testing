param(
    [ValidateRange(1, 10000)][int]$Episodes = 200,
    [ValidateRange(0, 2147473647)][int]$Seed = 5001,
    [ValidateSet('eye', 'no-eye', 'game-ai', 'bc')][string[]]$Policies = @('eye', 'no-eye', 'game-ai'),
    [ValidateRange(1024, 65535)][int]$BcPort = 18942,
    [int]$EnemyBaseAC = 25,
    [ValidateRange(1, 1000)][int]$EnemyBaseHP = 15,
    [ValidateRange(1, 100)][int]$EnemyBaseStrength = 20,
    [string]$OutputDirectory,
    [switch]$NoBuild
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo ('artifacts/evil-eye-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $OutputDirectory) { throw "Output already exists: $OutputDirectory" }
New-Item -ItemType Directory -Path $OutputDirectory | Out-Null
$project = Join-Path $repo 'tests/fixtures/BattleTests/WotR.Testing.BattleTests.csproj'
if (-not $NoBuild) {
    dotnet build $project -c Release -m:1 -nr:false --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
}
$names = @('WOTR_EYE_OUT', 'WOTR_EYE_EPISODES', 'WOTR_EYE_SEED', 'WOTR_EYE_POLICY', 'WOTR_BC_PORT',
    'WOTR_EYE_AC', 'WOTR_EYE_HP', 'WOTR_EYE_STR')
$previous = @{}
foreach ($name in $names) { $previous[$name] = [Environment]::GetEnvironmentVariable($name) }
try {
    $env:WOTR_EYE_OUT = $OutputDirectory
    $env:WOTR_EYE_EPISODES = "$Episodes"
    $env:WOTR_EYE_SEED = "$Seed"
    $env:WOTR_BC_PORT = "$BcPort"
    $env:WOTR_EYE_AC = "$EnemyBaseAC"
    $env:WOTR_EYE_HP = "$EnemyBaseHP"
    $env:WOTR_EYE_STR = "$EnemyBaseStrength"
    @{ episodes = $Episodes; seed = $Seed; policies = $Policies; enemyBaseAC = $EnemyBaseAC;
        enemyBaseHP = $EnemyBaseHP; enemyBaseStrength = $EnemyBaseStrength } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutputDirectory 'configuration.json')
    foreach ($policy in $Policies) {
        $env:WOTR_EYE_POLICY = $policy
        $reports = Join-Path $OutputDirectory "$policy-reports"
        dotnet test $project -c Release --no-build --no-restore -m:1 -nr:false `
            --filter FullyQualifiedName~EvilEyeBenchmark.Measure "-p:WotrReportDirectory=$reports" `
            -p:WotrTestTimeoutSeconds=14400 --nologo
        if ($LASTEXITCODE -ne 0) { throw "$policy failed; inspect reports and exclude errors from outcomes." }
    }
    python (Join-Path $PSScriptRoot 'eye_summary.py') $OutputDirectory --expected $Episodes `
        --output (Join-Path $OutputDirectory 'summary.json')
    if ($LASTEXITCODE -ne 0) { throw 'Incomplete or inconsistent benchmark output.' }
} finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $previous[$name]) }
}
