# SPDX-License-Identifier: MIT OR Apache-2.0
$ErrorActionPreference='Stop'
function Phase([string]$Name,[double]$Base,[double]$GX,[double]$GY,[int]$Instructions=2000000){
    return @{Name=$Name;Instructions=$Instructions;TemperatureBase=$Base;GradientX=$GX;GradientY=$GY;Wave=0}
}
$cases=@(
    @{name='x-reversal';seed=123;world=@{HeadingDegrees=0};phases=@((Phase 'A' 16 14 0),(Phase 'B' 30 (-14) 0),(Phase 'A-return' 16 14 0))},
    @{name='y-reversal';seed=456;world=@{StartX=200;StartY=250;HeadingDegrees=90};phases=@((Phase 'A' 17 0 14),(Phase 'B' 31 0 (-14)),(Phase 'A-return' 17 0 14))},
    @{name='diagonal-reversal';seed=789;world=@{StartX=350;StartY=250;HeadingDegrees=45};phases=@((Phase 'A' 16 7 7),(Phase 'B' 30 (-7) (-7)),(Phase 'A-return' 16 7 7))},
    @{name='static-field';seed=987;world=@{StartX=250;StartY=750;HeadingDegrees=270};phases=@((Phase 'A' 17 0 14),(Phase 'B' 17 0 14),(Phase 'A-return' 17 0 14))}
)
function Check-Close($A,$B,$Label){
    if([Math]::Abs([double]$A-[double]$B) -gt 0.000001){throw "Phase accounting mismatch: $Label ($A versus $B)"}
}
function Field-Temperature($Spec,$Pose,$World){
    # Force numeric arithmetic: untyped negative arguments may be strings in PowerShell.
    $x=[double]$Pose.x_mm/[double]$World.width
    $y=[double]$Pose.y_mm/[double]$World.height
    return ([double]$Spec.TemperatureBase + [double]$Spec.GradientX*$x + [double]$Spec.GradientY*$y + [double]$Spec.Wave*[Math]::Sin(2*[Math]::PI*$y))
}
# Validate both negative gradients before committing to long emulator runs.
$probePose=@{x_mm=200.0;y_mm=250.0}
$probeWorld=@{width=1000.0;height=1000.0}
Check-Close (Field-Temperature $cases[0].phases[1] $probePose $probeWorld) 27.2 'negative X gradient'
Check-Close (Field-Temperature $cases[1].phases[1] $probePose $probeWorld) 27.5 'negative Y gradient'
function Run-Continuous($Case,$Mode,$Repeat=1){
    $name="$($Case.name)-$Mode"
    $output="continuous-$name"
    $total=0;foreach($phase in $Case.phases){$total+=$phase.Instructions}
    $config=@{Firmware="thermobot/thermobot-$Mode.bin";Output=$output;Instructions=$total;TicksPerSecond=100000;Obstacles=$true;Repeat=$Repeat;Trace=$false;ObserveThermobot=$true;Seed=$Case.seed;World=$Case.world;ThermalPhases=$Case.phases}
    if($Mode -in @('paced-plan-control','paced-plan')){$config.ExperienceCheckpoint=$true}
    $config | ConvertTo-Json -Depth 8 | Set-Content dist/continuous.json
    & dist/VELOX-Experiment.exe dist/continuous.json | Out-Null
    if($LASTEXITCODE -ne 0){throw "Continuous experiment failed: $name"}
    $r=@(Get-Content "dist/$output/summary.json" -Raw | ConvertFrom-Json)
    if($r.Count -ne $Repeat){throw "Wrong continuous trial count"}
    $expectedMode=switch($Mode){'paced-avoid-control'{12};'paced-avoid-balanced'{14};'paced-life'{15};'paced-surprise'{16};'paced-trace'{17};'paced-body-control'{18};'paced-body'{19};'paced-trust-control'{20};'paced-trust-fixed'{21};'paced-trust'{22};'paced-plan-control'{23};'paced-plan'{24}}
    foreach($t in $r){
        if($t.instructions -ne $total -or $t.observation.mode -ne $expectedMode -or $t.phases.Count -ne $Case.phases.Count){throw "Continuous guest incomplete"}
        if($Mode -in @('paced-plan-control','paced-plan') -and ($t.experience.accepted -ne 1 -or $t.experience.restored -ne 0)){throw "Continuous guest not a cold boot"}
        $prior=$null;$end=0
        $sums=@{seconds=0.0;comfort_seconds=0.0;contact_seconds=0.0;discomfort_degree_seconds=0.0;travel_mm=0.0}
        for($i=0;$i -lt $t.phases.Count;$i++){
            $p=$t.phases[$i];$spec=$Case.phases[$i]
            if($p.name -ne $spec.Name -or $p.start_instruction -ne $end -or $p.end_instruction -ne ($end+$spec.Instructions)){throw "Inexact phase boundary"}
            $end=$p.end_instruction
            if($p.seconds -le 0 -or $p.comfort_seconds -lt -0.000001 -or $p.comfort_seconds -gt ($p.seconds+0.000001) -or $p.contact_seconds -lt -0.000001 -or $p.contact_seconds -gt ($p.seconds+0.000001)){throw "Invalid phase metrics"}
            if($null -ne $p.first_comfort_seconds -and ($p.first_comfort_seconds -lt 0 -or $p.first_comfort_seconds -gt ($p.seconds+0.000001))){throw "Invalid first comfort time"}
            if($p.guest.mode -ne $expectedMode -or $p.guest.occupied -gt 288 -or $p.guest.steps -lt 10){throw "Invalid guest phase snapshot"}
            foreach($edge in @('start_pose','end_pose')){
                $pose=$p.$edge
                $temp=Field-Temperature $spec $pose $t.initial
                Check-Close $pose.temp_c $temp "$($p.name) $edge temperature"
            }
            if($prior){
                if($p.start_ticks -ne $prior.end_ticks -or $p.guest.epochs -le $prior.guest.epochs -or $p.guest.updates -le $prior.guest.updates -or $p.guest.occupied -lt $prior.guest.occupied){throw "Guest continuity mismatch"}
                foreach($key in @('x_mm','y_mm','heading_rad','distance_mm')){Check-Close $p.start_pose.$key $prior.end_pose.$key $key}
                Check-Close $p.start_seconds $prior.end_seconds 'virtual time'
            }
            foreach($key in @($sums.Keys)){$sums[$key]+=$p.$key}
            $prior=$p
        }
        foreach($key in $sums.Keys){Check-Close $sums[$key] $t.$key $key}
        if($prior.guest.epochs -ne $t.observation.epochs -or $prior.guest.steps -ne $t.policy.steps){throw "Final guest counter mismatch"}
    }
    if($Repeat -gt 1){
        foreach($key in @('initial','phases','observation','policy','avoidance','experience')){
            if(($r[0].$key | ConvertTo-Json -Depth 16 -Compress) -ne ($r[1].$key | ConvertTo-Json -Depth 16 -Compress)){throw "Continuous replay mismatch: $key"}
        }
    }
    $t=$r[0];$folder="dist/PLAN-TRACES/$name"
    New-Item -ItemType Directory -Force $folder | Out-Null
    foreach($file in @('summary.json','robot.csv','world.json','phases.json')){Copy-Item (Join-Path $t.directory $file) "$folder/$file"}
    $metrics=@();$lastSteps=0;$lastUpdates=0;$lastExplore=0
    foreach($p in $t.phases){
        $metrics+=@{name=$p.name;seconds=$p.seconds;start_pose=$p.start_pose;end_pose=$p.end_pose;first_comfort_seconds=$p.first_comfort_seconds;comfort_fraction=$p.comfort_seconds/$p.seconds;mean_discomfort_c=$p.discomfort_degree_seconds/$p.seconds;contact_seconds=$p.contact_seconds;travel_mm=$p.travel_mm;guest=$p.guest;phase_steps=($p.guest.steps-$lastSteps);phase_updates=($p.guest.updates-$lastUpdates);phase_explore=($p.guest.explore-$lastExplore)}
        $lastSteps=$p.guest.steps;$lastUpdates=$p.guest.updates;$lastExplore=$p.guest.explore
    }
    Remove-Item "dist/$output" -Recurse -Force
    return @{initial=$t.initial;phases=$metrics;seconds=$t.seconds;comfort_fraction=$t.comfort_seconds/$t.seconds;mean_discomfort_c=$t.discomfort_degree_seconds/$t.seconds;contact_seconds=$t.contact_seconds;trace="PLAN-TRACES/$name"}
}
$pairs=@()
foreach($case in $cases){
    $results=@{}
    foreach($mode in @('paced-plan-control','paced-plan')){$results[$mode]=Run-Continuous $case $mode}
    $control=$results['paced-plan-control'];$model=$results['paced-plan']
    if(($control.initial | ConvertTo-Json -Depth 8 -Compress) -ne ($model.initial | ConvertTo-Json -Depth 8 -Compress)){throw 'Unpaired body worlds'}
    if([Math]::Abs([long]$control.phases[-1].guest.epochs-[long]$model.phases[-1].guest.epochs) -gt 8){throw 'Body decision counts diverge'}
    foreach($variant in @($control,$model)){
        $planning=$variant.phases[-1].guest.plan
        if($planning.changed -gt $planning.considered){throw 'Invalid planning counters'}
        $g=$variant.phases[-1].guest.trust
        if($g.scored -lt 1 -or $g.changes -gt ($g.temp_used+$g.range_used)){throw 'Invalid reliability telemetry'}
        foreach($cell in $g.confidence){if([Math]::Abs($cell.temp) -gt 7 -or [Math]::Abs($cell.range) -gt 7){throw 'Confidence outside bounds'}}
        if([Math]::Abs([long]$control.phases[-1].guest.epochs-[long]$variant.phases[-1].guest.epochs) -gt 8){throw 'Trust decision counts diverge'}
        if(($control.initial | ConvertTo-Json -Depth 8 -Compress) -ne ($variant.initial | ConvertTo-Json -Depth 8 -Compress)){throw 'Unpaired trust worlds'}
    }
    $pairs+=@{case=$case.name;control=$control;model=$model}
}
# Non-round boundary regression, with exactly the same initial conditions and firmware twice.
$short=@{name='boundary-replay';seed=789;world=@{HeadingDegrees=90};phases=@((Phase 'A' 16 14 0 401123),(Phase 'B' 30 (-14) 0 403456),(Phase 'A-return' 16 14 0 405789))}
$replay=Run-Continuous $short 'paced-plan' 2
$totalPlans=0;foreach($pair in $pairs){$totalPlans+=$pair.model.phases[-1].guest.plan.considered}
if($totalPlans -lt 1){throw 'No supported two-step branches evaluated'}
$report=@{total_plans=$totalPlans;pairs=$pairs;boundary_replay=$replay;note='One uninterrupted guest session per trial; thermal field switches at instruction boundaries only. Robot pose, SRAM and counters are never reset. Phase snapshots may interrupt a guest update and reflect raw counters. First comfort is sampled at host integration steps, not continuous dwell. Comparison is descriptive, not a claim of adaptation superiority.'}
$report | ConvertTo-Json -Depth 16 | Set-Content dist/THERMOBOT-PLAN.json
$report | ConvertTo-Json -Depth 16 -Compress | Write-Output
Remove-Item dist/continuous.json
