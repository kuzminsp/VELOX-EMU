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

## 0.8.2: delayed reward / temporal difference
Version 6 modes 9 (td-control), 10 (td-immediate), 11 (td-delayed), all use
nine observable states (cold/comfortable/hot times previous temperature trend)
and 16 identical motor action pairs. The 0.8.1 context memory is replaced, not
added to. Global associations and prediction records remain diagnostics.
Innate reward = 16*(previous thermal deficit - current thermal deficit) + 8
when inside comfort. This shapes behaviour but never supplies a movement label.
Tabular Q-learning updates the previous state/action after observing the next
state: Q += (r + gamma*max(Qnext) - Q)/4 with bounded signed Q4 values and
a minimum one-unit step for nonzero residuals. Bootstrap considers sampled
actions only. Immediate learner uses gamma=0; delayed and random use gamma=7/8.
Random computes values but never acts on them. Learners exploit the best
sampled action with 75% probability, explore 25%, and fall back when no action
is sampled in that state. This is a partially observed task: no position,
heading, obstacle policy or explicit trajectory plan. Q learning may not
converge in this representation. No performance advantage assumed.
Version 6 adds 464 bytes at 0x200001d4 (same address as version 5 context,
mutually exclusive): eight 32-bit telemetry words, 144 signed 16-bit Q values,
144 saturating byte visit counts. 932 bytes total static RAM, 1116 stack
reserve. Counters are non-atomic at arbitrary stops. Paired tests compare
random, immediate and delayed within the same 30s simulated budgets.

## 0.8.3: proximity as a second innate discomfort
Version 7 modes 12 (avoid-control), 13 (avoid-thermal), 14 (avoid-balanced).
All use 18 observable states (previous nine thermal/trend states x range
near/far), 16 motor pairs, alpha=1/4, gamma=7/8 and 25% exploration.
Front ADC below 154 (~150 mm in the current virtual sensor) defines risk
max(0,154-range). Secondary reward in Q4 units is
2*(previous risk-current risk)-current risk/4 (integer truncation).
Thermal-only excludes this reward although it observes range and records both
components. Balanced adds it. Random uses the combined reward only for
diagnostics; action selection remains random. No contact flag or pose given
to guest; no prescribed obstacle maneuver. A single front sensor cannot
guarantee collision avoidance, especially during turning.
Compact memory: version 7 retains only the 40-byte observation prefix,
68-byte policy report at 0x20000028, and 656-byte learning record at 0x2000006c
(44-byte counters, 288 signed int16 Q values, 18 uint16 visited masks).
Historical diagnostic tables are omitted for these modes; old binaries and
observation layouts are preserved. Static RAM 764 bytes, stack reserve 1284.
Reward weights and cutoff are experimental design choices, not calibrated
hardware safety parameters. Report contact time independently on the host.

## 0.8.4: separate lives, durable experiment checkpoints
Observer version 8, mode 15 (life), retains version 7 table and policy layout,
adding 28-byte telemetry at 0x200002fc (792 bytes static RAM, 1256 stack reserve).
A portable little-endian VEX1 record, 628 bytes, holds the 288 Q4 values and
18 visited masks, length and CRC32. Code is restricted below flash offset
0x3c00; the record occupies part of the last 1 KiB. On startup the guest
verifies header, CRC and all Q bounds/visited invariants before copying.
It does not restore counters, PRNG or physical state. A blank valid record
provides a matched cold boot. Experiment CLI supports ExperienceCheckpoint:true
and an optional ExperienceInput path. It constructs a temporary flash image
with the record, verifies actual guest restore telemetry, and saves the next
experience.bin from the paused guest SRAM. This is durable host-file assisted
persistence, NOT autonomous hardware flash erase/programming or reset survival.
New exploration probability is 1/8 in comfortable clear state, 1/2 after 16
successive nonpositive reward transitions otherwise, 1/4 by default.
The host does not provide a phase change notification to the guest.
Paired staged trials boot in identical initial pose/world for each comparison;
warm boot imports the prior trained Q table, cold boot imports a valid empty
record. Training in field A, familiar field A replay, changed field B, return A.
This is episodic transfer; continuous environmental changes without reboot
and physical flash programming remain future work. No transfer benefit assumed.


## v0.8.5: continuous life in a changing world

The Windows experiment runner accepts an optional `ThermalPhases` array.
Each phase has a unique name, a positive instruction budget and four field
coefficients. Budgets must sum to `Instructions`; the array cannot be combined
with `World.RandomField`. Every field must stay within 0–50 °C. Example:

```json
{
  "Firmware": "thermobot/thermobot-life.bin",
  "Output": "continuous-test",
  "Instructions": 6000000,
  "TicksPerSecond": 100000,
  "Obstacles": true,
  "Repeat": 1,
  "Seed": 123,
  "Trace": false,
  "ObserveThermobot": true,
  "ExperienceCheckpoint": true,
  "ThermalPhases": [
    {"Name":"A","Instructions":2000000,"TemperatureBase":16,"GradientX":14,"GradientY":0,"Wave":0},
    {"Name":"B","Instructions":2000000,"TemperatureBase":30,"GradientX":-14,"GradientY":0,"Wave":0},
    {"Name":"A-return","Instructions":2000000,"TemperatureBase":16,"GradientX":14,"GradientY":0,"Wave":0}
  ]
}
```

Use `VELOX-Experiment.exe config.json` from the Windows package. The runner
changes only the field coefficients at exact instruction boundaries in a
single live session. It does not reset the CPU, RAM, actuators, pose or
obstacles, and the guest receives only the usual temperature/range ADC
samples. The phase summary contains start/end poses, first sampled comfort
time (null when never observed), differential comfort/discomfort/contact/
travel totals and cumulative guest counters plus Q-table CRC. The phased
CSV adds a zero-based phase_index column; the static CSV schema is unchanged.
Phase snapshots are read-only and can interrupt a guest update.

CI runs two A-B-A schedules with the random control (mode 12), fixed
exploration Q-learning (mode 14) and adaptive exploration (mode 15).
Each trial starts cold and remains continuous. A separate short replay checks
non-multiple-of-1000 boundaries and reproducibility. Artifacts:
`THERMOBOT-CONTINUOUS.json` and `CONTINUOUS-TRACES/`.
The comparison is descriptive: virtual time is instruction-scaled, not
cycle-accurate, and mode 15 has additional instruction overhead.
This release changes the experimental environment, not the guest firmware.

## 0.8.6: unexpected sensory transitions
Mode 16 (thermobot-surprise) preserves observer version 8 and the 628-byte
Q-table checkpoint ABI. A new 92-byte report/predictor at 0x20000318 holds
16 action-conditioned temperature means (Q4), mean absolute residuals and
sample counters plus seven uint32 telemetry words. Static RAM 884 bytes.
Before learning, test whether the observed temperature delta is at least
24 ADC counts (~1.17 C), or after four ordinary samples whether the residual
is >=12 counts and exceeds 4*spread+4. Such a transition is ambiguous, not
proof of external change. Exclude it from the predictor and Q update; halve
visited values in only the previous/current state rows, leaving masks intact.
For 24 choices boost exploration to 50% and use alpha=1/2 on subsequent
ordinary transitions (the final boosted choice is followed by normal alpha).
Otherwise retain life policy and alpha=1/4. The predictor itself is volatile;
only Q values and visited masks survive via the existing host checkpoint.
The phased comparison adds mode 16 beside all three historical controls.
No new sensor, phase flag or pose is supplied to the guest. Thresholds and
boost duration are hypotheses; abrupt motion, noise and continuous changes
may cause false detections or missed detections. No benefit assumed.

## 0.8.7: timer-paced control experiment
Four additional paced-* images retain their original learning modes and observer layouts. TIM2 runs modulo 65536 at abstract tick rate with PSC=0. Each decision interval reserves 4096 ticks for computation (motors off), then 32 PWM frames of 512 ticks, with falling edges scheduled at level*32 ticks. Total 20480 ticks per decision. GPIO is driven by guest polling, not hardware alternate-function PWM. Polling and MMIO instruction latency still introduce edge jitter, and the fixed computation window assumes the algorithm completes within 4096 ticks. Tests compare decision counts across modes and retain historical unpaced experiments. No Windows-side motor commands or new sensor information. Physical clock calibration and true hardware PWM remain future work.

## 0.8.8: truncated eligibility history
Mode 17 (paced-trace) adds a 36-byte record at 0x20000374, total static
RAM 920 bytes, leaving 1128 bytes for stack. Retains TIM2 pacing and mode 16
surprise logic. Six recent unique state/action keys, newest first. Each
ordinary transition computes the same pre-update TD error as the baseline,
updates the current Q cell, then applies alpha*error/2, /4, ... /64 to the
retained preceding keys (integer truncation; no second update of current
key). Repeated keys move to front. Clear history on surprise or before a
non-greedy choice (including cold fallback); this is a truncated Watkins-style
heuristic, not exact dense Q(lambda). No sensor history beyond encoded states,
no explicit learned sequences or macro-actions. Q values remain bounded and
visited masks unchanged by propagation. History is volatile across reboot;
checkpoint ABI unchanged. Compare paced-trace versus paced-surprise in two
A-B-A worlds plus deterministic boundary replay. Report propagation counts,
positive/negative corrections, clears and max depth. CI verifies arithmetic,
bounds, truncation and matched decision counts; superiority not required.

## 0.8.9: learned sensorimotor model
Two TIM2-paced variants, mode 18 (paced-body-control) and mode 19
(paced-body), compute identical action-conditioned temperature/range
predictions, ordinary Q updates and surprise handling. No eligibility
history in either, to isolate the effect of model guidance. Temperature
mean is reused from surprise_memory. Additional range mean Q4, absolute
residual and sample count for each of 16 actions. 100 bytes at 0x20000374,
984 bytes static RAM, 1064 bytes remaining for stack. Score both channels
prospectively on identical supported transitions against zero-change
baseline, then fit normal samples only; anomalous temperature transitions
are scored but excluded from fitting. At greedy choices, supported actions
(>=4 samples each, temperature spread <=4 ADC, range spread <=32 ADC)
receive bounded [-128,128] predicted one-step reward bonus to Q. Only mode
19 acts on the adjusted scores. Exploration and fallback unchanged.
This is a marginal sensorimotor model, not an identified physical body or
multi-step planning. It has no orientation/pose and may confound different
contexts. Existing Q checkpoint unchanged; predictor volatile. CI compares
both modes in X/Y reversal worlds and deterministic replay. No benefit assumed.

## 0.9.0: reliability-weighted sensor forecasts
Modes 20 (control), 21 (fixed guidance), 22 (reliability guidance) share the
same model, Q updates and TIM2 pacing; all compute both proposals. A 32-byte
record at 0x200003d8 packs independent temperature/range evidence scores
[-7,7] into two nibbles per action, plus four counters. Total static RAM
1016 bytes, 1032 bytes left for stack. Before fitting, on supported normal
transitions, reward a forecast beating zero change (+1); penalize worse
(-2); ties move evidence toward zero. Temperature anomalies reset both
scores for the implicated action. Positive confidence weights the channel's
predicted reward improvement over zero-change at 1/4, 1/2 or full weight;
nonpositive disables that channel. Retain residual gates and clamp combined
bonus to +/-128. Fixed guidance retains v0.8.9 raw bonus for comparison;
control ignores both proposals. This means calibrated mode changes both
reliability weighting and zero-change centering. No claim of isolated
weighting effect or calibrated probability. Both predictors and evidence
are volatile; Q checkpoint unchanged. Four paired scenarios include X/Y
reversals, diagonal reversal, static field, plus deterministic replay.

## 0.9.1: bounded two-step sensorimotor lookahead
Modes 23 (plan-control) and 24 (plan) share trust-weighted baseline and
compute the same two-step proposals. Rank at most two first actions by
Q plus confidence-weighted predicted reward; evaluate supported second
choices in predicted observable state, subtract existing max-Q bootstrap,
apply discounted bounded +/-64 uplift. Execute first action only; replan
on real observation. No extra sensors or persistent action sequence.
Forecasts marginal over pose; limited support, quantization and aliasing
can make lookahead misleading. Eight bytes telemetry at 0x200003f8;
1024 bytes static RAM, 1024 bytes remaining for stack. CI checks arithmetic,
fallback and four paired scenarios plus replay. No superiority assumed.
Selective build: bash firmware/thermobot/build.sh out paced-plan-control paced-plan
