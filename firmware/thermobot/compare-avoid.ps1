# SPDX-License-Identifier: MIT OR Apache-2.0
# Run from the repository root after Windows packaging into dist/.
$ErrorActionPreference='Stop'
$cases=@(
    @{name='cold';seed=0;world=@{TemperatureBase=16;GradientX=14;GradientY=0;Wave=0};repeat=2},
    @{name='hot';seed=1;world=@{TemperatureBase=32;GradientX=-14;GradientY=0;Wave=0};repeat=1},
    @{name='away';seed=2;world=@{TemperatureBase=16;GradientX=14;GradientY=0;Wave=0;HeadingDegrees=180};repeat=1},
    @{name='random-1';seed=123456789;world=@{RandomField=$true;RandomStart=$true;RandomObstacles=2};repeat=1},
    @{name='random-2';seed=987654321;world=@{RandomField=$true;RandomStart=$true;RandomObstacles=2};repeat=1},
    @{name='comfortable-near';seed=3;world=@{TemperatureBase=16;GradientX=14;GradientY=0;Wave=0;StartX=570;StartY=500;Rectangles=@(,@(700,400,80,200))};repeat=1}
)
$pairs=@()
foreach ($case in $cases) {
    $results=@{}
    foreach ($mode in @('avoid-control','avoid-thermal','avoid-balanced')) {
        $output="avoid-$($case.name)-$mode"
        $config=@{Firmware="thermobot/thermobot-$mode.bin";Output=$output;Instructions=3000000;TicksPerSecond=100000;Obstacles=$false;Repeat=$case.repeat;Trace=$false;ObserveThermobot=$true;Seed=$case.seed;World=$case.world}
        $config | ConvertTo-Json -Depth 8 | Set-Content dist/avoid.json
        & dist/VELOX-Experiment.exe dist/avoid.json | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Policy experiment failed: $output" }
        $r=@(Get-Content "dist/$output/summary.json" -Raw | ConvertFrom-Json)
        if ($r.Count -ne $case.repeat) { throw "Trial count mismatch" }
        foreach ($trial in $r) {
            $p=$trial.policy
            if ($trial.instructions -ne 3000000 -or $trial.observation.version -ne 7 -or $p.steps -lt 40) { throw "Incomplete trial: $output" }
            if ($p.steps -ne ($p.random+$p.explore+$p.exploit+$p.fallback) -or $p.selected -gt 15 -or $p.proposed -gt 16) { throw "Invalid policy accounting" }
            if ([Math]::Abs([long]$p.steps-[long]$trial.observation.epochs) -gt 1) { throw "Policy epoch mismatch" }
            if ($mode -eq 'avoid-control' -and ($trial.observation.mode -ne 12 -or $p.random -ne $p.steps)) { throw "Control not random" }
            if ($mode -ne 'avoid-control' -and ($trial.observation.mode -ne $(if($mode -eq 'avoid-thermal'){13}else{14}) -or $p.random -ne 0 -or $p.exploit -lt 10 -or $p.explore -lt 1)) { throw "Adaptive decisions not exercised" }
            $m=$trial.avoidance
            if ($m.updates -lt 30 -or $m.occupied -lt 4 -or $m.occupied -gt 288 -or $m.last_state -gt 17 -or $m.last_action -gt 15) { throw "Avoidance values not acquired: $output" }
            if ([Math]::Abs([long]$m.updates-[long]$trial.observation.epochs) -gt 1 -or $m.bootstrap_nonzero -gt ($m.updates+1)) { throw "Avoidance accounting mismatch" }
            if ($m.near_steps -gt ($m.updates+1)) { throw "Near counter invalid" }
            $visited=@($m.cells | Where-Object {$_.visited}).Count
            if ([Math]::Abs([long]$visited-[long]$m.occupied) -gt 1) { throw "Visited-mask accounting mismatch" }
            if (@($m.cells | Where-Object {$_.q4 -lt -8192 -or $_.q4 -gt 8192}).Count -ne 0) { throw "Q bounds violated" }
            if ($trial.seconds -le 0 -or $trial.discomfort_degree_seconds -lt 0 -or $trial.comfort_seconds -lt 0 -or $trial.comfort_seconds -gt ($trial.seconds+0.000001)) { throw "Invalid thermal metrics" }
        }
        if ($case.repeat -gt 1) {
            foreach ($key in @('initial','policy','avoidance','x_mm','y_mm','travel_mm','comfort_seconds','discomfort_degree_seconds','contact_seconds')) {
                if (($r[0].$key | ConvertTo-Json -Depth 8 -Compress) -ne ($r[1].$key | ConvertTo-Json -Depth 8 -Compress)) { throw "Policy replay mismatch: $key" }
            }
        }
        $t=$r[0]
        $results[$mode]=@{initial=$t.initial;seconds=$t.seconds;comfort_seconds=$t.comfort_seconds;comfort_fraction=$t.comfort_seconds/$t.seconds;mean_discomfort_c=$t.discomfort_degree_seconds/$t.seconds;contact_seconds=$t.contact_seconds;travel_mm=$t.travel_mm;policy=$t.policy;epochs=$t.observation.epochs;avoidance=@{updates=$t.avoidance.updates;occupied=$t.avoidance.occupied;bootstrap_nonzero=$t.avoidance.bootstrap_nonzero;near_steps=$t.avoidance.near_steps;total_reward_q4=$t.avoidance.total_reward_q4;total_thermal_q4=$t.avoidance.total_thermal_q4;total_proximity_q4=$t.avoidance.total_proximity_q4;last_reward_q4=$t.avoidance.last_reward_q4;last_bootstrap_q4=$t.avoidance.last_bootstrap_q4}}
        # Preserve per-case trajectory files with stable relative names in artifact.
        $reportDir="dist/AVOID-TRACES/$($case.name)/$mode"
        New-Item -ItemType Directory -Force $reportDir | Out-Null
        Copy-Item (Join-Path $t.directory 'robot.csv') "$reportDir/robot.csv"
        Copy-Item (Join-Path $t.directory 'world.json') "$reportDir/world.json"
        Copy-Item (Join-Path $t.directory 'summary.json') "$reportDir/summary.json"
        Remove-Item "dist/$output" -Recurse -Force
    }
    $random=$results['avoid-control'];$thermal=$results['avoid-thermal'];$balanced=$results['avoid-balanced']
    foreach($other in @($thermal,$balanced)){
        if (($random.initial | ConvertTo-Json -Depth 8 -Compress) -ne ($other.initial | ConvertTo-Json -Depth 8 -Compress)) { throw "Unpaired avoidance worlds" }
    }
    $pairs+=@{case=$case.name;seed=$case.seed;initial=$random.initial;control=$random;thermal=$thermal;balanced=$balanced;comfort_delta=($balanced.comfort_fraction-$thermal.comfort_fraction);discomfort_delta=($balanced.mean_discomfort_c-$thermal.mean_discomfort_c);contact_delta=($balanced.contact_seconds-$thermal.contact_seconds)}
}
$sumComfort=0.0;$sumDiscomfort=0.0;$sumContact=0.0;$near=0;$nonzero=0
foreach($p in $pairs){$sumComfort+=$p.comfort_delta;$sumDiscomfort+=$p.discomfort_delta;$sumContact+=$p.contact_delta;$near+=$p.balanced.avoidance.near_steps;$nonzero+=$p.balanced.avoidance.bootstrap_nonzero}
if($near -lt 1 -or $nonzero -lt 1){throw "No proximity learning exercised"}
$report=@{pairs=$pairs;mean_comfort_delta=($sumComfort/$pairs.Count);mean_discomfort_delta=($sumDiscomfort/$pairs.Count);contact_delta=$sumContact;near_steps=$near;nonzero_bootstraps=$nonzero;note='Descriptive paired trials: identical state space, discount and exploration; proximity reward is the experimental factor. No guaranteed benefit.'}
$report | ConvertTo-Json -Depth 12 | Set-Content dist/THERMOBOT-AVOID.json
$report | ConvertTo-Json -Depth 12 -Compress | Write-Output
Remove-Item dist/avoid.json
