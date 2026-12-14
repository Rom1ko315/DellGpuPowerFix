**English** | [Русский](README.ru.md)

# GpuPowerGuard

**Un-sticks an NVIDIA laptop GPU whose power limit got stuck at ~20–30 W.**

A small Windows tool (one ~40 KB exe, no installer, no PowerShell, no .NET download)
that watches the GPU power limit and brings it back to the default when the platform
silently caps it, then keeps watching in the background.

## The problem

On some gaming / workstation laptops with NVIDIA Dynamic Boost, the GPU power limit
sometimes gets stuck far below the default, for example **30 W instead of 115 W**,
after boot, sleep or just at random. The GPU runs 3–4 times slower: games and 3D
stutter while temperatures are fine and the charger is plugged in.

What you see in `nvidia-smi -q -d POWER,PERFORMANCE`:

```
Current Power Limit   : 30.00 W
Default Power Limit   : 115.00 W
SW Power Cap          : Active
SW Thermal Slowdown   : Active      <- at ~68 °C, far below the 87 °C target
```

**Why it happens:** the cap is not set by the GPU itself. It comes from the
laptop platform: NVIDIA Platform Controllers and Framework (Dynamic Boost)
together with Intel Dynamic Tuning / Innovation Platform Framework and the OEM
embedded controller, which split the power budget between CPU and GPU. Sometimes
this handshake goes wrong and the low cap stays. BIOS thermal mode does not help
(it was already *Ultra Performance*), and `nvidia-smi -pl` is not allowed on laptops
(`Changing power management limit is not supported in current scope`).

## What it does

Once a minute it reads the enforced limit. The limit counts as **stuck** if it is
below 50% of the default for 3 readings in a row (~10 s). Then it repairs step by step,
re-checking after each step:

1. Restart the *NVIDIA Platform Controllers and Framework* device (Dynamic Boost).
2. Restart the Intel Dynamic Tuning / Innovation Platform Framework services, then Dynamic Boost again.
3. Restart the NVIDIA display adapter. **The screen blinks** and running 3D apps may crash,
   so in background mode this happens at most once an hour and only while the GPU is idle (≤15% load).

On battery the cut is normal and is left alone. Everything goes to a log.

There is also an **experimental root-cause fix**: disable Dynamic Boost permanently.
The ceiling becomes the base limit (e.g. 115 W instead of 130 W), but the platform may
no longer be able to push the GPU down. The background watcher keeps it disabled even
after driver updates. Undo is one menu item.

## Download and use

1. Download `GpuPowerGuard.exe` from the [latest release](https://github.com/Rom1ko315/GpuPowerGuard/releases/latest).
   The exe is not code-signed, so Windows SmartScreen may warn you: *More info → Run anyway*.
   The SHA-256 checksum is in the release notes, and you can build it yourself from source (below).
2. Double-click it and accept the UAC prompt. A menu opens with the current limit on top:

| # | Action |
|---|---|
| 1 | Check and repair now |
| 2 | Watch in this window |
| 3 | **Enable autostart**: always watching in the background, starts with Windows |
| 4 | Remove autostart |
| 5 | Disable Dynamic Boost permanently (experimental) |
| 6 | Re-enable Dynamic Boost |
| 7 | Diagnostics → `diagnose.txt` |

Most people only need **3** once.

The language is Russian if Windows is Russian, English otherwise. Force it with `--lang en`.

Command line: `GpuPowerGuard.exe --help`.
`--status` only prints the limit and needs no admin rights (exit code 0 = OK, 2 = stuck).

| Path | What |
|---|---|
| `C:\ProgramData\GpuPowerGuard\gpu-power-guard.log` | Log: what it saw and did |
| `C:\ProgramData\GpuPowerGuard\diagnose.txt` | Diagnostics (menu 7) |
| `C:\ProgramData\GpuPowerGuard\GpuPowerGuard.exe` | Copy that the autostart task runs |

Uninstall: menu **4** (and **6** if you used 5), then delete `C:\ProgramData\GpuPowerGuard`.

## If it does not help

- Use the **original full-power barrel charger**. USB-C chargers make many laptops cap the GPU hard, and no software fixes that.
- Try menu **5** (Dynamic Boost off). If the limit gets worse, undo with **6**.
- Run menu **7** and open an issue with `diagnose.txt` and the log attached.

## ⚠️ May break after a driver update

The tool reads the power limit through `nvidia-smi`, whose fields and behavior change between
driver versions, not always with a warning. For example, in driver 621.40 the `power.limit` field
suddenly became `[N/A]`, and the first version of this tool silently stopped working.

So whether this works depends on NVIDIA's vibe coders. If a driver update stops it from reading
or fixing the limit, it has to be adapted to the new version. The easiest way is Claude Code or another
AI agent (see [below](#improving-it-with-claude-code-or-another-ai-agent)); everything they need is in
`AGENTS.md`. If you're a hardcore expert, you can do it yourself, though then what are you even
doing in a repo like this one.

## Requirements and compatibility

- Windows 10 2004+ / Windows 11 x64, NVIDIA driver with `nvidia-smi` (it ships with the driver).
- .NET Framework 4.x (built into Windows).
- **Tested on:** Dell Precision 7770, NVIDIA RTX A3000 12GB Laptop GPU, driver 621.40.
  Should work on other laptops with NVIDIA Dynamic Boost; reports are welcome.

## Build from source

```
build.cmd
```

It uses the C# compiler that ships with Windows
(`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`), so there is nothing to install.
All the code is in one file: [`src/GpuPowerGuard.cs`](src/GpuPowerGuard.cs).

## Improving it with Claude Code or another AI agent

The repo is prepared for coding agents. [`AGENTS.md`](AGENTS.md) has everything an agent needs:
the root cause, what was tried and what worked, known pitfalls (driver field changes,
C# 5 limits, why there is no PowerShell), the build and a repair checklist.
`CLAUDE.md` makes Claude Code load it automatically.

```
git clone https://github.com/Rom1ko315/GpuPowerGuard
cd GpuPowerGuard
claude
```

Then describe the problem and attach the log, for example:

> GPU is stuck at 30 W again and GpuPowerGuard did not fix it. Here is
> C:\ProgramData\GpuPowerGuard\gpu-power-guard.log and diagnose.txt. Read AGENTS.md and fix it.

The same works with Codex, Cursor, Copilot and others that read `AGENTS.md`. After a change,
run `build.cmd`, then `GpuPowerGuard.exe --install` (menu 3) so the background copy is updated.

## License

[MIT](LICENSE)
