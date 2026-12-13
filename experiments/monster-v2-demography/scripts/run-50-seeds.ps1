[CmdletBinding()]
param(
    [string]$OutputDirectory = "artifacts/monster-v2-demography/50-seeds",
    [int]$FirstSeed = 1000,
    [int]$SeedCount = 50,
    [int]$Years = 30
)

# 50-seeds batch validation for the MONSTER V2 human demography experiment.
# Runs West 5/6/7 x (no-event | event-6-per-mille) stochastic simulations for
# seeds 1000-1049 (default), 30 years each, using the exact samplers
# (SplitMix64 + binomial inversion/BTPE + Poisson multiplication/PTRS).
# Produces per-seed CSV+JSON artifacts and a summary with means at years
# 1/10/20/30, year-30 std/P05/P50/P95, totals of births and deaths, the
# maximum conservation error, runtimes, and the deterministic reference runs
# for comparison with the Python calibration table.

$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..")).Path
$dll = Join-Path $repoRoot "experiments/monster-v2-demography/MonsterV2.Demography/bin/Release/net8.0/MonsterV2.Demography.dll"
$outRoot = Join-Path $repoRoot $OutputDirectory
New-Item -ItemType Directory -Force -Path $outRoot | Out-Null

if ($SeedCount -lt 2) { throw "SeedCount must be at least 2." }
if ($Years -lt 1) { throw "Years must be positive." }
if (-not (Test-Path -LiteralPath $dll)) { throw "Release build output not found: $dll. Run 'dotnet build -c Release' first." }

Push-Location $repoRoot
try {
    $invariant = [System.Globalization.CultureInfo]::InvariantCulture
    $randomSampler = "EXACT_BINOMIAL_INVERSION_BTPE_POISSON_MULT_PTRS_SPLITMIX64"

    $scenarios = @(
        @{ Curve = 5; EventRate = "0"; Scenario = "no-event" },
        @{ Curve = 6; EventRate = "0"; Scenario = "no-event" },
        @{ Curve = 7; EventRate = "0"; Scenario = "no-event" },
        @{ Curve = 5; EventRate = "0.006"; Scenario = "event-6-per-mille" },
        @{ Curve = 6; EventRate = "0.006"; Scenario = "event-6-per-mille" },
        @{ Curve = 7; EventRate = "0.006"; Scenario = "event-6-per-mille" }
    )

    function Get-Quantile {
        param([double[]]$SortedValues, [double]$Probability)
        $position = ($SortedValues.Count - 1) * $Probability
        $lower = [int][Math]::Floor($position)
        $upper = [int][Math]::Ceiling($position)
        if ($lower -eq $upper) { return $SortedValues[$lower] }
        $weight = $position - $lower
        return $SortedValues[$lower] * (1 - $weight) + $SortedValues[$upper] * $weight
    }

    function Get-Mean {
        param([System.Collections.Generic.List[double]]$Values)
        if ($Values.Count -eq 0) { return $null }
        $sum = 0.0
        foreach ($value in $Values) { $sum += $value }
        return $sum / $Values.Count
    }

    function Get-SampleStdDev {
        param([System.Collections.Generic.List[double]]$Values)
        if ($Values.Count -lt 2) { return $null }
        $mean = Get-Mean -Values $Values
        $sumSquares = 0.0
        foreach ($value in $Values) { $sumSquares += [Math]::Pow($value - $mean, 2) }
        return [Math]::Sqrt($sumSquares / ($Values.Count - 1))
    }

    function Read-YearPopulations {
        # Returns end populations of a deterministic run keyed by year (string keys so
        # the table survives ConvertTo-Json).
        param([string]$CsvPath)
        $result = @{}
        $lines = Get-Content -LiteralPath $CsvPath
        $header = $lines[0].Split(',')
        $yearIndex = [Array]::IndexOf($header, "year")
        $endIndex = [Array]::IndexOf($header, "end_population")
        for ($i = 1; $i -lt $lines.Count; $i++) {
            if ($lines[$i].Trim().Length -eq 0) { continue }
            $cells = $lines[$i].Split(',')
            $result["$([int]$cells[$yearIndex])"] = [double]::Parse($cells[$endIndex], $invariant)
        }
        return $result
    }

    $totalStopwatch = [System.Diagnostics.Stopwatch]::StartNew()

    # Deterministic reference runs (one per scenario, for the Python calibration table).
    $deterministicReference = [System.Collections.Generic.List[object]]::new()
    foreach ($scenario in $scenarios) {
        $detCsv = Join-Path $outRoot ("deterministic-west-{0}-{1}.csv" -f $scenario.Curve, $scenario.Scenario)
        & dotnet $dll --years $Years --curve $scenario.Curve --event-rate $scenario.EventRate --mode Deterministic --output $detCsv > $null 2> $null
        if ($LASTEXITCODE -ne 0) { throw "Deterministic reference run failed: curve=$($scenario.Curve), scenario=$($scenario.Scenario)." }
        $pops = Read-YearPopulations -CsvPath $detCsv
        $deterministicReference.Add([pscustomobject]@{
            curve = $scenario.Curve
            scenario = $scenario.Scenario
            event_mortality_rate = [double]::Parse($scenario.EventRate, $invariant)
            end_population_by_year = $pops
            unit = "persons"
        })
    }

    $summary = [System.Collections.Generic.List[object]]::new()
    foreach ($scenario in $scenarios) {
        $scenarioDir = Join-Path $outRoot ("west-{0}-{1}" -f $scenario.Curve, $scenario.Scenario)
        New-Item -ItemType Directory -Force -Path $scenarioDir | Out-Null
        $stopwatch = [System.Diagnostics.Stopwatch]::StartNew()

        $populationsByYear = @{}
        foreach ($markerYear in @(1, 10, 20, 30)) {
            if ($markerYear -le $Years) { $populationsByYear[$markerYear] = [System.Collections.Generic.List[double]]::new() }
        }
        $birthsTotal = 0.0
        $naturalDeathsTotal = 0.0
        $eventDeathsTotal = 0.0
        $maxConservationError = 0.0

        for ($offset = 0; $offset -lt $SeedCount; $offset++) {
            $seed = $FirstSeed + $offset
            $csv = Join-Path $scenarioDir ("seed-{0}.csv" -f $seed)
            $json = Join-Path $scenarioDir ("seed-{0}.json" -f $seed)
            & dotnet $dll --years $Years --curve $scenario.Curve --event-rate $scenario.EventRate --mode Stochastic --seed $seed --output $csv --json-output $json > $null 2> $null
            if ($LASTEXITCODE -ne 0) {
                throw "Simulation failed: curve=$($scenario.Curve), scenario=$($scenario.Scenario), seed=$seed."
            }

            $doc = Get-Content -LiteralPath $json -Raw | ConvertFrom-Json
            foreach ($row in $doc.years) {
                $yearNumber = [int]$row.year
                if ($populationsByYear.ContainsKey($yearNumber)) {
                    $populationsByYear[$yearNumber].Add([double]$row.end_population)
                }
                $birthsTotal += [double]$row.births
                $naturalDeathsTotal += [double]$row.natural_deaths
                $eventDeathsTotal += [double]$row.event_deaths
                $conservationError = [Math]::Abs([double]$row.conservation_delta)
                if ($conservationError -gt $maxConservationError) { $maxConservationError = $conservationError }
            }
        }
        $stopwatch.Stop()

        $sorted30 = $populationsByYear[$Years].ToArray()
        [Array]::Sort($sorted30)
        $detPops = ($deterministicReference | Where-Object { $_.curve -eq $scenario.Curve -and $_.scenario -eq $scenario.Scenario }).end_population_by_year

        $summary.Add([pscustomobject]@{
            curve = $scenario.Curve
            scenario = $scenario.Scenario
            event_mortality_rate = [double]::Parse($scenario.EventRate, $invariant)
            seed_first = $FirstSeed
            seed_last = $FirstSeed + $SeedCount - 1
            seed_count = $SeedCount
            years = $Years
            mean_population_y1 = Get-Mean -Values $populationsByYear[1]
            mean_population_y10 = Get-Mean -Values $populationsByYear[10]
            mean_population_y20 = Get-Mean -Values $populationsByYear[20]
            mean_population_y30 = Get-Mean -Values $populationsByYear[$Years]
            sample_std_dev_y30 = Get-SampleStdDev -Values $populationsByYear[$Years]
            p05_population_y30 = (Get-Quantile -SortedValues $sorted30 -Probability 0.05)
            p50_population_y30 = (Get-Quantile -SortedValues $sorted30 -Probability 0.50)
            p95_population_y30 = (Get-Quantile -SortedValues $sorted30 -Probability 0.95)
            deterministic_population_y1 = $detPops["1"]
            deterministic_population_y10 = $detPops["10"]
            deterministic_population_y20 = $detPops["20"]
            deterministic_population_y30 = $detPops["$Years"]
            births_total = $birthsTotal
            births_mean_per_run = $birthsTotal / $SeedCount
            natural_deaths_total = $naturalDeathsTotal
            event_deaths_total = $eventDeathsTotal
            conservation_max_abs_error = $maxConservationError
            elapsed_seconds = [Math]::Round($stopwatch.Elapsed.TotalSeconds, 3)
            unit = "persons"
            random_sampler = $randomSampler
        })
    }
    $totalStopwatch.Stop()

    $document = [ordered]@{
        generated_by = "experiments/monster-v2-demography scripts/run-50-seeds.ps1"
        random_sampler = $randomSampler
        seed_first = $FirstSeed
        seed_last = $FirstSeed + $SeedCount - 1
        seed_count = $SeedCount
        years = $Years
        total_elapsed_seconds = [Math]::Round($totalStopwatch.Elapsed.TotalSeconds, 3)
        stochastic = $summary
        deterministic_reference = $deterministicReference
    }
    $jsonPath = Join-Path $outRoot "summary.json"
    $csvPath = Join-Path $outRoot "summary.csv"
    $document | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $jsonPath -Encoding utf8
    $summary | Export-Csv -LiteralPath $csvPath -NoTypeInformation -Encoding utf8
    Write-Host "Wrote $jsonPath"
    Write-Host "Wrote $csvPath"
    Write-Host ("Total elapsed: {0:N1} s" -f $totalStopwatch.Elapsed.TotalSeconds)
}
finally {
    Pop-Location
}
