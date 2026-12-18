# VELOX-EMU · VELOX ThermoBot

[English](README.md) | [Русский](README.ru.md) | [Original Renvo documentation](docs/RENVO-README.md)

[![Windows build](https://github.com/kuzminsp/VELOX-EMU/actions/workflows/windows-build.yml/badge.svg)](https://github.com/kuzminsp/VELOX-EMU/actions/workflows/windows-build.yml)
[![CI](https://github.com/kuzminsp/VELOX-EMU/actions/workflows/ci.yml/badge.svg)](https://github.com/kuzminsp/VELOX-EMU/actions/workflows/ci.yml)

**An experimental embedded reinforcement-learning agent on a CH32V003 RISC-V microcontroller with 2 KiB SRAM.**

VELOX Lab investigates how much acquired adaptive behaviour can fit into an inexpensive MCU. The ThermoBot firmware executes native guest instructions; Windows provides the simulated body, temperature field, obstacles and peripheral inputs, not action selection. The experiment grew out of VELOX-EMU, a Windows-oriented virtual laboratory derived from [Renvo Emulator (remu)](https://github.com/tinyrange/renvo_emu) by tinyrange and contributors. We retain upstream history, credit and license notices. This remains a GitHub fork; the experiment is logically distinct, not a separately registered repository yet.

## Research question

Can an agent with two ADC channels, two motor outputs, no map or heading sensor, and a fixed comfort objective acquire useful sensorimotor behaviour during its own lifetime?

- 18 observable states, 16 actions, 288 bounded Q values.
- Online reinforcement learning, exploration, selective attenuation of outdated values, prediction and independent forecast reliability.
- Bounded two-step lookahead in 0.9.1 (experimental, pending verification).
- Guest Q-table checkpoints (host-mediated; no physical flash persistence claimed).
- Deterministic paired controls, thermal reversals, static fields, telemetry and replay.

## Reproduce

See [firmware/thermobot/README.md](firmware/thermobot/README.md) for implementation history and exact experiments. Build all native variants using a RISC-V bare-metal GCC toolchain:

```sh
bash firmware/thermobot/build.sh out
# Focused firmware build:
bash firmware/thermobot/build.sh out paced-plan-control paced-plan
```

Windows packages and evidence: [Actions](https://github.com/kuzminsp/VELOX-EMU/actions/workflows/windows-build.yml). The matching artifact contains the emulator, experiment runner, guest binaries and JSON/CSV reports. The wider emulator retains its [support contract](docs/SUPPORT.md). Historical controls remain available for reproducibility.

## Evidence and limitations

Version 0.9.0 passed CI: [run 50240833203](https://github.com/kuzminsp/VELOX-EMU/actions/runs/50240833203). Across four matched worlds, reliability-weighted guidance reached comfort 17.98% versus 12.32% for no guidance and 11.25% for fixed guidance, but had more contact and higher mean thermal deficit. These are small descriptive experiments, not evidence of general superiority. The timing model is functional, not silicon-cycle-accurate. No consciousness, general intelligence, physical hardware qualification, or learned spatial map is claimed.

## Attribution and citation

See [CITATION.cff](CITATION.cff), [research record](docs/THERMOBOT-RESEARCH.md), [license](LICENSE), [MIT](LICENSE-MIT), [Apache-2.0](LICENSE-APACHE), and [third-party inputs](THIRD_PARTY_LICENSES.md). Original Renvo documentation is preserved [here](docs/RENVO-README.md).

Keywords: embedded AI, tiny reinforcement learning, TinyML, Q-learning, model-based reinforcement learning, sensorimotor learning, autonomous agents, CH32V003, QingKe, RV32E, RISC-V, MCU emulator, adaptive robotics, reproducible research.
