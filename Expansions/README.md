# Legacy Expansion Sources

This folder contains the original WPF/.NET Framework expansion projects.

They are kept as reference material for the Avalonia migration, but they are no
longer part of the active `YATE.sln` build. New or ported expansion work should
go into top-level `YATE.Expansion.*` projects and should use:

- `YATE.Core` for portable emulator/runtime contracts
- `YATE.AvaloniaExpansion` for Avalonia setup/plugin contracts
- the host file-system wrapper exposed through `IExpansionHostServices`

Current Avalonia expansion projects:

- `YATE.Expansion.HBE`
- `YATE.Expansion.HBF`
- `YATE.Expansion.HBM`
- `YATE.Expansion.HBU`
- `YATE.Expansion.KiloCart`
- `YATE.Expansion.MegaCart`
- `YATE.Expansion.MultiCart`
- `YATE.Expansion.Mux8`
- `YATE.Expansion.SAA1099`
- `YATE.Expansion.SoundQuartet`

Legacy expansions still not ported:

- `GameCard`
- `HBS`
- `NanoSD`
- `SDCart`
- `SoundMagic`
