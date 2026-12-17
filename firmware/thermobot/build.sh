#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
out="${1:-out}"
mkdir -p "$out"
for mode in passive spontaneous associative predictive control adaptive; do
 flag=0; assoc=0; pred=0; policy=0; adaptive=0
 if [[ "$mode" != passive ]]; then flag=1; fi
 if [[ "$mode" == associative || "$mode" == predictive || "$mode" == control || "$mode" == adaptive ]]; then assoc=1; fi
 if [[ "$mode" == predictive || "$mode" == control || "$mode" == adaptive ]]; then pred=1; fi
 if [[ "$mode" == control || "$mode" == adaptive ]]; then policy=1; fi
 if [[ "$mode" == adaptive ]]; then adaptive=1; fi
 riscv64-unknown-elf-gcc -march=rv32ec_zicsr -mabi=ilp32e -Os -ffreestanding -fno-builtin -fno-pic -msmall-data-limit=0 -nostdlib -nostartfiles -Wl,--build-id=none,-T,link.ld,-Map,"$out/thermobot-$mode.map" -DSPONTANEOUS="$flag" -DASSOCIATIVE="$assoc" -DPREDICTIVE="$pred" -DPOLICY="$policy" -DADAPTIVE="$adaptive" start.S main.c -o "$out/thermobot-$mode.elf"
 riscv64-unknown-elf-objcopy -O binary "$out/thermobot-$mode.elf" "$out/thermobot-$mode.bin"
 riscv64-unknown-elf-size "$out/thermobot-$mode.elf"
 test "$(wc -c < "$out/thermobot-$mode.bin")" -le 16384
done
