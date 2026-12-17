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

## 0.7.0: associative memory
Third firmware `thermobot-associative` retains spontaneous output selection and learns statistics only. On each cycle after the first, it attributes sensor and comfort deltas to the preceding output pair, quantized into 4x4 bins. Each bin holds count and three signed sums. At count 255 the statistics halve to avoid unbounded growth. This is a coarse marginal association, not proof of causality or a state-conditioned model. No memory-derived decisions yet. Version 2 observation retains the 40-byte prefix, followed by a 268-byte memory record. Reset clears memory; no persistence between lives. Host observation reads these records after execution, without influencing the policy. Instruction overhead can change physical timing; comparison at equal instruction budgets is not necessarily equal epoch count.

## 0.7.1: prospective prediction
The fourth image, thermobot-predictive, uses the same random action selection.
Before each action it predicts three signed deltas from prior observations in
the selected output bin. Only then does it actuate. At the next measurement it
scores this prediction before updating the bin. Unseen bins are counted as cold,
not included in error comparisons. Absolute error and the zero-change baseline
are accumulated separately for temperature ADC, range ADC, and comfort; compare
each channel only on the same scored transitions. No performance advantage is
assumed. Integer means truncate toward zero. Version 3 adds a 92-byte
double-buffered prediction report at 0x20000134; only complete scores are
published. The association record itself remains non-atomic at arbitrary stops.
Total static RAM is 400 bytes. Neither forecasts nor comfort control motors yet.
