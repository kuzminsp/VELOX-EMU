# SPDX-License-Identifier: MIT OR Apache-2.0
$ErrorActionPreference='Stop'
$fieldA=@{TemperatureBase=16;GradientX=14;GradientY=0;Wave=0}
$fieldB=@{TemperatureBase=30;GradientX=-14;GradientY=0;Wave=0}
function Run-Episode($Name,$World,$Instructions,$InputRecord,$ExpectedRestore,$ExpectedCrc,$Repeat=1){
    $output="life-$Name"
    $config=@{Firmware='thermobot/thermobot-life.bin';Output=$output;Instructions=$Instructions;TicksPerSecond=100000;Obstacles=$true;Repeat=$Repeat;Trace=$false;ObserveThermobot=$true;ExperienceCheckpoint=$true;Seed=123;World=$World}
    if($InputRecord){$config.ExperienceInput=$InputRecord}
    $config | ConvertTo-Json -Depth 8 | Set-Content dist/life.json
    & dist/VELOX-Experiment.exe dist/life.json | Out-Null
    if($LASTEXITCODE -ne 0){throw "Life experiment failed: $Name"}
    $r=@(Get-Content "dist/$output/summary.json" -Raw | ConvertFrom-Json)
    if($r.Count -ne $Repeat){throw "Wrong episode count"}
    foreach($t in $r){
        $e=$t.experience;$p=$t.policy;$m=$t.avoidance
        if($t.instructions -ne $Instructions -or $t.observation.version -ne 8 -or $t.observation.mode -ne 15 -or $e.accepted -ne 1){throw "Life guest did not boot"}
        if($e.restored -ne $ExpectedRestore -or ($null -ne $ExpectedCrc -and $e.crc -ne $ExpectedCrc)){throw "Life imported wrong checkpoint"}
        if($m.updates -lt 100 -or $m.occupied -lt $e.restored -or $m.occupied -gt 288 -or $p.exploit -lt 10){throw "Life did not learn"}
        if([Math]::Abs([long]($e.low_rate+$e.normal_rate+$e.high_rate)-[long]$p.steps) -gt 1){throw "Exploration accounting mismatch"}
        if([Math]::Abs([long]$e.snapshot_occupied-[long]$m.occupied) -gt 1){throw "Checkpoint accounting mismatch"}
        if((Get-Item (Join-Path $t.directory 'experience.bin')).Length -ne 628){throw "Checkpoint size mismatch"}
    }
    if($Repeat -gt 1){
        foreach($key in @('initial','experience','avoidance','policy','comfort_seconds','contact_seconds','discomfort_degree_seconds','x_mm','y_mm')){
            if(($r[0].$key | ConvertTo-Json -Depth 12 -Compress) -ne ($r[1].$key | ConvertTo-Json -Depth 12 -Compress)){throw "Warm replay mismatch: $key"}
        }
    }
    $t=$r[0];$folder="dist/LIFE-TRACES/$Name"
    New-Item -ItemType Directory -Force $folder | Out-Null
    foreach($file in @('experience.bin','summary.json','robot.csv','world.json')){Copy-Item (Join-Path $t.directory $file) "$folder/$file"}
    Copy-Item "dist/$output/experience-input.bin" "$folder/experience-input.bin"
    Remove-Item "dist/$output" -Recurse -Force
    return @{name=$Name;initial=$t.initial;experience=$t.experience;policy=$t.policy;seconds=$t.seconds;comfort_fraction=($t.comfort_seconds/$t.seconds);mean_discomfort_c=($t.discomfort_degree_seconds/$t.seconds);contact_seconds=$t.contact_seconds;travel_mm=$t.travel_mm;record="LIFE-TRACES/$Name/experience.bin"}
}
$train=Run-Episode 'train-a' $fieldA 5000000 '' 0 $null
if($train.experience.snapshot_occupied -lt 4){throw "Training did not produce experience"}
$stages=@();$prior=$train
foreach($stage in @(@{name='familiar-a';world=$fieldA;repeat=2},@{name='changed-b';world=$fieldB;repeat=1},@{name='return-a';world=$fieldA;repeat=1})){
    $warm=Run-Episode "$($stage.name)-warm" $stage.world 3000000 $prior.record $prior.experience.snapshot_occupied $prior.experience.snapshot_crc $stage.repeat
    $cold=Run-Episode "$($stage.name)-cold" $stage.world 3000000 '' 0 $null
    if(($warm.initial | ConvertTo-Json -Depth 8 -Compress) -ne ($cold.initial | ConvertTo-Json -Depth 8 -Compress)){throw "Unpaired stage worlds"}
    $stages+=@{stage=$stage.name;warm=$warm;cold=$cold;comfort_delta=($warm.comfort_fraction-$cold.comfort_fraction);discomfort_delta=($warm.mean_discomfort_c-$cold.mean_discomfort_c);contact_delta=($warm.contact_seconds-$cold.contact_seconds)}
    $prior=$warm
}
$report=@{training=$train;stages=$stages;note='Matched initial pose and field, same exploration rule, warm imports only prior Q values and masks. Host checkpoint persistence, not guest flash programming. No transfer benefit assumed.'}
$report | ConvertTo-Json -Depth 12 | Set-Content dist/THERMOBOT-LIFE.json
$report | ConvertTo-Json -Depth 12 -Compress | Write-Output
Remove-Item dist/life.json
