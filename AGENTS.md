# DellGpuPowerFix: notes for coding agents

DellGpuPowerFix (formerly **GpuPowerGuard**, renamed in v2.2.0) fixes the "Dell 30W bug":
an NVIDIA laptop GPU whose power limit gets stuck at 20–30 W. It is a manual tool: the user runs it
when the GPU is stuck. There is **no background watcher and no autostart** (removed in v2.2.0 at the
owner's request; do not bring them back without asking).

User-facing docs: `README.md`, one file: English first, then `# 🇷🇺 Русский`. The language switch is
an in-page anchor link under each title (`[🇷🇺 Русский](#-русский)` /
`[🇬🇧 English](#dellgpupowerfix-dell-30w-bug-fix)`), the same layout as the owner's other repos.
Keep both halves in sync. The README is written for search: keep the keywords
(Dell 30W bug, GPU stuck at 30W, 25W, SW Power Cap, SW Thermal Slowdown, NVPCF, Intel DTT).
Heading anchors with ⚠️ keep the invisible U+FE0F, and renaming the H1 changes the English anchor,
so test the links on GitHub after renaming a heading.
This file has verified facts and the pitfalls already hit. Read it before changing anything.

## Reference machine (2026-12-14)

- Dell Precision 7770, NVIDIA RTX A3000 12GB Laptop GPU (`PCI\VEN_10DE&DEV_24B9&SUBSYS_0B2B1028`), Optimus on.
- NVIDIA driver 621.40, Windows 11 x64. The UI language there is Russian.
- Limits: default 115 W, max 130 W, min 1 W.
- NVPCF (Dynamic Boost): "NVIDIA Platform Controllers and Framework", `ACPI\NVDA0820\NPCF`.
- Intel DTT: services `ipfsvc` (Innovation Platform Framework) and `dptftcs` (DTT Telemetry);
  device "Intel Dynamic Tuning Technology Device Extension Component". No `esifsvc`.
  There is also "ISS Dynamic Bus Enumerator" (Intel Integrated Sensor Solution).
- Dell BIOS (WMI `root\dcim\sysman\biosattributes`, admin only): `ThermalManagement=UltraPerformance`,
  `GraphicSpecMode=Disabled`, `TurboMode=Enabled`. No Dell Power Manager / Optimizer installed.

## Symptom

`enforced.power.limit` gets stuck at **20–30 W** (default 115). `nvidia-smi -q` shows both
`SW Power Cap` and `SW Thermal Slowdown` active at only ~68 °C (target 87 °C), so the
ceiling comes from the platform (NVPCF / Intel DTT / Dell EC), not from GPU heat.

## What was tried (2026-12-14)

| Action | Result |
|---|---|
| Restart NVPCF (disable/enable) | did not help |
| Restart `ipfsvc`, `dptftcs`, then NVPCF again | did not help |
| Restart the NVIDIA display adapter (pnputil disable/enable) | **fixed**: 30 → 115 W |
| `nvidia-smi -pl 115` | `Changing power management limit is not supported in current scope` (exit code 0!) |
| BIOS thermal mode | already `UltraPerformance`, not the cause |
| Re-check after repair | stuck again ~5 min later (20 W, GPU idle); the then-existing watcher fixed it with step 3 |
| Disable NVPCF permanently (`--boost-off`) | **enabled by the owner 2026-12-14 22:33**; limit then 115 W. Whether it prevents the bug is not known yet |

**Conclusion so far:** the repair removes the symptom, not the cause. Not yet tried on this machine:
disabling Intel Integrated Sensor Solution ("on lap" sensor), turning off Windows Fast Startup,
EC reset (40–60 s power button). The README suggests them to users.

## Pitfalls already hit

1. **Driver 621+: `power.limit` = `[N/A]`.** The real ceiling is now `enforced.power.limit`
   (alias `gpu.power.current_limit`). This killed the original PowerShell script
   (`[double]::Parse("[N/A]")`). `GetPower()` falls back from `enforced.power.limit` to `power.limit`,
   then to the `Current Power Limit` line of `nvidia-smi -q -d POWER` (`-q` is always English).
   Any field may be `[N/A]`: always TryParse.
2. **No PowerShell from the exe.** A Go port called PowerShell and got CLIXML (`#< CLIXML`) in the output:
   `invalid character '<'`, so no devices were found. Now: devices via WMI `Win32_PnPEntity`,
   actions via `pnputil /disable-device|/enable-device "<InstanceId>"` (exit 3010 = reboot required, treat as success).
3. **"Stuck" threshold**: `enforced < default * 50%` for 3 readings over ~10 s. Do not use `limit < default`:
   enforced is the minimum of several limiters and is legitimately below default at times.
4. **Restarting the display adapter crashes 3D apps** (step 3). The user runs the tool on purpose, so it is allowed;
   the README tells them to save their work first.
5. **csc.exe from .NET Framework = C# 5.** No `$"..."`, `?.`, `nameof`, `out var`, expression-bodied members.
   `/codepage:65001` is required or the Cyrillic strings break. Use `/platform:anycpu`, not x86:
   a 32-bit process sees SysWOW64, which has no `pnputil.exe`.
6. **`build.cmd` must stay ASCII.** cmd.exe parses a UTF-8 .cmd with Cyrillic as garbage.
7. **Dell BIOS WMI**: `CurrentValue` is a string, not an array. Needs admin.
8. **The old background watcher (≤ 2.1.1) ran as SYSTEM** and its mutex made an elevated user process crash
   with `UnauthorizedAccessException`. The watcher and autostart are gone now. `CleanupOldVersions()` runs on every
   elevated start: it ends and deletes the scheduled tasks `GpuPowerGuard` and `DellGpuPowerFix` if they exist and
   copies `dynamic-boost-off.flag` from `C:\ProgramData\GpuPowerGuard` to the new folder.
9. **The exe may be locked** by an open menu window: `build.cmd` then fails with CS0016.
   Build to another path or ask the user to close the window. Never kill their process.
10. **Bilingual UI**: every user-visible string goes through `T("русский", "English")`.
    The language comes from `CurrentUICulture` (`ru` → Russian) or `--lang en|ru`.
11. **Commit messages with quotes**: PowerShell breaks `git commit -m` with embedded double quotes
    (the rest became a pathspec and the commit silently did not happen). Write the message to a file and use `git commit -F`.

## Program layout

One file: `src/DellGpuPowerFix.cs`. Options (no options = menu: 1 repair, 2 boost off, 3 boost on, 4 diagnostics):

| Option | Admin | Does |
|---|---|---|
| `--status` | no | Read-only: print the limit; exit 0 = OK, 2 = stuck, 1 = error. Writes no log. **Start with this.** |
| `--once` | yes | One check + repair (steps 1–3) |
| `--diagnose` | yes | Everything to `C:\ProgramData\DellGpuPowerFix\diagnose.txt`: limits, devices (NVPCF, GPU, Intel DTT, Integrated Sensor), services, Dell BIOS, `-pl` probe, `nvidia-smi -q` |
| `--boost-off` / `--boost-on` | yes | Disable/enable NVPCF permanently. Flag `dynamic-boost-off.flag`; `--once` / menu 1 re-disables NVPCF if a driver update re-enabled it |
| `--settle N`, `--stuck-pct N`, `--lang en/ru` | | Wait after a device restart (15 s), stuck threshold (50%), language |

Without admin rights the exe relaunches itself through UAC (except `--status` and `--help`).
Log: `C:\ProgramData\DellGpuPowerFix\dell-gpu-power-fix.log`.

Repair flow (`Repair()`): on battery → skip; confirm with 3 readings;
1) NVPCF; 2) Intel DTT services + NVPCF; 3) display adapter.
After each step it re-reads the limit. The log gets the limit, draw, load and the decoded `clocks_event_reasons.active`.

## Build

```
build.cmd
```

or manually:

```
%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /codepage:65001 /platform:anycpu /optimize+ /r:System.Management.dll /r:System.ServiceProcess.dll /out:DellGpuPowerFix.exe src\DellGpuPowerFix.cs
```

There are no automated tests. Verify by hand: `DellGpuPowerFix.exe --status` (no admin),
`--status --lang en`, `--help`, and for repair logic `--once` / `--diagnose` elevated
(`Start-Process DellGpuPowerFix.exe -Verb RunAs -ArgumentList '--once'`; the user clicks the UAC prompt).
To test the menu elevated without a window: `cmd /c "echo 0| DellGpuPowerFix.exe > out.txt"` via RunAs.

## Repair checklist

1. `DellGpuPowerFix.exe --status`, then the tail of `C:\ProgramData\DellGpuPowerFix\dell-gpu-power-fix.log`.
2. If `--status` says the driver does not report the limit, the driver renamed fields again:
   `nvidia-smi --help-query-gpu | findstr /i power`, `nvidia-smi -q -d POWER`. Fix `GetPower()`.
3. If the limit is read but repair fails, run `--diagnose` elevated and compare with "What was tried".
   Add new results to that table.
4. Ask the user before system changes (disabling devices, BIOS, deleting things). Prefer reversible changes.

## Releases

Tag `vX.Y.Z`, bump `Version` in the source, attach `DellGpuPowerFix.exe` and its SHA-256 to the GitHub release.
The exe is not code-signed (SmartScreen warns).

## History

- 2026-10: PowerShell script (`GpuPowerGuard.ps1`, not in the repo); worked while the driver reported `power.limit`.
- 2026-12-14: driver 621.40 broke it (`[N/A]`); a Go port failed on PowerShell output.
  Rewritten as a C# exe (v2.0): fixed by step 3, autostart on. Stuck again 5 min later and the watcher fixed it.
- 2026-12-14: v2.1.0, bilingual UI (ru/en), first public release as GpuPowerGuard.
- 2026-12-14: v2.1.1, fixed a crash of menu item 2 (SYSTEM-owned watcher mutex).
- 2026-12-14: v2.2.0, renamed to **DellGpuPowerFix**, README rewritten for search ("Dell 30W bug").
  Background watcher and autostart removed at the owner's request; old tasks are cleaned up automatically.

## Open questions

- Does `--boost-off` remove the problem for good? On since 2026-12-14 22:33, watch the log. Cost: 115 W ceiling instead of 130 W.
- What triggers the cap (sleep, charger change, CPU load, the "on lap" sensor)? Correlate `PROBLEM` lines in the log.
- What does `GraphicSpecMode` in the Dell BIOS do? Unknown, untouched.
