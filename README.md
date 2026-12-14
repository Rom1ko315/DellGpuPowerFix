<!-- Language: English first, Русский ниже -->
# GpuPowerGuard

**🇬🇧 English** · [🇷🇺 Русский](#-русский)

**Un-sticks an NVIDIA laptop GPU whose power limit got stuck at ~20–30 W.**

A small Windows tool (one ~40 KB exe, no installer, no PowerShell, no .NET download)
that watches the GPU power limit and brings it back to the default when the platform
silently caps it, then keeps watching in the background.

> ⬇️ **Download (one exe, no install) → [latest release »](https://github.com/Rom1ko315/GpuPowerGuard/releases/latest)**
>
> 🧪 **Tested on:** Dell Precision 7770 · NVIDIA RTX A3000 12GB Laptop GPU · driver **621.40** · Windows 11 x64
>
> ⚠️ **May break after an NVIDIA driver update**, see [why](#️-may-break-after-a-driver-update).

---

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

**Tested on** (v2.1.0, 2026-12-14):

| | |
|---|---|
| Laptop | Dell Precision 7770 |
| GPU | NVIDIA RTX A3000 12GB Laptop GPU (115 W default, 130 W with Dynamic Boost) |
| NVIDIA driver | **621.40** (CUDA 13.5), the only verified version |
| OS | Windows 11 Pro x64 |

- Needs Windows 10 2004+ / Windows 11 x64, an NVIDIA driver with `nvidia-smi` (it ships with the driver), and .NET Framework 4.x (built into Windows).
- Older drivers (before 621) should work through the `power.limit` fallback but were not re-tested.
  Newer drivers may break it, see [May break after a driver update](#️-may-break-after-a-driver-update).
- Other laptops with NVIDIA Dynamic Boost will probably work but are unverified; reports are welcome.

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

---
---

# 🇷🇺 Русский

[🇬🇧 English](#gpupowerguard) · **🇷🇺 Русский**

**Снимает «залипание» видеокарты NVIDIA в ноутбуке на 20–30 Вт.**

Маленькая программа для Windows: один exe на ~40 КБ, без установщика, без PowerShell
и без скачивания .NET. Она следит за лимитом мощности видеокарты и возвращает его к штатному,
когда платформа ноутбука его молча урезает. Дальше продолжает следить в фоне.

> ⬇️ **Скачать (один exe, без установки) → [последний релиз »](https://github.com/Rom1ko315/GpuPowerGuard/releases/latest)**
>
> 🧪 **Проверено на:** Dell Precision 7770 · NVIDIA RTX A3000 12GB Laptop GPU · драйвер **621.40** · Windows 11 x64
>
> ⚠️ **Может сломаться после обновления драйвера NVIDIA**, см. [почему](#️-может-сломаться-после-обновления-драйвера).

---

## Проблема

На некоторых игровых ноутбуках и мобильных рабочих станциях с NVIDIA Dynamic Boost лимит
мощности видеокарты иногда залипает намного ниже штатного, например **30 Вт вместо 115 Вт**.
Случается это после загрузки, после сна или просто так. Видеокарта работает в 3–4 раза
слабее: игры и 3D тормозят, хотя температура нормальная и зарядка подключена.

Что видно в `nvidia-smi -q -d POWER,PERFORMANCE`:

```
Current Power Limit   : 30.00 W
Default Power Limit   : 115.00 W
SW Power Cap          : Active
SW Thermal Slowdown   : Active      <- при ~68 °C, хотя цель 87 °C
```

**Почему так.** Ограничение ставит не сама видеокарта, а платформа ноутбука: компонент
NVIDIA Platform Controllers and Framework (Dynamic Boost) вместе с Intel Dynamic Tuning /
Innovation Platform Framework и контроллером ноутбука (EC). Они делят бюджет мощности
между процессором и видеокартой. Иногда эта договорённость сбивается, и низкий потолок
остаётся. Тепловой режим в BIOS не помогает (он уже стоял на *Ultra Performance*),
а `nvidia-smi -pl` на ноутбуках запрещён
(`Changing power management limit is not supported in current scope`).

## Что делает программа

Раз в минуту программа читает действующий лимит. Залипшим считается лимит ниже 50% штатного,
и только если он держится три замера подряд (~10 секунд). Тогда она лечит по шагам
и после каждого шага перепроверяет:

1. Перезапускает устройство *NVIDIA Platform Controllers and Framework* (Dynamic Boost).
2. Перезапускает службы Intel Dynamic Tuning / Innovation Platform Framework, затем ещё раз Dynamic Boost.
3. Перезапускает видеоадаптер NVIDIA. **Экран моргнёт**, открытые 3D-программы могут упасть.
   Поэтому в фоне этот шаг делается не чаще раза в час и только когда видеокарта не занята (загрузка до 15%).

От батареи урезание штатное, его программа не трогает. Всё пишется в лог.

Есть и **экспериментальное лечение причины**: отключить Dynamic Boost навсегда. Потолок станет
базовым (например, 115 Вт вместо 130), зато платформа, возможно, перестанет урезать видеокарту.
Фоновое наблюдение держит Dynamic Boost выключенным и после обновлений драйвера.
Вернуть можно одним пунктом меню.

## Как скачать и пользоваться

1. Скачай `GpuPowerGuard.exe` из [последнего релиза](https://github.com/Rom1ko315/GpuPowerGuard/releases/latest).
   У exe нет цифровой подписи, поэтому SmartScreen может предупредить: *Подробнее → Выполнить в любом случае*.
   Контрольная сумма SHA-256 есть в описании релиза, а собрать exe можно и самому из исходников (ниже).
2. Запусти двойным кликом и нажми «Да» в окне UAC. Откроется меню, вверху виден текущий лимит:

| № | Действие |
|---|---|
| 1 | Проверить и вылечить сейчас |
| 2 | Наблюдать в этом окне |
| 3 | **Включить автозапуск**: следит всегда, в фоне, стартует с Windows |
| 4 | Убрать автозапуск |
| 5 | Отключить Dynamic Boost навсегда (эксперимент) |
| 6 | Вернуть Dynamic Boost |
| 7 | Диагностика → `diagnose.txt` |

Обычно достаточно один раз нажать **3**.

Язык русский, если Windows на русском, иначе английский. Задать вручную: `--lang ru` или `--lang en`.

Командная строка: `GpuPowerGuard.exe --help`.
`--status` только показывает лимит и работает без прав админа (код 0 = OK, 2 = залип).

| Путь | Что это |
|---|---|
| `C:\ProgramData\GpuPowerGuard\gpu-power-guard.log` | Лог: что видела и что делала |
| `C:\ProgramData\GpuPowerGuard\diagnose.txt` | Диагностика (пункт 7) |
| `C:\ProgramData\GpuPowerGuard\GpuPowerGuard.exe` | Копия, которую запускает автозапуск |

Удалить: пункт **4** (и **6**, если включал 5), затем удалить папку `C:\ProgramData\GpuPowerGuard`.

## Если не помогает

- Подключи **родной блок питания полной мощности** с круглым разъёмом. От USB-C зарядки
  многие ноутбуки сильно режут видеокарту, и программно это не лечится.
- Попробуй пункт **5** (Dynamic Boost выкл). Если стало хуже, верни пунктом **6**.
- Запусти пункт **7** и открой issue, приложив `diagnose.txt` и лог.

## ⚠️ Может сломаться после обновления драйвера

Программа читает лимит мощности через `nvidia-smi`. Её поля и поведение меняются от версии
к версии драйвера, и предупреждают об этом не всегда. Так, в драйвере 621.40 поле `power.limit`
внезапно стало `[N/A]`, и первая версия этого инструмента молча перестала работать.

Так что работа программы зависит от вайбкодеров NVIDIA. Если после обновления драйвера она
перестала видеть лимит или лечить его, её нужно дорабатывать под новую версию. Проще всего
с Claude Code или другим ИИ-агентом (см. [ниже](#как-доработать-с-claude-code-или-другим-ии-агентом)),
вся нужная информация для них лежит в `AGENTS.md`. Если ты крутой спец, можешь и сам,
хотя что ты тогда забыл в таком репозитории, как этот.

## Требования и совместимость

**Проверено на** (v2.1.0, 14.12.2026):

| | |
|---|---|
| Ноутбук | Dell Precision 7770 |
| Видеокарта | NVIDIA RTX A3000 12GB Laptop GPU (115 Вт штатно, 130 Вт с Dynamic Boost) |
| Драйвер NVIDIA | **621.40** (CUDA 13.5), единственная проверенная версия |
| Система | Windows 11 Pro x64 |

- Нужны Windows 10 2004+ / Windows 11 x64, драйвер NVIDIA с `nvidia-smi` (он идёт в комплекте с драйвером) и .NET Framework 4.x (встроен в Windows).
- Более старые драйверы (до 621) должны работать через запасное поле `power.limit`, но заново не проверялись.
  Более новые могут сломать программу, см. [Может сломаться после обновления драйвера](#️-может-сломаться-после-обновления-драйвера).
- Другие ноутбуки с NVIDIA Dynamic Boost, скорее всего, подойдут, но не проверены. Отчёты приветствуются.

## Сборка из исходников

```
build.cmd
```

Используется компилятор C#, встроенный в Windows
(`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`), ставить ничего не нужно.
Весь код в одном файле: [`src/GpuPowerGuard.cs`](src/GpuPowerGuard.cs).

## Как доработать с Claude Code или другим ИИ-агентом

Репозиторий подготовлен для агентов. В [`AGENTS.md`](AGENTS.md) есть всё нужное:
причина проблемы, что пробовали и что сработало, известные грабли (смена полей в драйвере,
ограничения C# 5, почему внутри нет PowerShell), сборка и порядок ремонта.
Файл `CLAUDE.md` подключает его в Claude Code автоматически.

```
git clone https://github.com/Rom1ko315/GpuPowerGuard
cd GpuPowerGuard
claude
```

Дальше опиши проблему и приложи лог, например:

> Видеокарта снова залипла на 30 Вт, GpuPowerGuard не помог. Вот
> C:\ProgramData\GpuPowerGuard\gpu-power-guard.log и diagnose.txt. Прочитай AGENTS.md и почини.

Так же работает с Codex, Cursor, Copilot и другими агентами, которые читают `AGENTS.md`.
После правок запусти `build.cmd`, а затем `GpuPowerGuard.exe --install` (пункт 3),
чтобы обновилась фоновая копия.

## Лицензия

[MIT](LICENSE)
