ENTRY(_start)
MEMORY {
 FLASH (rx) : ORIGIN = 0x00000000, LENGTH = 16K
 RAM (rw) : ORIGIN = 0x20000000, LENGTH = 2K
}
SECTIONS {
 .text : { KEEP(*(.text.start)) *(.text*) *(.rodata*) } > FLASH
 .observation (NOLOAD) : { KEEP(*(.observation)) } > RAM
 .association (NOLOAD) : { KEEP(*(.association)) } > RAM
 .prediction (NOLOAD) : { KEEP(*(.prediction)) } > RAM
 .policy (NOLOAD) : { KEEP(*(.policy)) } > RAM
 .context (NOLOAD) : { KEEP(*(.context)) } > RAM
 .td (NOLOAD) : { KEEP(*(.td)) } > RAM
 .avoid_policy (NOLOAD) : { KEEP(*(.avoid_policy)) } > RAM
 .avoid_memory (NOLOAD) : { KEEP(*(.avoid_memory)) } > RAM
 .experience_report (NOLOAD) : { KEEP(*(.experience_report)) } > RAM
 .surprise (NOLOAD) : { KEEP(*(.surprise)) } > RAM
 .trace_memory (NOLOAD) : { KEEP(*(.trace_memory)) } > RAM
 .body_memory (NOLOAD) : { KEEP(*(.body_memory)) } > RAM
 .trust_memory (NOLOAD) : { KEEP(*(.trust_memory)) } > RAM
 .plan_memory (NOLOAD) : { KEEP(*(.plan_memory)) } > RAM
 .data : { *(.data*) *(.sdata*) } > RAM AT> FLASH
 .bss (NOLOAD) : { *(.bss*) *(.sbss*) *(COMMON) } > RAM
 __stack_top = ORIGIN(RAM) + LENGTH(RAM);
 ASSERT(SIZEOF(.data) == 0, "startup does not copy data")
 ASSERT(SIZEOF(.bss) == 0, "startup does not clear bss")
 ASSERT(SIZEOF(.observation) == 40, "observer layout changed")
 ASSERT(ADDR(.observation) == ORIGIN(RAM), "observer address changed")
 ASSERT(SIZEOF(.association) == 0 || SIZEOF(.association) == 268, "association layout changed")
 ASSERT(ADDR(.association) == ORIGIN(RAM) + 40, "association address changed")
 ASSERT(SIZEOF(.prediction) == 0 || SIZEOF(.prediction) == 92, "prediction layout changed")
 ASSERT(SIZEOF(.prediction) == 0 || ADDR(.prediction) == ORIGIN(RAM) + 308, "prediction address changed")
 ASSERT(SIZEOF(.policy) == 0 || SIZEOF(.policy) == 68, "policy layout changed")
 ASSERT(SIZEOF(.policy) == 0 || ADDR(.policy) == ORIGIN(RAM) + 400, "policy address changed")
 ASSERT(SIZEOF(.context) == 0 || SIZEOF(.context) == 416, "context layout changed")
 ASSERT(SIZEOF(.context) == 0 || ADDR(.context) == ORIGIN(RAM) + 468, "context address changed")
 ASSERT(SIZEOF(.td) == 0 || SIZEOF(.td) == 464, "TD layout changed")
 ASSERT(SIZEOF(.td) == 0 || ADDR(.td) == ORIGIN(RAM) + 468, "TD address changed")
 ASSERT(SIZEOF(.avoid_policy) == 0 || SIZEOF(.avoid_policy) == 68, "avoid policy layout changed")
 ASSERT(SIZEOF(.avoid_policy) == 0 || ADDR(.avoid_policy) == ORIGIN(RAM) + 40, "avoid policy address changed")
 ASSERT(SIZEOF(.avoid_memory) == 0 || SIZEOF(.avoid_memory) == 656, "avoid memory layout changed")
 ASSERT(SIZEOF(.avoid_memory) == 0 || ADDR(.avoid_memory) == ORIGIN(RAM) + 108, "avoid memory address changed")
 ASSERT(SIZEOF(.experience_report) == 0 || SIZEOF(.experience_report) == 28, "experience report layout changed")
 ASSERT(SIZEOF(.experience_report) == 0 || ADDR(.experience_report) == ORIGIN(RAM) + 764, "experience report address changed")
 ASSERT(SIZEOF(.experience_report) == 0 || SIZEOF(.text) <= 0x3c00, "experience flash overlap")
 ASSERT(SIZEOF(.surprise) == 0 || SIZEOF(.surprise) == 92, "surprise layout changed")
 ASSERT(SIZEOF(.surprise) == 0 || ADDR(.surprise) == ORIGIN(RAM) + 792, "surprise address changed")
 ASSERT(SIZEOF(.trace_memory) == 0 || SIZEOF(.trace_memory) == 36, "trace layout changed")
 ASSERT(SIZEOF(.trace_memory) == 0 || ADDR(.trace_memory) == ORIGIN(RAM) + 884, "trace address changed")
 ASSERT(SIZEOF(.body_memory) == 0 || SIZEOF(.body_memory) == 100, "body layout changed")
 ASSERT(SIZEOF(.body_memory) == 0 || ADDR(.body_memory) == ORIGIN(RAM) + 884, "body address changed")
 ASSERT(SIZEOF(.trust_memory) == 0 || SIZEOF(.trust_memory) == 32, "trust layout changed")
 ASSERT(SIZEOF(.trust_memory) == 0 || ADDR(.trust_memory) == ORIGIN(RAM) + 984, "trust address changed")
 ASSERT(SIZEOF(.plan_memory) == 0 || SIZEOF(.plan_memory) == 8, "plan layout changed")
 ASSERT(SIZEOF(.plan_memory) == 0 || ADDR(.plan_memory) == ORIGIN(RAM) + 1016, "plan address changed")
 ASSERT(SIZEOF(.observation) + SIZEOF(.association) + SIZEOF(.prediction) + SIZEOF(.policy) + SIZEOF(.context) + SIZEOF(.td) + SIZEOF(.avoid_policy) + SIZEOF(.avoid_memory) + SIZEOF(.experience_report) + SIZEOF(.surprise) + SIZEOF(.trace_memory) + SIZEOF(.body_memory) + SIZEOF(.trust_memory) + SIZEOF(.plan_memory) <= 1024, "insufficient stack reserve")
 /DISCARD/ : { *(.comment) *(.eh_frame*) }
}
