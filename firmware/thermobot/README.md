# ThermoBot: birth experiment (0.6.2)
Two firmware variants compiled from the same C source for RV32EC/ILP32E.
Passive: no changes to outputs. Spontaneous: xorshift32 changes two scalar
outputs independently of comfort; no learning, action labels, or map.
Both sample ADC0/ADC1 and calculate a comfort score 0..1000. This score is
observed but does not influence outputs at this stage.
GPIO PC1/PC4 are forward-only software PWM; ADC0/ADC1 are temperature/range.
The MMIO adapter targets the current functional emulator; it is NOT a
hardware-qualified CH32V003 ADC driver (clock/calibration/EOC not validated).
The host may read the fixed 40-byte observation record at 0x20000000
using ObserveThermobot:true, only after execution. It never selects actions.
Build on Linux with bash build.sh after installing RISC-V GCC/binutils.
The startup intentionally has no data/bss initialization; linker asserts both
are empty, and the guest initializes its observation record.
Fixed guest RNG seed is separate from environmental seed.
Software PWM is instruction-timed, not calibrated to real time or linear duty.
