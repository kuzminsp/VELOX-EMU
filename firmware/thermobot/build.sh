#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
out="${1:-out}"
mkdir -p "$out"
modes=(passive spontaneous associative predictive control adaptive context-control context-global contextual td-control td-immediate td-delayed avoid-control avoid-thermal avoid-balanced life surprise paced-avoid-control paced-avoid-balanced paced-life paced-surprise paced-trace paced-body-control paced-body paced-trust-control paced-trust-fixed paced-trust paced-plan-control paced-plan)
shift || true
if [[ $# -gt 0 ]]; then
 for requested in "$@"; do
  found=0; for known in "${modes[@]}"; do [[ "$requested" == "$known" ]] && found=1; done
  [[ "$found" == 1 ]] || { echo "Unknown firmware variant: $requested" >&2; exit 2; }
 done
 modes=("$@")
fi
for mode in "${modes[@]}"; do
 flag=0; assoc=0; pred=0; policy=0; adaptive=0; ctx=0; ctxmode=0; td=0; tdmode=0; avoid=0; avoidmode=0; life=0; surprise=0; paced=0; trace=0; body=0; bodyuse=0; trust=0; trustmode=0; plan=0; planuse=0
 variant="$mode"
 if [[ "$mode" == paced-* ]]; then paced=1; mode="${mode#paced-}"; fi
 if [[ "$mode" != passive ]]; then flag=1; fi
 if [[ "$mode" == associative || "$mode" == predictive || "$mode" == control || "$mode" == adaptive ]]; then assoc=1; fi
 if [[ "$mode" == predictive || "$mode" == control || "$mode" == adaptive ]]; then pred=1; fi
 if [[ "$mode" == control || "$mode" == adaptive ]]; then policy=1; fi
 if [[ "$mode" == adaptive ]]; then adaptive=1; fi
 if [[ "$mode" == context-* || "$mode" == contextual ]]; then assoc=1; pred=1; policy=1; ctx=1; fi
 if [[ "$mode" == context-global ]]; then ctxmode=1; fi
 if [[ "$mode" == contextual ]]; then ctxmode=2; fi
 if [[ "$mode" == td-* ]]; then assoc=1; pred=1; policy=1; td=1; fi
 if [[ "$mode" == td-immediate ]]; then tdmode=1; fi
 if [[ "$mode" == td-delayed ]]; then tdmode=2; fi
 if [[ "$mode" == avoid-* ]]; then policy=1; avoid=1; fi
 if [[ "$mode" == avoid-thermal ]]; then avoidmode=1; fi
 if [[ "$mode" == avoid-balanced ]]; then avoidmode=2; fi
 if [[ "$mode" == plan || "$mode" == plan-control ]]; then
  plan=1; if [[ "$mode" == plan ]]; then planuse=1; fi; mode=trust
 fi
 if [[ "$mode" == trust* ]]; then
  trust=1; if [[ "$mode" == trust-fixed ]]; then trustmode=1; fi
  if [[ "$mode" == trust ]]; then trustmode=2; fi; mode=body-control
 fi
 if [[ "$mode" == body || "$mode" == body-control ]]; then
  body=1; if [[ "$mode" == body ]]; then bodyuse=1; fi; mode=surprise
 fi
 if [[ "$mode" == trace ]]; then trace=1; mode=surprise; fi
 if [[ "$mode" == life || "$mode" == surprise ]]; then policy=1; avoid=1; avoidmode=2; life=1; fi
 if [[ "$mode" == surprise ]]; then surprise=1; fi
 riscv64-unknown-elf-gcc -march=rv32ec_zicsr -mabi=ilp32e -Os -ffreestanding -fno-builtin -fno-pic -msmall-data-limit=0 -nostdlib -nostartfiles -Wl,--build-id=none,-T,link.ld,-Map,"$out/thermobot-$variant.map" -DSPONTANEOUS="$flag" -DASSOCIATIVE="$assoc" -DPREDICTIVE="$pred" -DPOLICY="$policy" -DADAPTIVE="$adaptive" -DCONTEXTUAL="$ctx" -DCONTEXT_MODE="$ctxmode" -DTD="$td" -DTD_MODE="$tdmode" -DAVOID="$avoid" -DAVOID_MODE="$avoidmode" -DLIFE="$life" -DSURPRISE="$surprise" -DPACED="$paced" -DTRACE_LEARN="$trace" -DBODY_MODEL="$body" -DBODY_USE="$bodyuse" -DTRUST_MODEL="$trust" -DTRUST_MODE="$trustmode" -DPLAN_MODEL="$plan" -DPLAN_USE="$planuse" start.S main.c -o "$out/thermobot-$variant.elf"
 riscv64-unknown-elf-objcopy -O binary "$out/thermobot-$variant.elf" "$out/thermobot-$variant.bin"
 riscv64-unknown-elf-size "$out/thermobot-$variant.elf"
 test "$(wc -c < "$out/thermobot-$variant.bin")" -le 16384
done
