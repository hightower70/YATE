# YATE.Tests

Automated tests of `YATE.Core`, without a window.

```powershell
dotnet test YATE.Tests -c Release --filter "Category!=Slow"
```

The quick tests take a few seconds. Without the filter the Z80 exercisers run too (under a minute in Release, longer in Debug).

| File | Checks |
|---|---|
| `BootTests` | Every ROM boots to BASIC; a typed command runs |
| `RegressionTests` | Exact fingerprints of memory, picture, sound and time; two identical runs match |
| `SoundTests` | Tone frequency, silence at the prompt |
| `ProgramFileTests` | A BASIC program through a CAS file and back |
| `Z80ExerciserTests` | ZEXDOC and ZEXALL, 67 instruction groups each |
| `SteppingTests` | Known defects, skipped until phase 1 of `DEBUGGER_LLM_PLAN.md` |

If a fingerprint changes, find out why first. Update the value only when the change was intended.

## Test data

`TestData/zexdoc` and `zexall` are Frank D. Cringle's Z80 instruction exerciser (GPL-2.0-or-later), from the TVC version in `cas/excerciser`, assembled with `zmac`. Two changes restore the memory layout its checksums were made for; both are marked `YATE.Tests` in the source:

- the load address, so that the work area is at 0103h;
- the two bytes after the work area.

The TVC version on tape lacks these, so it reports errors in some groups even on a correct Z80.
