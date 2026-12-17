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

## 0.8.0: prediction-driven choice
Two matched variants: control and adaptive. Both acquire associations, forecast
before acting, use the same discrete output pairs (0,5,10,15 per motor), and
compute a candidate for each sufficiently sampled action (at least two samples).
The adaptive variant selects the candidate predicted to reduce distance from the
innate comfort interval 471..511 ADC codes, with a weak motor effort penalty;
25% of eligible decisions remain random. Before any adequately sampled action,
it explores randomly. The control variant always chooses a random action, while
still computing and reporting the candidate. Decisions depend only on current
temperature, learnt action statistics and the guest PRNG, not world geometry.
The memory is still marginal: directional changes and previous observations
can confound predictions. There is no obstacle avoidance policy, position map,
or persistence. Forward-only actuator limitations and instruction-timed PWM
remain. No specific success rate is assumed.
Observer version 4: mode 4 = control, mode 5 = adaptive, previous 400 bytes
unchanged; 68-byte double-buffered decision report at 0x20000190. Static RAM
468 bytes, leaving 1580 bytes for stack/future work.
Paired trials use the same world manifests and instruction budgets, not equal
numbers of action epochs. Host reports time in comfort, integrated thermal
discomfort in degree-seconds, collision time and travel. The test establishes
valid execution and use of learned scores, not superiority across environments.

## 0.8.1: context and fractional forecasts
Version 5 mode 6 (context-control), 7 (context-global), 8 (contextual).
The guest classifies its previous observed temperature change as falling,
stable or rising; range below 128 ADC codes is near, otherwise far. Six
contexts times 16 actions form 96 four-byte statistics cells. Context is
captured before the action, the next observed temperature change updates that
cell. A context mean is used only after two prior observations, otherwise
the global mean is used. A 31-count cap with halving keeps each sum in int16.
All three images learn the same kinds of statistics and evaluate candidates;
control chooses randomly, global learner scores the Q4 global means, contextual
learner scores Q4 context means when supported. Q4 retains fractional ADC steps.
The old 0.8.0 images are unchanged as historical controls. Separate paired
prospective error totals compare both Q4 estimates on the same supported
transitions prior to updating memory. Context is not a true heading or a full
Markov state, nor does range implement obstacle avoidance. No advantage assumed.
Observer version 5 adds 416 bytes at 0x200001d4 (468-byte prefix unchanged),
total static RAM 884 bytes. Context counters and cells are not atomic on
arbitrary instruction stops. The experiment tolerates a partial last transition.
