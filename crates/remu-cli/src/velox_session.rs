//! VELOX persistent local laboratory protocol (one JSON request/response per line).
//! No listener and no guest execution on the host.
use super::*;
use remu_signals::{SignalChange, SignalRegistry};
use remu_trace::TraceError;
use serde_json::{Value, json};
use std::collections::BTreeSet;
use std::io::{self, BufRead, Write as IoWrite};

#[derive(Debug, Args)]
pub(super) struct SessionArgs {
    /// CH32V003 BIN, Intel HEX or RISC-V ELF.
    #[arg(long)]
    image: PathBuf,
    /// Optional continuous trace across every run chunk in this session.
    #[arg(long)]
    vcd: Option<PathBuf>,
}

#[derive(Clone, Copy)]
struct GpioStats {
    level: Logic,
    at: u64,
    durations: [u64; 4],
    edges: u64,
    rise: Option<u64>,
    fall: Option<u64>,
    period: Option<u64>,
    pulse: Option<u64>,
}

impl GpioStats {
    fn new(level: Logic) -> Self {
        Self {
            level,
            at: 0,
            durations: [0; 4],
            edges: 0,
            rise: None,
            fall: None,
            period: None,
            pulse: None,
        }
    }

    fn index(level: Logic) -> usize {
        match level {
            Logic::Zero => 0,
            Logic::One => 1,
            Logic::Z => 2,
            Logic::X => 3,
        }
    }

    fn change(&mut self, at: u64, next: Logic) {
        if at < self.at || next == self.level {
            return;
        }
        let index = Self::index(self.level);
        self.durations[index] += at - self.at;
        match (self.level, next) {
            (Logic::Zero, Logic::One) => {
                self.edges += 1;
                if let (Some(rise), Some(fall)) = (self.rise, self.fall) {
                    if at > rise && fall >= rise && fall <= at {
                        self.period = Some(at - rise);
                        self.pulse = Some(fall - rise);
                    }
                }
                self.rise = Some(at);
                self.fall = None;
            }
            (Logic::One, Logic::Zero) => {
                self.edges += 1;
                self.fall = Some(at);
            }
            _ => {
                self.rise = None;
                self.fall = None;
                self.period = None;
                self.pulse = None;
            }
        }
        self.level = next;
        self.at = at;
    }

    fn snapshot(&self, now: u64) -> Value {
        let mut d = self.durations;
        d[Self::index(self.level)] += now.saturating_sub(self.at);
        json!({
            "low_ticks": d[0], "high_ticks": d[1], "z_ticks": d[2],
            "x_ticks": d[3], "edges": self.edges, "period_ticks": self.period,
            "pulse_ticks": self.pulse
        })
    }
}

struct LiveTrace {
    writer: Option<VcdWriter<File>>,
    started: bool,
    pads: std::collections::BTreeMap<remu_signals::SignalId, (String, GpioStats)>,
}

impl TraceSink for LiveTrace {
    fn begin(&mut self, registry: &SignalRegistry) -> Result<(), TraceError> {
        if !self.started {
            for descriptor in registry.descriptors() {
                let path = &descriptor.path;
                for physical in [1, 3, 5, 6, 7, 8] {
                    for &(port, bit, name) in package_pad(physical).expect("known package pin") {
                        let bank = format!("board.ch32v003.gpio{}.", port.to_ascii_lowercase());
                        if let Some(leaf) = path.strip_prefix(&bank) {
                            if leaf == format!("pin{bit}") && descriptor.width == 1 {
                                let level = registry
                                    .value(descriptor.id)
                                    .and_then(|v| v.bit(0))
                                    .unwrap_or(Logic::Z);
                                self.pads.insert(
                                    descriptor.id,
                                    (name.to_owned(), GpioStats::new(level)),
                                );
                            }
                        }
                    }
                }
            }
            if let Some(writer) = &mut self.writer {
                writer.begin(registry)?;
            }
            self.started = true;
        }
        Ok(())
    }
    fn change(&mut self, change: &SignalChange) -> Result<(), TraceError> {
        if let Some((_, stats)) = self.pads.get_mut(&change.signal) {
            if let Some(level) = change.value.bit(0) {
                stats.change(change.at.ticks(), level);
            }
        }
        if let Some(writer) = &mut self.writer {
            writer.change(change)?;
        }
        Ok(())
    }
    fn finish(&mut self) -> Result<(), TraceError> {
        if let Some(writer) = &mut self.writer {
            writer.finish()?;
        }
        Ok(())
    }
}

// WCH CH32V003DS0 V1.3, table 2-1, physical SOP8 pin numbers.
// Shared pads are driven together as inputs. The underlying chip model
// exposes separate digital pads, so their resolved states are reported separately.
fn package_pad(physical: u8) -> Option<&'static [(char, u8, &'static str)]> {
    match physical {
        1 => Some(&[('A', 1, "PA1"), ('D', 6, "PD6")]),
        3 => Some(&[('A', 2, "PA2")]),
        5 => Some(&[('C', 1, "PC1")]),
        6 => Some(&[('C', 2, "PC2")]),
        7 => Some(&[('C', 4, "PC4")]),
        8 => Some(&[('D', 1, "PD1"), ('D', 4, "PD4"), ('D', 5, "PD5")]),
        _ => None,
    }
}

struct Session {
    machine: RiscVMachine,
    trace: LiveTrace,
    breakpoints: BTreeSet<u64>,
    reason: String,
    instructions: u64,
    ticks: u64,
    exit: Option<u32>,
    uart: Vec<u8>,
}

impl Session {
    fn state(&self) -> Value {
        let mut pins = serde_json::Map::new();
        for physical in [1, 3, 5, 6, 7, 8] {
            for &(port, bit, name) in package_pad(physical).expect("known package pin") {
                let level = self
                    .machine
                    .velox_gpio_level(port, bit)
                    .map_or_else(|_| "?".to_owned(), |value| value.to_string());
                pins.insert(name.to_owned(), json!(level));
            }
        }
        let mut uart_tail = self.uart.as_slice();
        if uart_tail.len() > 4096 {
            uart_tail = &uart_tail[uart_tail.len() - 4096..];
        }
        json!({
            "protocol": 1, "target": "ch32v003", "cpu": self.machine.debug_snapshot(),
            "reason": self.reason, "instructions": self.instructions, "ticks": self.ticks,
            "gpio_stats": self.trace.pads.values().map(|(name, stats)| (name.clone(), stats.snapshot(self.ticks))).collect::<serde_json::Map<String, Value>>(),
            "exit_code": self.exit, "pins": pins, "uart_hex": hex::encode(uart_tail),
            "uart_total": self.uart.len(), "breakpoints": self.breakpoints
        })
    }

    fn one_run(&mut self, count: u64) -> Result<(), Box<dyn Error>> {
        let result = self.machine.run(
            RunLimits {
                instructions: Some(count),
                deadline: None,
            },
            Some(&mut self.trace),
        )?;
        self.instructions = self.instructions.saturating_add(result.stats.instructions);
        self.ticks = result.stats.time.ticks();
        self.reason = format!("{:?}", result.reason);
        self.exit = result.exit_code;
        self.uart = result.uart;
        Ok(())
    }

    fn execute(&mut self, count: u64, step: bool) -> Result<(), Box<dyn Error>> {
        if count == 0 || count > 100_000 {
            return Err("count must be 1..100000".into());
        }
        if self.exit.is_some() || self.reason.starts_with("Fault") || self.reason == "Halted" {
            return Err("terminal session; reload firmware to reset".into());
        }
        let pc = self.machine.debug_snapshot().pc;
        // Resume past a breakpoint by temporarily removing just the current one.
        // Reinstall even if the machine returns an error.
        if self.breakpoints.contains(&pc) && (step || self.reason == "Breakpoint") {
            self.machine.remove_breakpoint(pc);
            let result = self.one_run(1);
            self.machine.add_breakpoint(pc);
            result?;
            if count > 1 && self.reason == "InstructionLimit" {
                self.one_run(count - 1)?;
            }
        } else {
            self.one_run(count)?;
        }
        Ok(())
    }

    fn flush_external_changes(&mut self) -> Result<(), TraceError> {
        for change in self.machine.signal_hub().drain_changes() {
            self.trace.change(&change)?;
        }
        self.trace.finish()?;
        Ok(())
    }

    fn request(&mut self, input: &Value) -> Result<Value, Box<dyn Error>> {
        let op = input["op"].as_str().ok_or("missing op")?;
        let mut payload = Value::Null;
        match op {
            "state" | "quit" => {}
            "step" => self.execute(1, true)?,
            "run" => self.execute(number(input, "count")?, false)?,
            "read" => {
                let address = number(input, "address")?;
                let length = number(input, "length")?;
                if length == 0 || length > 16_384 || !memory_range(address, length, false) {
                    return Err("read must lie within mapped Flash or SRAM".into());
                }
                payload = json!(hex::encode(
                    self.machine.debug_read_memory(address, length as usize)?
                ));
            }
            "write" => {
                let address = number(input, "address")?;
                let contents = hex::decode(input["hex"].as_str().ok_or("missing hex")?)?;
                if contents.is_empty() || !memory_range(address, contents.len() as u64, true) {
                    return Err("debug writes are restricted to SRAM".into());
                }
                self.machine.debug_write_memory(address, &contents)?;
            }
            "words" => {
                let addresses = input["addresses"].as_array().ok_or("missing addresses")?;
                if addresses.len() > 64 {
                    return Err("too many peripheral words".into());
                }
                let mut values = Vec::new();
                for address in addresses {
                    let address = address.as_u64().ok_or("invalid address")?;
                    if !(0x4000_0000..0x4003_0000).contains(&address) || address & 3 != 0 {
                        return Err("only aligned peripheral words are available".into());
                    }
                    values.push(match self.machine.velox_read_word(address) {
                        Ok(value) => json!({"address":address,"value":value}),
                        Err(error) => json!({"address":address,"error":error}),
                    });
                }
                payload = json!(values);
            }
            "break" => {
                let address = number(input, "address")?;
                if address & 1 != 0 || !memory_range(address, 2, false) {
                    return Err("breakpoint must be halfword-aligned in mapped memory".into());
                }
                if input["enabled"].as_bool().ok_or("missing enabled")? {
                    self.breakpoints.insert(address);
                    self.machine.add_breakpoint(address);
                } else {
                    self.breakpoints.remove(&address);
                    self.machine.remove_breakpoint(address);
                }
            }
            "pin" => {
                let physical = u8::try_from(number(input, "pin")?)?;
                let logic = match input["value"].as_str() {
                    Some("0") => Logic::Zero,
                    Some("1") => Logic::One,
                    Some("z") => Logic::Z,
                    Some("x") => Logic::X,
                    _ => return Err("value must be 0,1,z,x".into()),
                };
                for &(port, bit, _) in package_pad(physical).ok_or("not an IO pin")? {
                    self.machine.velox_drive_gpio(port, bit, logic)?;
                }
                self.flush_external_changes()?;
            }
            "adc" => {
                let channel = u8::try_from(number(input, "channel")?)?;
                let value = u16::try_from(number(input, "value")?)?;
                if channel > 7 || value > 1023 {
                    return Err("ADC channel 0..7, sample 0..1023".into());
                }
                self.machine.set_wch_adc_sample(channel, value)?;
            }
            _ => return Err(format!("unsupported operation {op}").into()),
        }
        Ok(json!({"ok":true,"state":self.state(),"data":payload}))
    }
}

fn number(input: &Value, key: &str) -> Result<u64, Box<dyn Error>> {
    input[key]
        .as_u64()
        .ok_or_else(|| format!("missing or invalid {key}").into())
}

fn memory_range(address: u64, length: u64, write: bool) -> bool {
    let Some(end) = address.checked_add(length) else {
        return false;
    };
    (address >= 0x2000_0000 && end <= 0x2000_0800)
        || (!write
            && ((address < 0x4000 && end <= 0x4000)
                || (address >= 0x0800_0000 && end <= 0x0800_4000)))
}

pub(super) fn serve(args: &SessionArgs) -> Result<(), Box<dyn Error>> {
    let bytes = fs::read(&args.image)?;
    let ext = args
        .image
        .extension()
        .and_then(|value| value.to_str())
        .unwrap_or("")
        .to_ascii_lowercase();
    let image = match ext.as_str() {
        "elf" => FirmwareImage::parse(&bytes)?,
        "bin" => native_firmware::byte_addressed_image(
            TargetId::Ch32v003,
            FirmwareFormatArg::RawBin,
            &bytes,
        )?,
        "hex" => native_firmware::byte_addressed_image(
            TargetId::Ch32v003,
            FirmwareFormatArg::IntelHex,
            &bytes,
        )?,
        _ => return Err("expected .bin, .hex or .elf".into()),
    };
    let mut machine = RiscVMachine::new(TargetId::Ch32v003)?;
    machine.load_firmware(&image)?;
    // WCH startup code may copy initialized data from its ELF physical load
    // address in Flash to the segment virtual address in SRAM.
    if ext == "elf" {
        for segment in &image.segments {
            if let Some(load_address) = segment.load_address {
                let size = segment.initialized_size;
                if size > 0
                    && size <= segment.data.len()
                    && memory_range(load_address, size as u64, false)
                    && load_address < 0x2000_0000
                {
                    machine.load_bytes(load_address, &segment.data[..size])?;
                }
            }
        }
    }
    let mut trace = LiveTrace {
        writer: args
            .vcd
            .as_ref()
            .map(File::create)
            .transpose()?
            .map(|file| VcdWriter::new(file, Timescale::Nanosecond)),
        started: false,
        pads: std::collections::BTreeMap::new(),
    };
    let hub = machine.signal_hub();
    hub.with_registry(|registry| trace.begin(registry))?;
    if trace.pads.len() != 9 {
        return Err("CH32V003 GPIO trace registration incomplete".into());
    }
    let _ = hub.drain_changes();
    trace.finish()?;
    let mut session = Session {
        machine,
        trace,
        breakpoints: BTreeSet::new(),
        reason: "Ready".into(),
        instructions: 0,
        ticks: 0,
        exit: None,
        uart: Vec::new(),
    };
    let mut out = io::stdout().lock();
    writeln!(out, "{}", json!({"ok":true,"state":session.state()}))?;
    out.flush()?;
    for (index, line) in io::stdin().lock().lines().enumerate() {
        let line = line?;
        let parsed = parse_request_line(&line, index == 0);
        let quit = parsed.as_ref().is_ok_and(|value| value["op"] == "quit");
        let response = match parsed {
            Ok(value) => session.request(&value).unwrap_or_else(
                |error| json!({"ok":false,"error":error.to_string(),"state":session.state()}),
            ),
            Err(error) => {
                let prefix = line.as_bytes().iter().take(8).copied().collect::<Vec<_>>();
                json!({"ok":false,"error":format!("{error}; request prefix bytes={prefix:02x?}")})
            }
        };
        writeln!(out, "{response}")?;
        out.flush()?;
        if quit {
            break;
        }
    }
    Ok(())
}

// .NET Framework may emit a UTF-8 preamble when opening a redirected stdin.
// Accept one optional BOM at the start of the stream, not in later requests.
fn parse_request_line(line: &str, first: bool) -> serde_json::Result<Value> {
    let payload = if first {
        line.strip_prefix('\u{feff}').unwrap_or(line)
    } else {
        line
    };
    serde_json::from_str(payload)
}

#[cfg(test)]
mod gpio_stats_tests {
    use super::*;

    #[test]
    fn accepts_only_initial_utf8_bom() {
        let request = r#"{"op":"adc","channel":0,"value":384}"#;
        let with_bom = format!("\u{feff}{request}");
        assert_eq!(parse_request_line(&with_bom, true).unwrap()["op"], "adc");
        assert_eq!(parse_request_line(request, false).unwrap()["channel"], 0);
        assert!(parse_request_line(&with_bom, false).is_err());
        assert!(parse_request_line("not json", true).is_err());
    }

    #[test]
    fn measures_complete_period_and_unknown_time() {
        let mut s = GpioStats::new(Logic::Z);
        s.change(2, Logic::Zero);
        s.change(10, Logic::One);
        s.change(15, Logic::Zero);
        s.change(30, Logic::One);
        let v = s.snapshot(35);
        assert_eq!(v["period_ticks"], 20);
        assert_eq!(v["pulse_ticks"], 5);
        assert_eq!(v["high_ticks"], 10);
        assert_eq!(v["low_ticks"], 23);
        assert_eq!(v["z_ticks"], 2);
        assert_eq!(v["edges"], 3);
    }
}
