[CmdletBinding()]
param(
    [string]$OutputDirectory = "artifacts/monster-v2-demography/50-seeds",
    [int]$FirstSeed = 1000,
    [int]$SeedCount = 50,
    [int]$Years = 30
)

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..")).Path
$project = Join-Path $repoRoot "experiments/monster-v2-demography/MonsterV2.Demography/MonsterV2.Demography.csproj"
$outRoot = Join-Path $repoRoot $OutputDirectory
New-Item -ItemType Directory -Force -Path $outRoot | Out-Null

if ($SeedCount -lt 2) { throw "SeedCount must be at least 2." }
if ($Years -lt 1) { throw "Years must be positive." }

Push-Location $repoRoot
try {
    dotnet build $project --configuration Release
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE." }

    $scenarios = @(
        @{ Curve = 5; EventRate = "0"; Scenario = "no-event" },
        @{ Curve = 6; EventRate = "0"; Scenario = "no-event" },
        @{ Curve = 7; EventRate = "0"; Scenario = "no-event" },
        @{ Curve = 5; EventRate = "0.006"; Scenario = "event-6-per-mille" },
        @{ Curve = 6; EventRate = "0.006"; Scenario = "event-6-per-mille" },
        @{ Curve = 7; EventRate = "0.006"; Scenario = "event-6-per-mille" }
    )

    $summary = [System.Collections.Generic.List[object]]::new()
    foreach ($scenario in $scenarios) {
        $finalPopulations = [System.Collections.Generic.List[double]]::new()
        $scenarioDir = Join-Path $outRoot ("west-{0}-{1}" -f $scenario.Curve, $scenario.Scenario)
        New-Item -ItemType Directory -Force -Path $scenarioDir | Out-Null

        for ($offset = 0; $offset -lt $SeedCount; $offset++) {
            $seed = $FirstSeed + $offset
            $csv = Join-Path $scenarioDir ("seed-{0}.csv" -f $seed)
            dotnet run --project $project --configuration Release --no-build -- --years $Years --curve $scenario.Curve --event-rate $scenario.EventRate --mode Stochastic --seed $seed --output $csv
            if ($LASTEXITCODE -ne 0) {
                throw "Simulation failed: curve=$($scenario.Curve), scenario=$($scenario.Scenario), seed=$seed."
            }

            $rows = Import-Csv -LiteralPath $csv
            if ($rows.Count -ne $Years) {
                throw "Unexpected row count in $csv: expected $Years, got $($rows.Count)."
            }
            $last = $rows[-1]
            $finalPopulations.Add([double]::Parse(
                $last.end_population,
                [System.Globalization.CultureInfo]::InvariantCulture
            ))
        }

        $sorted = @($finalPopulations | Sort-Object)
        $mean = ($finalPopulations | Measure-Object -Average).Average
        $sumSquares = 0.0
        foreach ($value in $finalPopulations) { $sumSquares += [Math]::Pow($value - $mean, 2) }
        $sampleStdDev = [Math]::Sqrt($sumSquares / ($finalPopulations.Count - 1))

        $quantile = {
            param([double[]]$Values, [double]$Probability)
            $position = ($Values.Count - 1) * $Probability
            $lower = [int][Math]::Floor($position)
            $upper = [int][Math]::Ceiling($position)
            if ($lower -eq $upper) { return $Values[$lower] }
            $weight = $position - $lower
            return $Values[$lower] * (1 - $weight) + $Values[$upper] * $weight
        }

        $summary.Add([pscustomobject]@{
            curve = $scenario.Curve
            scenario = $scenario.Scenario
            event_mortality_rate = [double]::Parse($scenario.EventRate, [System.Globalization.CultureInfo]::InvariantCulture)
            seed_first = $FirstSeed
            seed_last = $FirstSeed + $SeedCount - 1
            seed_count = $SeedCount
            years = $Years
            mean_population = [Math]::Round($mean, 3)
            sample_std_dev = [Math]::Round($sampleStdDev, 3)
            p05_population = [Math]::Round((& $quantile -Values $sorted -Probability 0.05), 3)
            p95_population = [Math]::Round((& $quantile -Values $sorted -Probability 0.95), 3)
            unit = "persons"
            random_sampler = "PROVISIONAL_NORMAL_APPROXIMATION"
        })
    }

    $jsonPath = Join-Path $outRoot "summary.json"
    $csvPath = Join-Path $outRoot "summary.csv"
    $summary | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $jsonPath -Encoding utf8
    $summary | Export-Csv -LiteralPath $csvPath -NoTypeInformation -Encoding utf8
    Write-Host "Wrote $jsonPath"
    Write-Host "Wrote $csvPath"
}
finally {
    Pop-Location
}
