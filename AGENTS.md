# GpuPowerGuard: notes for coding agents

User-facing docs: `README.md`, one file: English first, then `# 🇷🇺 Русский`. The language switch is
an in-page anchor link under each title (`[🇷🇺 Русский](#-русский)` / `[🇬🇧 English](#gpupowerguard)`),
the same layout as the owner's other repos. Keep both halves in sync; heading anchors with ⚠️ keep the
invisible U+FE0F, so test links on GitHub after renaming a heading.
This file has verified facts and the pitfalls already hit. Read it before changing anything.

## Reference machine (2026-12-14)

- Dell Precision 7770, NVIDIA RTX A3000 12GB Laptop GPU (`PCI\VEN_10DE&DEV_24B9&SUBSYS_0B2B1028`), Optimus on.
- NVIDIA driver 621.40, Windows 11 x64. The UI language there is Russian.
- Limits: default 115 W, max 130 W, min 1 W.
- NPCF (Dynamic Boost): "NVIDIA Platform Controllers and Framework", `ACPI\NVDA0820\NPCF`.
- Intel: services `ipfsvc` (Innovation Platform Framework) and `dptftcs` (DTT Telemetry);
  device "Intel Dynamic Tuning Technology Device Extension Component". No `esifsvc`.
- Dell BIOS (WMI `root\dcim\sysman\biosattributes`, admin only): `ThermalManagement=UltraPerformance`,
  `GraphicSpecMode=Disabled`, `TurboMode=Enabled`. No Dell Power Manager / Optimizer installed.

## Symptom

`enforced.power.limit` gets stuck at **20–30 W** (default 115). `nvidia-smi -q` shows both
`SW Power Cap` and `SW Thermal Slowdown` active at only ~68 °C (target 87 °C), so the
ceiling comes from the platform (NPCF / Intel DTT / OEM EC), not from GPU heat.

## What was tried (2026-12-14)

| Action | Result |
|---|---|
| Restart NPCF (disable/enable) | did not help |
| Restart `ipfsvc`, `dptftcs`, then NPCF again | did not help |
| Restart the NVIDIA display adapter (pnputil disable/enable) | **fixed**: 30 → 115 W |
| `nvidia-smi -pl 115` | `Changing power management limit is not supported in current scope` (exit code 0!) |
| BIOS thermal mode | already `UltraPerformance`, not the cause |
| Re-check after repair | stuck again ~5 min later (20 W, GPU idle); `--watch` fixed it with step 3 |
| Disable NPCF permanently (`--boost-off`) | **not tried yet**: hypothesis for a root-cause fix |

**Conclusion:** the repair removes the symptom, not the cause. If it gets stuck more often
than once an hour, `--watch` will not restart the adapter (60 min cooldown). Next steps:
try `--boost-off`, or find what triggers the cap (sleep/resume, charger, CPU load: grep the log for `PROBLEM`/`ПРОБЛЕМА`).

## Pitfalls already hit

1. **Driver 621+: `power.limit` = `[N/A]`.** The real ceiling is now `enforced.power.limit`
   (alias `gpu.power.current_limit`). This killed the original PowerShell script
   (`[double]::Parse("[N/A]")`). `GetPower()` falls back from `enforced.power.limit` to `power.limit`,
   then to the `Current Power Limit` line of `nvidia-smi -q -d POWER` (`-q` is always English).
   Any field may be `[N/A]`: always TryParse.
2. **No PowerShell from the exe.** A Go port called PowerShell and got CLIXML (`#< CLIXML`) in the output:
   `invalid character '<'`, so no devices were found. Now: devices via WMI `Win32_PnPEntity`,
   actions via `pnputil /disable-device|/enable-device "<InstanceId>"` (exit 3010 = reboot required, treat as success),
   the scheduled task via `schtasks /XML`.
3. **"Stuck" threshold**: `enforced < default * 50%` for 3 readings over ~10 s. Do not use `limit < default`:
   enforced is the minimum of several limiters and is legitimately below default at times.
   Otherwise the watcher would restart the GPU for no reason.
4. **Restarting the display adapter crashes 3D apps.** In `--watch` it runs at most once per 60 min
   and only when `utilization.gpu <= 15%`. Manual `--once` / menu 1 always does it.
5. **csc.exe from .NET Framework = C# 5.** No `$"..."`, `?.`, `nameof`, `out var`, expression-bodied members.
   `/codepage:65001` is required or the Cyrillic strings break. Use `/platform:anycpu`, not x86:
   a 32-bit process sees SysWOW64, which has no `pnputil.exe`.
6. **`build.cmd` must stay ASCII.** cmd.exe parses a UTF-8 .cmd with Cyrillic as garbage.
7. **Dell BIOS WMI**: `CurrentValue` is a string, not an array. Needs admin.
8. **Two copies of the exe.** Autostart runs `C:\ProgramData\GpuPowerGuard\GpuPowerGuard.exe`.
   After rebuilding, run `--install` again: it stops the task, copies the exe and starts it.
   Two watchers cannot fight: mutex `Global\GpuPowerGuardWatch`, the second one exits.
9. **The watch mutex belongs to SYSTEM.** The autostart copy creates `Global\GpuPowerGuardWatch` as SYSTEM,
   so an elevated user process gets `UnauthorizedAccessException` when opening it (v2.1.0 crashed on menu 2).
   Treat access denied as "already running". From the menu, item 2 then shows the background log live (`TailLog()`).
   Test it elevated with the autostart task running: `echo 2| GpuPowerGuard.exe` via RunAs.
10. **The exe on the Desktop may be locked** by an open menu window: `build.cmd` then fails with CS0016.
    Build to another path or ask the user to close the window. Never kill their process.
11. **Bilingual UI**: every user-visible string goes through `T("русский", "English")`.
   The language comes from `CurrentUICulture` (`ru` → Russian) or `--lang en|ru`.
   `--install` passes `--lang` to the task only if it was given explicitly.

## Program layout

One file: `src/GpuPowerGuard.cs`. Options (no options = menu):

| Option | Admin | Does |
|---|---|---|
| `--status` | no | Read-only: print the limit; exit 0 = OK, 2 = stuck, 1 = error. Writes no log. **Start with this.** |
| `--once` | yes | One check + repair (steps 1–3) |
| `--watch` | yes | Loop every `--interval` s (60); after a failed repair wait 10 min |
| `--diagnose` | yes | Everything to `C:\ProgramData\GpuPowerGuard\diagnose.txt`: limits, devices, services, Dell BIOS, `-pl` probe, `nvidia-smi -q` |
| `--install` / `--remove` | yes | Scheduled task `GpuPowerGuard`: SYSTEM, at boot +30 s, no time limit, runs on battery, 3 restarts on failure |
| `--boost-off` / `--boost-on` | yes | Disable/enable NPCF permanently. Flag `dynamic-boost-off.flag`; `--watch` re-disables NPCF if a driver update re-enables it |
| `--settle N`, `--stuck-pct N`, `--lang en/ru` | | Wait after a device restart (15 s), stuck threshold (50%), language |

Without admin rights the exe relaunches itself through UAC (except `--status` and `--help`).

Repair flow (`Repair()`): on battery → skip; confirm with 3 readings;
1) NPCF; 2) Intel services + NPCF; 3) display adapter (with the limits from pitfall 4).
After each step it re-reads the limit. The log gets the limit, draw, load and the decoded `clocks_event_reasons.active`.

## Build

```
build.cmd
```

or manually:

```
%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /codepage:65001 /platform:anycpu /optimize+ /r:System.Management.dll /r:System.ServiceProcess.dll /out:GpuPowerGuard.exe src\GpuPowerGuard.cs
```

There are no automated tests. Verify by hand: `GpuPowerGuard.exe --status` (no admin),
`--status --lang en`, `--help`, and for repair logic `--once` / `--diagnose` elevated
(`Start-Process GpuPowerGuard.exe -Verb RunAs -ArgumentList '--once'`; the user clicks the UAC prompt).

## Repair checklist

1. `GpuPowerGuard.exe --status`, then the tail of `C:\ProgramData\GpuPowerGuard\gpu-power-guard.log`.
2. If `--status` says the driver does not report the limit, the driver renamed fields again:
   `nvidia-smi --help-query-gpu | findstr /i power`, `nvidia-smi -q -d POWER`. Fix `GetPower()`.
3. If the limit is read but repair fails, run `--diagnose` elevated and compare with "What was tried".
   Add new results to that table.
4. Is the watcher alive? `Get-Process GpuPowerGuard`. A non-admin `schtasks /Query` says "Access is denied", which is normal.
5. Ask the user before system changes (disabling devices, BIOS, deleting things). Prefer reversible changes.

## Releases

Tag `vX.Y.Z`, bump `Version` in the source, attach `GpuPowerGuard.exe` and its SHA-256 to the GitHub release.
The exe is not code-signed (SmartScreen warns).

## History

- 2026-10: PowerShell script (`GpuPowerGuard.ps1`, not in the repo); worked while the driver reported `power.limit`.
- 2026-12-14: driver 621.40 broke it (`[N/A]`); a Go port failed on PowerShell output.
  Rewritten as a C# exe (v2.0): fixed by step 3, autostart on. Stuck again 5 min later and the watcher fixed it.
- 2026-12-14: v2.1.0, bilingual UI (ru/en), first public release.
- 2026-12-14: v2.1.1, menu item 2 crashed with "access denied" on `Global\GpuPowerGuardWatch` while the
  autostart copy (SYSTEM) was running. Now it shows the background log live; menu errors no longer crash the window.

## Open questions

- Does `--boost-off` remove the problem for good? Not verified. Cost: 115 W ceiling instead of 130 W.
- What triggers the cap (sleep, charger change, CPU load)? Correlate `PROBLEM` lines in the log.
- What does `GraphicSpecMode` in the Dell BIOS do? Unknown, untouched.
