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
    foreach ($mode in @('context-control','context-global','contextual')) {
        $output="context-$($case.name)-$mode"
        $config=@{Firmware="thermobot/thermobot-$mode.bin";Output=$output;Instructions=1500000;TicksPerSecond=100000;Obstacles=$false;Repeat=$case.repeat;Trace=$false;ObserveThermobot=$true;Seed=$case.seed;World=$case.world}
        $config | ConvertTo-Json -Depth 8 | Set-Content dist/context.json
        & dist/VELOX-Experiment.exe dist/context.json | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Policy experiment failed: $output" }
        $r=@(Get-Content "dist/$output/summary.json" -Raw | ConvertFrom-Json)
        if ($r.Count -ne $case.repeat) { throw "Trial count mismatch" }
        foreach ($trial in $r) {
            $p=$trial.policy
            if ($trial.instructions -ne 1500000 -or $trial.observation.version -ne 5 -or $p.steps -lt 40 -or $trial.prediction.scored -lt 10) { throw "Incomplete trial: $output" }
            if ($p.steps -ne ($p.random+$p.explore+$p.exploit+$p.fallback) -or $p.selected -gt 15 -or $p.proposed -gt 16) { throw "Invalid policy accounting" }
            if ([Math]::Abs([long]$p.steps-[long]$trial.observation.epochs) -gt 1) { throw "Policy epoch mismatch" }
            if ($mode -eq 'context-control' -and ($trial.observation.mode -ne 6 -or $p.random -ne $p.steps)) { throw "Control not random" }
            if ($mode -ne 'context-control' -and ($trial.observation.mode -ne $(if($mode -eq 'context-global'){7}else{8}) -or $p.random -ne 0 -or $p.exploit -lt 10 -or $p.explore -lt 1)) { throw "Adaptive decisions not exercised" }
            $m=$trial.context
            if ($m.samples -lt 30 -or $m.occupied -lt 4 -or $m.occupied -gt 96 -or $m.scored -lt 1 -or $m.last_context -gt 5 -or $m.last_selected -gt 15) { throw "Context not acquired: $output" }
            if ([Math]::Abs([long]$m.samples-[long]$trial.associations.samples) -gt 1 -or $m.context_used -gt ($p.exploit+1)) { throw "Context accounting mismatch" }
            if ($mode -ne 'contextual' -and $m.context_used -ne 0) { throw "Context controls used specific context" }
            if ($trial.seconds -le 0 -or $trial.discomfort_degree_seconds -lt 0 -or $trial.comfort_seconds -lt 0 -or $trial.comfort_seconds -gt ($trial.seconds+0.000001)) { throw "Invalid thermal metrics" }
        }
        if ($case.repeat -gt 1) {
            foreach ($key in @('initial','policy','prediction','context','x_mm','y_mm','travel_mm','comfort_seconds','discomfort_degree_seconds','contact_seconds')) {
                if (($r[0].$key | ConvertTo-Json -Depth 8 -Compress) -ne ($r[1].$key | ConvertTo-Json -Depth 8 -Compress)) { throw "Policy replay mismatch: $key" }
            }
        }
        $t=$r[0]
        $results[$mode]=@{initial=$t.initial;seconds=$t.seconds;comfort_seconds=$t.comfort_seconds;comfort_fraction=$t.comfort_seconds/$t.seconds;mean_discomfort_c=$t.discomfort_degree_seconds/$t.seconds;contact_seconds=$t.contact_seconds;travel_mm=$t.travel_mm;policy=$t.policy;prediction=$t.prediction;epochs=$t.observation.epochs;context=@{samples=$t.context.samples;occupied=$t.context.occupied;scored=$t.context.scored;error_context_q4=$t.context.error_context_q4;error_global_q4=$t.context.error_global_q4;context_used=$t.context.context_used}}
        # Preserve per-case trajectory files with stable relative names in artifact.
        $reportDir="dist/CONTEXT-TRACES/$($case.name)/$mode"
        New-Item -ItemType Directory -Force $reportDir | Out-Null
        Copy-Item (Join-Path $t.directory 'robot.csv') "$reportDir/robot.csv"
        Copy-Item (Join-Path $t.directory 'world.json') "$reportDir/world.json"
        Copy-Item (Join-Path $t.directory 'summary.json') "$reportDir/summary.json"
        Remove-Item "dist/$output" -Recurse -Force
    }
    $random=$results['context-control'];$global=$results['context-global'];$specific=$results.contextual
    foreach($other in @($global,$specific)){
        if (($random.initial | ConvertTo-Json -Depth 8 -Compress) -ne ($other.initial | ConvertTo-Json -Depth 8 -Compress)) { throw "Unpaired context worlds" }
    }
    $pairs+=@{case=$case.name;seed=$case.seed;initial=$random.initial;control=$random;global=$global;contextual=$specific;comfort_delta_vs_global=($specific.comfort_fraction-$global.comfort_fraction);discomfort_delta_vs_global=($specific.mean_discomfort_c-$global.mean_discomfort_c)}
}
$sumComfort=0.0;$sumDiscomfort=0.0;$used=0
foreach($p in $pairs){$sumComfort+=$p.comfort_delta_vs_global;$sumDiscomfort+=$p.discomfort_delta_vs_global;$used+=$p.contextual.context.context_used}
if($used -lt 1){throw "No contextual exploitation observed"}
$report=@{pairs=$pairs;mean_comfort_delta_vs_global=($sumComfort/$pairs.Count);mean_discomfort_delta_vs_global=($sumDiscomfort/$pairs.Count);context_exploits=$used;note='Descriptive paired trial; same Q4 arithmetic, different conditioning. Equal instruction budgets, not equal epoch counts.'}
$report | ConvertTo-Json -Depth 12 | Set-Content dist/THERMOBOT-CONTEXT.json
$report | ConvertTo-Json -Depth 12 -Compress | Write-Output
Remove-Item dist/context.json
