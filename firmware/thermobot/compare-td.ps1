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
    foreach ($mode in @('td-control','td-immediate','td-delayed')) {
        $output="td-$($case.name)-$mode"
        $config=@{Firmware="thermobot/thermobot-$mode.bin";Output=$output;Instructions=3000000;TicksPerSecond=100000;Obstacles=$false;Repeat=$case.repeat;Trace=$false;ObserveThermobot=$true;Seed=$case.seed;World=$case.world}
        $config | ConvertTo-Json -Depth 8 | Set-Content dist/td.json
        & dist/VELOX-Experiment.exe dist/td.json | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Policy experiment failed: $output" }
        $r=@(Get-Content "dist/$output/summary.json" -Raw | ConvertFrom-Json)
        if ($r.Count -ne $case.repeat) { throw "Trial count mismatch" }
        foreach ($trial in $r) {
            $p=$trial.policy
            if ($trial.instructions -ne 3000000 -or $trial.observation.version -ne 6 -or $p.steps -lt 40 -or $trial.prediction.scored -lt 10) { throw "Incomplete trial: $output" }
            if ($p.steps -ne ($p.random+$p.explore+$p.exploit+$p.fallback) -or $p.selected -gt 15 -or $p.proposed -gt 16) { throw "Invalid policy accounting" }
            if ([Math]::Abs([long]$p.steps-[long]$trial.observation.epochs) -gt 1) { throw "Policy epoch mismatch" }
            if ($mode -eq 'td-control' -and ($trial.observation.mode -ne 9 -or $p.random -ne $p.steps)) { throw "Control not random" }
            if ($mode -ne 'td-control' -and ($trial.observation.mode -ne $(if($mode -eq 'td-immediate'){10}else{11}) -or $p.random -ne 0 -or $p.exploit -lt 10 -or $p.explore -lt 1)) { throw "Adaptive decisions not exercised" }
            $m=$trial.td
            if ($m.updates -lt 30 -or $m.occupied -lt 4 -or $m.occupied -gt 144 -or $m.last_state -gt 8 -or $m.last_action -gt 15) { throw "TD values not acquired: $output" }
            if ([Math]::Abs([long]$m.updates-[long]$trial.associations.samples) -gt 1 -or $m.bootstrap_nonzero -gt ($m.updates+1)) { throw "TD accounting mismatch" }
            if ($mode -eq 'td-immediate' -and $m.bootstrap_nonzero -ne 0) { throw "Immediate learner bootstrapped" }
            if (@($m.cells | Where-Object {$_.q4 -lt -8192 -or $_.q4 -gt 8192}).Count -ne 0) { throw "Q bounds violated" }
            if ($trial.seconds -le 0 -or $trial.discomfort_degree_seconds -lt 0 -or $trial.comfort_seconds -lt 0 -or $trial.comfort_seconds -gt ($trial.seconds+0.000001)) { throw "Invalid thermal metrics" }
        }
        if ($case.repeat -gt 1) {
            foreach ($key in @('initial','policy','prediction','td','x_mm','y_mm','travel_mm','comfort_seconds','discomfort_degree_seconds','contact_seconds')) {
                if (($r[0].$key | ConvertTo-Json -Depth 8 -Compress) -ne ($r[1].$key | ConvertTo-Json -Depth 8 -Compress)) { throw "Policy replay mismatch: $key" }
            }
        }
        $t=$r[0]
        $results[$mode]=@{initial=$t.initial;seconds=$t.seconds;comfort_seconds=$t.comfort_seconds;comfort_fraction=$t.comfort_seconds/$t.seconds;mean_discomfort_c=$t.discomfort_degree_seconds/$t.seconds;contact_seconds=$t.contact_seconds;travel_mm=$t.travel_mm;policy=$t.policy;prediction=$t.prediction;epochs=$t.observation.epochs;td=@{updates=$t.td.updates;occupied=$t.td.occupied;bootstrap_nonzero=$t.td.bootstrap_nonzero;total_reward_q4=$t.td.total_reward_q4;last_reward_q4=$t.td.last_reward_q4;last_bootstrap_q4=$t.td.last_bootstrap_q4}}
        # Preserve per-case trajectory files with stable relative names in artifact.
        $reportDir="dist/TD-TRACES/$($case.name)/$mode"
        New-Item -ItemType Directory -Force $reportDir | Out-Null
        Copy-Item (Join-Path $t.directory 'robot.csv') "$reportDir/robot.csv"
        Copy-Item (Join-Path $t.directory 'world.json') "$reportDir/world.json"
        Copy-Item (Join-Path $t.directory 'summary.json') "$reportDir/summary.json"
        Remove-Item "dist/$output" -Recurse -Force
    }
    $random=$results['td-control'];$immediate=$results['td-immediate'];$delayed=$results['td-delayed']
    foreach($other in @($immediate,$delayed)){
        if (($random.initial | ConvertTo-Json -Depth 8 -Compress) -ne ($other.initial | ConvertTo-Json -Depth 8 -Compress)) { throw "Unpaired TD worlds" }
    }
    $pairs+=@{case=$case.name;seed=$case.seed;initial=$random.initial;control=$random;immediate=$immediate;delayed=$delayed;comfort_delta_vs_immediate=($delayed.comfort_fraction-$immediate.comfort_fraction);discomfort_delta_vs_immediate=($delayed.mean_discomfort_c-$immediate.mean_discomfort_c)}
}
$sumComfort=0.0;$sumDiscomfort=0.0;$used=0
foreach($p in $pairs){$sumComfort+=$p.comfort_delta_vs_immediate;$sumDiscomfort+=$p.discomfort_delta_vs_immediate;$used+=$p.delayed.td.bootstrap_nonzero}
if($used -lt 1){throw "No nonzero delayed reward bootstraps observed"}
$report=@{pairs=$pairs;mean_comfort_delta_vs_immediate=($sumComfort/$pairs.Count);mean_discomfort_delta_vs_immediate=($sumDiscomfort/$pairs.Count);nonzero_bootstraps=$used;note='Descriptive paired TD trials, equal instruction budgets. Gamma=0 versus 7/8, not a proof of generalization.'}
$report | ConvertTo-Json -Depth 12 | Set-Content dist/THERMOBOT-TD.json
$report | ConvertTo-Json -Depth 12 -Compress | Write-Output
Remove-Item dist/td.json
