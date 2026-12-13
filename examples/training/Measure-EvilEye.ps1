param(
    [ValidateRange(1, 10000)][int]$Episodes = 200,
    [ValidateRange(0, 2147473647)][int]$Seed = 5001,
    [ValidateNotNullOrEmpty()][string[]]$Policies,
    [ValidateRange(1024, 65535)][int]$BcPort = 18942,
    [int]$EnemyBaseAC,
    [ValidateRange(1, 1000)][int]$EnemyBaseHP,
    [ValidateRange(1, 100)][int]$EnemyBaseStrength = 20,
    [string]$OutputDirectory,
    [switch]$NoBuild,
    [ValidateSet('hasted', 'original', '3v1')][string]$Encounter = 'hasted',
    [switch]$SummaryOnly,
    [switch]$NoDemonstrations
)
$ErrorActionPreference = 'Stop'
$Encounter = $Encounter.ToLowerInvariant()
if ($Encounter -eq '3v1') {
    $defaults = @('full', 'ac', 'atk', 'basic', 'zap', 'potlaugh')
    $allowed = $defaults + 'bc'
    $ac, $hp = 27, 53
} else {
    $defaults = @('eye', 'banned', 'zap', 'attacks')
    $allowed = $defaults + @('hex-only', 'zap-held', 'original-eye', 'no-eye', 'game-ai', 'bc')
    if ($Encounter -eq 'hasted') { $ac, $hp = 30, 93 } else { $ac, $hp = 25, 19 }
}
if (-not $Policies) { $Policies = $defaults }
$Policies = @($Policies | ForEach-Object { $_.ToLowerInvariant() })
foreach ($policy in $Policies) {
    if ($policy -notin $allowed) { throw "Unsupported policy '$policy' for $Encounter. Choose from $($allowed -join ', ')." }
}
if ($SummaryOnly -and $Policies -contains 'bc') { throw 'Cloning requires the full candidate list.' }
if (($Policies | Sort-Object -Unique).Count -ne $Policies.Count) { throw 'Duplicate policy.' }
if (-not $PSBoundParameters.ContainsKey('EnemyBaseAC')) { $EnemyBaseAC = $ac }
if (-not $PSBoundParameters.ContainsKey('EnemyBaseHP')) { $EnemyBaseHP = $hp }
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
    'WOTR_EYE_AC', 'WOTR_EYE_HP', 'WOTR_EYE_STR', 'WOTR_EYE_ENCOUNTER', 'WOTR_EYE_COMPACT', 'WOTR_EYE_NO_DEMOS')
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
    $env:WOTR_EYE_ENCOUNTER = $Encounter
    $env:WOTR_EYE_COMPACT = [int]$SummaryOnly.IsPresent
    $env:WOTR_EYE_NO_DEMOS = [int]$NoDemonstrations.IsPresent
    @{ encounter = $Encounter; summaryOnly = $SummaryOnly.IsPresent;
        noDemonstrations = $NoDemonstrations.IsPresent;
        episodes = $Episodes; seed = $Seed; policies = $Policies; enemyBaseAC = $EnemyBaseAC;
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
    python (Join-Path $PSScriptRoot 'eye_summary.py') $OutputDirectory --expected $Episodes --first-seed $Seed --policies $Policies `
        --output (Join-Path $OutputDirectory 'summary.json')
    if ($LASTEXITCODE -ne 0) { throw 'Incomplete or inconsistent benchmark output.' }
} finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $previous[$name]) }
}
