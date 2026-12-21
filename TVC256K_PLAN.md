# TVC256k++ card — implementation plan

Emulation plan for the **TVC256k++** expansion card (author: Vass Sándor, doc dated
2026.06.06) in the Avalonia/YATE.Core model. The on-card RP2350B MCU firmware is **not**
CPU-emulated; it is **functionally re-implemented in C#**, exactly like the NanoSD
`ArduinoCPU` co-processor. See [[nanosd-avalonia-port]] for the pattern this follows.

**Status 2026-12-21:** the card follows the author's firmware v0.25 (github.com/dikdom/TVC256kplusplus,
commit `3f3c82ba1`), and the embedded ROM is from the same version. Where this plan differs from it, the
firmware is right. Not emulated: folders in a mounted `.dsk` image, the content of the RAM drive as seen
through the slow RAM, and its size limit.

---

## 1. Architecture & how it maps onto YATE.Core

The card is a **slot card** *and* a **memory expansion** at the same time. A single
`IPortableTvcExpansion` (new project `YATE.Expansion.TVC256k`, `Kind = Card`) wires up all
of it in `Install()`:

| Card facility | Manual detail | Core integration point |
|---|---|---|
| IO register ports | 16 ports at BASE `$10/$20/$30/$40` for slot 0–3 | `core.CardSlots.InsertCard(slot, card)` registers 16 ports per slot at `(slot+1)*16` — **exact match**. Card decodes low nibble. |
| Card ID | returned so the ROM can locate the slot | `IPortableTvcCard.GetId()` (read via port `$5a`) |
| IO ROM (12 KB = 2×6 KB banks) | `MOPS` header + `06 "256k++"` signature at `$C004`; two 6 KB ROM banks at `$C000–$D7FF` switched by reg `$B7`; IO RAM `$D800–$DFFF`; MSC_CMD params at `$D900`/`$DA00` | `card.MemoryRead/MemoryWrite(pageAddress)` over the card window (`$C000–$DFFF`, `0..$1FFF`): `<0x1800` = banked ROM (`rom[bank*0x1800+addr]`), `0x1800..0x1FFF` = IO RAM. **Embedded** from `temp/TVC256k/Z80/tvc-256k++.bin`. |
| U2/U3 fast + slow RAM | 256 KB fast (16×16 KB) + 8 MB PSRAM (512×16 KB) paged into `$8000-$BFFF` / `$C000-$FFFF` | `core.Memory.SetU2UserMemoryHandler(r,w)` / `SetU3UserMemoryHandler(r,w)` — same hook `Hbm32kMemoryExpansion` uses. |
| vSID audio | SID-like chip at reg `$E0` | `core.Sound.ExpansionAudio.OpenChannel/AdvanceChannel/CloseChannel` + `RenderAudio(int[] buf,start,end)` — same as `Saa1099Expansion`. |
| Graphics overlay + sprites | 256×240 layer drawn **over** the TVC image; sprite collision IRQ | **No hook exists yet** — needs new Core video-overlay + interrupt entry points (see Step 5). This is the only part needing Core changes beyond the file provider. |

### Authoritative reference (in repo)
`temp/TVC256k/` holds the real card sources: **`tvc-routines.c`** is the card-side (MCU)
functional implementation of the register/function behaviour — the primary reference for
porting M2–M5 to C#; **`Z80/*.asm`** + `tvc-256k++.lst` are the TVC-side IO ROM; and
**`Z80/tvc-256k++.bin`** is the 12 KB ROM image now embedded in the plugin. The ASM confirmed
extra facts beyond the manual: reg `$B7` (ROM bank select), MSC_CMD codes extend to
`MOUNTDSK $12`/`UNMOUNTDSK $13`, and the `$C00B` init vector + 16-entry function jump table.

### The register engine (build once, shared by all steps)
The card exposes **256 registers**. Ports relative to BASE:
- `+0` select register address · `+1` read/write selected register · `+2` post-access
  address auto-increment (default 1).
- `+4/+5/+6` a **second, independent** (select,increment) context (for use from ISRs).
- `+3`, `+7..+15` unused.

Implement one `Tvc256kRegisterFile` with two `(selected, increment)` contexts and a
read/write dispatch table. Register semantics fall into: read-only, write-takes-effect-
immediately, and write-takes-effect-delayed (readback differs until "done"). Because we
execute functions **synchronously**, we can treat "delayed" as immediate and make
`REG_FUNCTION_EXECUTE` (`$C0`) read back `$FF` (done) right after execution.

### TVC-side ROM software
The real card ships an 8 KB Z80 **IO ROM** that redefines the CAS routines and adds
system calls. The emulator must serve this ROM from the card window. **We need that ROM
binary** (see Open Questions #1) — LOAD/SAVE/EXT and the RST $30 system calls are that
ROM calling back into our C# card via registers.

### New project skeleton (foundation, before Step 1)
Mirror `YATE.Expansion.NanoSD`:
- `YATE.Expansion.TVC256k.csproj` (refs `YATE.AvaloniaExpansion` + `YATE.Core`; embeds the IO ROM).
- `Tvc256kExpansion` (`IPortableTvcExpansion`) — installs card into slot + sets U2/U3 handlers.
- `Tvc256kCard` (`IPortableTvcCard, IDisposable`) — ports→register file, card-window ROM/IO-RAM.
- `Tvc256kRegisterFile`, `Tvc256kCoProcessor` (the functional "firmware").
- Plugin (`Kind = Card`), setup page + view model + info pages, `SlotIndex` setting.
- Host csproj `ProjectReference` + `CopyAvaloniaExpansionPlugins` (ships `TVC256k.expansion.dll`) + add to `YATE.sln`.

---

## 2. Step-by-step implementation (in the requested order)

Each step is independently testable and leaves the card usable.

### Step 1 — Memory expansion (256 KB fast + 8 MB PSRAM)
**Registers:** `REG_MEMORY_P2=$B0`, `P3=$B1`, `MAP_8M_P2_LOW/HIGH=$B2/$B3`,
`MAP_8M_P3_LOW/HIGH=$B4/$B5`, `PSRAM_SIZE_IN_MB=$B6` (ro, =8),
`REG_MEMORY_ROM_PAGE=$B7` (card ROM bank select, owned by the card not the RAM subsystem).

**Behavior:**
- Fast RAM = `byte[256 KB]` (16 pages). `P2/P3` (0..`$0F`) select a 16 KB page shown at
  U2/U3. Value `$FF` = expansion off → TVC sees its own RAM (set the U2/U3 handler to
  `null`). Defaults `P2=4`, `P3=5` (so 32 KB machines look like 64 KB at power-on).
- PSRAM = `byte[8 MB]` (512 pages). Writing `MAP_8M_*_LOW/HIGH` selects a slow page;
  after mapping, `P2`/`P3` read back `$10`/`$11`. Model the "copy slow↔fast staging page"
  as instant but expose the correct readback values (`$10`/`$11`, HIGH byte self-clearing).
- U2/U3 handlers index the currently-mapped page.

**Core:** `SetU2UserMemoryHandler` / `SetU3UserMemoryHandler`.
**Note:** the first 64 KB of fast RAM is the graphics data area consumed by Step 5.
**Deliverable:** card works as a 256 KB + 8 MB RAM expansion.

### Step 2 — File system (drives + file operations)
**Drive select:** `REG_DRIVE_SELECT=$C5` → 0 USB (rw), 1 PSRAM cache (ro), 2 Flash (ro).

**Host mapping (reuse the file provider we already extended for NanoSD/SDCart):**
- **USB drive** → a host folder (read/write) via `IExpansionFileSystem`
  (`EnumerateEntries`, `CreateDirectory`, `DeleteFile/Directory`, `WatchDirectory`,
  `ShortFilenameHelper.ToUniqueShortName` — all already in place).
- **Flash drive** → a read-only host folder (simplest) *or* a parsed littlefs image
  (Open Question #2).
- **PSRAM drive** → in-memory snapshot of a folder (`copy_dir_to_psram`, `Copy_dir_to_psram $0F`).

**Two command surfaces to implement (card side):**
1. `REG_FUNCTION_EXECUTE` file ops **`$81..$91`**: open/close/read/write file,
   open/close/read dir, `read_file_dest`/`write_file_source` (block IO straight into
   fast/slow RAM), seek, getcwd, chdir, mkdir, delete, rename, getstat, sync. Parameters
   live in mapped U2/U3 RAM, pointed to by `REG_FUNCTION_PARAM_START=$C1`. Up to 4 open
   files, 4-byte handles (handle returned at the head of the output param block).
2. `REG_USB_MSC_CMD=$D6` command set **`$01..$11`** (`MSC_FOPENFILE..MSC_FSYNC`) — same
   operations, but params/results in the IO-ROM's IO RAM at TVC `$D900`/`$DA00`
   (card `$1900`/`$1A00`). This is what the IO ROM uses to implement the RST $30 CAS
   routines that make BASIC `LOAD`/`SAVE` work.

**CAS handling:** skip 128-byte header on read / prepend on create. Consolidate the CAS
helpers written for the SDCart port into `YATE.Core/Emulation/Files` (candidate cleanup).
**Filename matching:** trailing `*`, extension-optional `.cas`, `@` overwrite on SAVE.
**Deliverable:** LOAD/SAVE + EXT CLI file/dir operations across the three drives.

### Step 3 — Mouse (USB mouse)
**Registers:** `REG_USB_INIT=$D0` (ro: 0 none / 1 mouse / 2 pendrive),
`REG_USB_MOUSE_BUTTONS=$D1` (1 L / 2 M / 4 R), `DX=$D2`, `DY=$D3` (deltas since last read,
zeroed on read), `DW=$D4` (n/i), `SPEED=$D5` (persisted).

**Work:** add a host mouse bridge in `YATE.AvaloniaHost/MainWindow` (it already routes the
keyboard) — capture pointer move/buttons over the emulator surface and forward to the
installed TVC256k++ expansion. `SPEED` is settings-persisted (in-memory + settings save,
same constraint as NanoSD's `MenuStatus`). `USB_INIT` reflects configured
mouse/pendrive presence.
**Deliverable:** USB-mouse-driven programs (e.g. Lemmings) work.

### Step 4 — vSID sound
**Registers:** `REG_SID_BASE=$E0` — the full SID register set (all r/w on vSID). 3 voices,
ADSR, 4 waveforms (tri/saw/pulse/noise), ring mod, sync, test bit; **no filter** (per doc).
Clock 985337 Hz, sampled at host `core.Sound.SampleRate`.

**Work:** implement a compact SID core (reuse a known 6581/8580 algorithm; "limited"
fidelity is explicitly acceptable). Follow `Saa1099Expansion`: `OpenChannel(RenderAudio)`,
`AdvanceChannel` on register writes, `RenderAudio(int[] buf,start,end)` fills stereo.
**Deliverable:** SID music/SFX playback.

### Step 5 — Sprites + graphics overlay (hardest; needs new Core hooks)
**Registers (summary):**
- Sprites: `X=$00..`, `Y=$20..`, `COLOR=$40..`, `PHASE=$50..`, `FOREGROUND=$60..`,
  `ENABLE=$70..` (per-sprite) and packed `ENABLE/FOREGROUND/COLORMODE_LOW/HIGH=$90..$95`;
  collision `SP/BG_COLLISION_LOW/HIGH=$96..$99` (ro, read clears + ACKs IRQ);
  IRQ masks `$9A..$9D`; `SPRITE_BASE_ADDR=$9E`.
- Screen: `VIDEOMODE=$A0` (0 none/1 2c-text/2 16c-text/3 bitmap), `SCREEN/COLOR/FONT/
  BITMAP_BASE_ADDR=$A1..$A4`, `SCROLL_X/Y=$A5/$A6` (+ extended-border bit 7),
  `BORDER_COLOR=$A7`, `SCREEN_Y=$A8` (ro raster), `MAXY=$A9`.
- All graphics data comes from the **first 64 KB of fast RAM** (built in Step 1).
- Transparency = colour `8` (`0b1000`). Sprite 24×21; 2c = 3×21 bytes/phase (64-byte
  stride), 16c = 12×21 bytes/phase (256-byte stride). IRGB nibbles.

**New Core/host work required:**
1. **Overlay renderer (in the card):** once per frame, build a 256×240 ARGB layer with
   alpha (colour 8 transparent) from register state + fast RAM — text/bitmap background,
   then sprites with the documented priority (background sprites → screen graphics →
   foreground sprites; higher sprite index on top), plus scroll and extended border.
2. **Composite hook (new):** add an overlay callback to `PortableTvcVideo` so the card's
   layer is blended onto `_framePixels` at end of frame, aligned/scaled to the TVC visible
   region (recommended over host-side blending, so it reuses the base render geometry).
3. **Sprite-collision IRQ (new):** `PortableTvcInterrupt` currently only has the
   cursor/sound interrupt — add a generic expansion-IRQ request path, raised at bottom
   border after the overlay raster, ACK'd by reading the collision registers (`$96`/`$98`).
4. **Timing model:** functional/per-frame (compute sprites + collisions once per frame);
   the raster-exact "set attributes N-1 lines early" effects and `SCREEN_Y` live raster are
   **not** reproduced (documented approximation). `MAXY` follows CRTC height.

**Sub-milestones:** 2c text → 16c text → bitmap → sprites (enable/phase/color/pos/
priority) → collisions + IRQ → scroll + extended border.
**Deliverable:** on-screen sprites + overlay graphics with collision interrupts.

---

## 3. General functions library (`REG_FUNCTION_EXECUTE $C0`, codes `$00..$14`)
Independent of the steps above; implement incrementally where each step needs them:
- Graphics/text helpers (`$00..$0A`): clear text/bitmap screen, print char/hex/string,
  get/set text colour, get/set XY. (Support Step 5.)
- Memory movers (`$0B..$14`): `memory_move_short/full`, `from_slow`/`to_slow`,
  `copy_dir_to_psram`, `replace_pixel_color`, `memory_move_chunks[_from_block]`,
  `mirror_sprite_phase`, `zx7Decompress`. (Support Steps 1/2/5.)
Each takes params from the `PARAM_START`-mapped RAM and returns via `REG_FUNCTION_RESULT
=$C2` (bit 7 = error). `FW_VERSION_MAJOR/MINOR=$C3/$C4` are read-only.

---

## 4. Open questions / dependencies (please confirm)
1. ~~**IO ROM binary.**~~ **RESOLVED** — `temp/TVC256k/Z80/tvc-256k++.bin` (12 KB, 2×6 KB
   banks) is embedded and served with `$B7` bank switching.
2. **Flash drive representation.** Read-only host folder (simplest) vs. actually parsing a
   15 MB **littlefs** image. Folder is enough to start; littlefs later if needed.
3. **Video overlay integration (Step 5).** Approve adding an overlay-composite callback in
   `PortableTvcVideo` (vs. host-side blend). This is the one Core change beyond the file
   provider.
4. **Interrupt extension (Step 5).** OK to add a generic expansion-IRQ request path to
   `PortableTvcInterrupt` for sprite collisions?
5. **Runtime settings write-back.** Mouse `SPEED` / menu params: accept in-memory-only
   (like NanoSD) or add a settings write-back channel from a running expansion?
6. **Graphics timing fidelity.** Confirm functional/per-frame overlay is acceptable
   (raster-exact mid-frame effects and `SCREEN_Y` live raster won't be reproduced).

---

## 5. Milestones
| # | Milestone | Deliverable | Needs |
|---|---|---|---|
| M0 | Foundation | project, register engine, IO-ROM window, settings, slot install | **DONE** (12 KB ROM embedded, `$B7` bank switching) |
| M1 | Memory expansion (Step 1) | 256 KB + 8 MB RAM expansion | **DONE** |
| M2 | File system (Step 2) | LOAD/SAVE + EXT file ops on USB/flash/PSRAM | **Core DONE** ($D6 MSC path, USB rw + Flash ro folders); PSRAM/DSK drives + $C0 function path pending |
| M3 | Mouse (Step 3) | USB mouse in programs | host mouse bridge |
| M4 | vSID (Step 4) | SID music/SFX | — |
| M5 | Graphics + sprites (Step 5) | overlay screen + sprites + collision IRQ | Q3, Q4, Q6 |

Card is usable and shippable after **each** milestone.
