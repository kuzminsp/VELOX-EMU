#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
out="${1:-out}"
mkdir -p "$out"
for mode in passive spontaneous; do
 flag=0
 if [[ "$mode" == spontaneous ]]; then flag=1; fi
 riscv64-unknown-elf-gcc -march=rv32ec_zicsr -mabi=ilp32e -Os -ffreestanding -fno-builtin -fno-pic -msmall-data-limit=0 -nostdlib -nostartfiles -Wl,--build-id=none,-T,link.ld,-Map,"$out/thermobot-$mode.map" -DSPONTANEOUS="$flag" start.S main.c -o "$out/thermobot-$mode.elf"
 riscv64-unknown-elf-objcopy -O binary "$out/thermobot-$mode.elf" "$out/thermobot-$mode.bin"
 riscv64-unknown-elf-size "$out/thermobot-$mode.elf"
 test "$(wc -c < "$out/thermobot-$mode.bin")" -le 16384
done
