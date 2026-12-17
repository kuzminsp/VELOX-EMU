# SPDX-License-Identifier: MIT OR Apache-2.0
# Run from the repository root after Windows packaging into dist/.
$ErrorActionPreference='Stop'
$cases=@(
    @{name='cold';seed=0;world=@{TemperatureBase=16;GradientX=14;GradientY=0;Wave=0};repeat=2},
    @{name='hot';seed=1;world=@{TemperatureBase=32;GradientX=-14;GradientY=0;Wave=0};repeat=1},
    @{name='away';seed=2;world=@{TemperatureBase=16;GradientX=14;GradientY=0;Wave=0;HeadingDegrees=180};repeat=1},
    @{name='random-1';seed=123456789;world=@{RandomField=$true;RandomStart=$true;RandomObstacles=2};repeat=1},
    @{name='random-2';seed=987654321;world=@{RandomField=$true;RandomStart=$true;RandomObstacles=2};repeat=1}
)
$pairs=@()
foreach ($case in $cases) {
    $results=@{}
    foreach ($mode in @('control','adaptive')) {
        $output="policy-$($case.name)-$mode"
        $config=@{Firmware="thermobot/thermobot-$mode.bin";Output=$output;Instructions=1500000;TicksPerSecond=100000;Obstacles=$false;Repeat=$case.repeat;Trace=$false;ObserveThermobot=$true;Seed=$case.seed;World=$case.world}
        $config | ConvertTo-Json -Depth 8 | Set-Content dist/policy.json
        & dist/VELOX-Experiment.exe dist/policy.json | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Policy experiment failed: $output" }
        $r=@(Get-Content "dist/$output/summary.json" -Raw | ConvertFrom-Json)
        if ($r.Count -ne $case.repeat) { throw "Trial count mismatch" }
        foreach ($trial in $r) {
            $p=$trial.policy
            if ($trial.instructions -ne 1500000 -or $trial.observation.version -ne 4 -or $p.steps -lt 50 -or $trial.prediction.scored -lt 20) { throw "Incomplete trial: $output" }
            if ($p.steps -ne ($p.random+$p.explore+$p.exploit+$p.fallback) -or $p.selected -gt 15 -or $p.proposed -gt 16) { throw "Invalid policy accounting" }
            if ([Math]::Abs([long]$p.steps-[long]$trial.observation.epochs) -gt 1) { throw "Policy epoch mismatch" }
            if ($mode -eq 'control' -and ($trial.observation.mode -ne 4 -or $p.random -ne $p.steps)) { throw "Control not random" }
            if ($mode -eq 'adaptive' -and ($trial.observation.mode -ne 5 -or $p.random -ne 0 -or $p.exploit -lt 20 -or $p.explore -lt 1)) { throw "Adaptive decisions not exercised" }
            if ($trial.seconds -le 0 -or $trial.discomfort_degree_seconds -lt 0 -or $trial.comfort_seconds -lt 0 -or $trial.comfort_seconds -gt ($trial.seconds+0.000001)) { throw "Invalid thermal metrics" }
        }
        if ($case.repeat -gt 1) {
            foreach ($key in @('initial','policy','prediction','x_mm','y_mm','travel_mm','comfort_seconds','discomfort_degree_seconds','contact_seconds')) {
                if (($r[0].$key | ConvertTo-Json -Depth 8 -Compress) -ne ($r[1].$key | ConvertTo-Json -Depth 8 -Compress)) { throw "Policy replay mismatch: $key" }
            }
        }
        $t=$r[0]
        $results[$mode]=@{initial=$t.initial;seconds=$t.seconds;comfort_seconds=$t.comfort_seconds;comfort_fraction=$t.comfort_seconds/$t.seconds;mean_discomfort_c=$t.discomfort_degree_seconds/$t.seconds;contact_seconds=$t.contact_seconds;travel_mm=$t.travel_mm;policy=$t.policy;prediction=$t.prediction;epochs=$t.observation.epochs}
        # Preserve per-case trajectory files with stable relative names in artifact.
        $reportDir="dist/POLICY-TRACES/$($case.name)/$mode"
        New-Item -ItemType Directory -Force $reportDir | Out-Null
        Copy-Item (Join-Path $t.directory 'robot.csv') "$reportDir/robot.csv"
        Copy-Item (Join-Path $t.directory 'world.json') "$reportDir/world.json"
        Remove-Item "dist/$output" -Recurse -Force
    }
    if (($results.control.initial | ConvertTo-Json -Depth 8 -Compress) -ne ($results.adaptive.initial | ConvertTo-Json -Depth 8 -Compress)) { throw "Unpaired worlds" }
    $pairs+=@{case=$case.name;seed=$case.seed;initial=$results.control.initial;control=$results.control;adaptive=$results.adaptive;comfort_fraction_delta=($results.adaptive.comfort_fraction-$results.control.comfort_fraction);mean_discomfort_delta=($results.adaptive.mean_discomfort_c-$results.control.mean_discomfort_c)}
}
$report=@{pairs=$pairs;mean_comfort_fraction_delta=0.0;mean_discomfort_delta=0.0;note='Descriptive paired trials, not a statistical proof. Equal instruction budgets, different action epoch counts.'}
# Measure-Object on hashtable entries is not portable across PowerShell versions:
$sumComfort=0.0;$sumDiscomfort=0.0
foreach($p in $pairs){$sumComfort+=$p.comfort_fraction_delta;$sumDiscomfort+=$p.mean_discomfort_delta}
$report.mean_comfort_fraction_delta=$sumComfort/$pairs.Count
$report.mean_discomfort_delta=$sumDiscomfort/$pairs.Count
$report | ConvertTo-Json -Depth 12 | Set-Content dist/THERMOBOT-POLICY.json
$report | ConvertTo-Json -Depth 12 -Compress | Write-Output
Remove-Item dist/policy.json
