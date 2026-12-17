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
 ASSERT(SIZEOF(.observation) + SIZEOF(.association) + SIZEOF(.prediction) <= 1024, "insufficient stack reserve")
 /DISCARD/ : { *(.comment) *(.eh_frame*) }
}
