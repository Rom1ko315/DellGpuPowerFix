<!-- Language: English first, Русский ниже -->
# DellGpuPowerFix: Dell 30W bug fix

**🇬🇧 English** · [🇷🇺 Русский](#-русский)

**Fix for the Dell 30W bug: NVIDIA laptop GPU stuck at 30W (or 25W) instead of its full power.**

On Dell laptops with NVIDIA Dynamic Boost (Precision, XPS, Alienware, G15/G16) the GPU power
limit sometimes gets stuck at **30W / 25W**: `nvidia-smi` shows **SW Power Cap** and
**SW Thermal Slowdown** active while the GPU is cool and the charger is plugged in.
DellGpuPowerFix is a tiny Windows tool (one ~40 KB exe, no installer, no PowerShell, no .NET download)
that restores the full power limit by restarting **NVIDIA Platform Controllers and Framework (NVPCF)**,
the **Intel Dynamic Tuning Technology (Intel DTT)** services and, if needed, the GPU itself.

> ⬇️ **Download (one exe, no install) → [latest release »](https://github.com/Rom1ko315/DellGpuPowerFix/releases/latest)**
>
> 🧪 **Tested on:** Dell Precision 7770 · NVIDIA RTX A3000 12GB Laptop GPU · driver **621.40** · Windows 11 x64
>
> ⚠️ **May break after an NVIDIA driver update**, see [why](#️-may-break-after-a-driver-update).

---

## The problem: Dell 30W bug (GPU stuck at 30W)

On many Dell gaming and workstation laptops, and on other laptops with NVIDIA Dynamic Boost,
the GPU power limit sometimes gets stuck far below the default, for example **30W instead of 115W**
(some models get stuck at **25W**). It happens after boot, after sleep or at random. The GPU runs
3–4 times slower: games and 3D stutter while temperatures are fine and the charger is plugged in.

What you see in `nvidia-smi -q -d POWER,PERFORMANCE`:

```
Current Power Limit   : 30.00 W
Default Power Limit   : 115.00 W
SW Power Cap          : Active
SW Thermal Slowdown   : Active      <- at ~68 °C, far below the 87 °C target
```

**Why it happens:** the cap is not set by the GPU itself. It comes from the laptop platform:
**NVIDIA Platform Controllers and Framework (NVPCF)**, the Dynamic Boost component, works together with
**Intel Dynamic Tuning Technology (Intel DTT)** / Intel Innovation Platform Framework and the Dell
embedded controller (EC) to split the power budget between CPU and GPU. Sometimes this handshake
goes wrong and the low cap stays. BIOS thermal mode does not help (it was already *Ultra Performance*),
and `nvidia-smi -pl` is not allowed on laptops
(`Changing power management limit is not supported in current scope`).

## What it does

Run it when the GPU is stuck. It reads the enforced power limit; the limit counts as **stuck** if it is
below 50% of the default for 3 readings in a row (~10 s). Then it repairs step by step,
re-checking after each step:

1. Restart the **NVIDIA Platform Controllers and Framework (NVPCF)** device (Dynamic Boost).
2. Restart the **Intel DTT** / Innovation Platform Framework services, then NVPCF again.
3. Restart the NVIDIA display adapter. **The screen blinks** and running 3D apps may crash,
   so save your work first.

On battery the cut is normal and is left alone. Everything goes to a log.
There is no background service and no autostart: the tool runs only when you start it.

There is also an **experimental root-cause fix**: disable Dynamic Boost permanently.
The ceiling becomes the base limit (e.g. 115W instead of 130W), but the platform may no longer be
able to push the GPU down. If a driver update turns Dynamic Boost back on, item 1 disables it again.
Undo is one menu item.

## Download and use

1. Download `DellGpuPowerFix.exe` from the [latest release](https://github.com/Rom1ko315/DellGpuPowerFix/releases/latest).
   The exe is not code-signed, so Windows SmartScreen may warn you: *More info → Run anyway*.
   The SHA-256 checksum is in the release notes, and you can build it yourself from source (below).
2. When the GPU is stuck at 30W, double-click it and accept the UAC prompt. A menu opens with the current limit on top:

| # | Action |
|---|---|
| 1 | **Check and repair** |
| 2 | Disable Dynamic Boost permanently (experimental) |
| 3 | Re-enable Dynamic Boost |
| 4 | Diagnostics → `diagnose.txt` |

The language is Russian if Windows is Russian, English otherwise. Force it with `--lang en`.

Command line: `DellGpuPowerFix.exe --help`. `--once` repairs without the menu;
`--status` only prints the limit and needs no admin rights (exit code 0 = OK, 2 = stuck).

| Path | What |
|---|---|
| `C:\ProgramData\DellGpuPowerFix\dell-gpu-power-fix.log` | Log: what it saw and did |
| `C:\ProgramData\DellGpuPowerFix\diagnose.txt` | Diagnostics (menu 4) |

Uninstall: menu **3** if you used 2, then delete the exe and `C:\ProgramData\DellGpuPowerFix`.

### Upgrading from GpuPowerGuard

This project used to be called **GpuPowerGuard** and had a background watcher with autostart.
That feature is gone. The first time you run DellGpuPowerFix as admin it removes the old
`GpuPowerGuard` autostart task (stopping the old watcher) and keeps your "Dynamic Boost off" setting.
After that you can delete the old folder `C:\ProgramData\GpuPowerGuard`.

## If it does not help

Other common causes of the Dell 30W bug:

- **Charger.** Use the **original full-power Dell barrel charger**. USB-C chargers make many laptops cap the GPU hard, and no software fixes that.
- **The "on lap" sensor bug.** Dell laptops lower power when they think they are on your lap.
  In Device Manager find **Intel Integrated Sensor Solution** (Sensors or System devices), right-click → *Disable device*, reboot.
  If nothing changes, enable it back.
- **Windows Fast Startup.** It keeps the stuck state across "shutdowns". Turn it off: Control Panel → Power Options →
  *Choose what the power buttons do* → *Change settings that are currently unavailable* → uncheck *Turn on fast startup*.
- **EC / power reset.** Shut the laptop down, unplug the charger and all USB devices,
  hold the power button for **40–60 seconds**, then plug the charger back in and boot.
- Try menu **2** (Dynamic Boost off). If the limit gets worse, undo with **3**.
- Run menu **4** and open an issue with `diagnose.txt` and the log attached.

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

**Tested on** (2026-12-14):

| | |
|---|---|
| Laptop | Dell Precision 7770 |
| GPU | NVIDIA RTX A3000 12GB Laptop GPU (115W default, 130W with Dynamic Boost) |
| NVIDIA driver | **621.40** (CUDA 13.5), the only verified version |
| OS | Windows 11 Pro x64 |

- **Should also work** (not verified, reports welcome) on other Dell laptops with NVIDIA Dynamic Boost:
  Precision 7670 / 7770, XPS 15 / 17, Alienware, Dell G15 / G16;
  and on other laptops with NVIDIA Dynamic Boost: Lenovo Legion, ASUS ROG, MSI.
  On AMD-CPU laptops step 2 (Intel DTT) is simply skipped.
- Needs Windows 10 2004+ / Windows 11 x64, an NVIDIA driver with `nvidia-smi` (it ships with the driver), and .NET Framework 4.x (built into Windows).
- Older drivers (before 621) should work through the `power.limit` fallback but were not re-tested.
  Newer drivers may break it, see [May break after a driver update](#️-may-break-after-a-driver-update).

## Build from source

```
build.cmd
```

It uses the C# compiler that ships with Windows
(`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`), so there is nothing to install.
All the code is in one file: [`src/DellGpuPowerFix.cs`](src/DellGpuPowerFix.cs).

## Improving it with Claude Code or another AI agent

The repo is prepared for coding agents. [`AGENTS.md`](AGENTS.md) has everything an agent needs:
the root cause, what was tried and what worked, known pitfalls (driver field changes,
C# 5 limits, why there is no PowerShell), the build and a repair checklist.
`CLAUDE.md` makes Claude Code load it automatically.

```
git clone https://github.com/Rom1ko315/DellGpuPowerFix
cd DellGpuPowerFix
claude
```

Then describe the problem and attach the log, for example:

> GPU is stuck at 30W again and DellGpuPowerFix did not fix it. Here is
> C:\ProgramData\DellGpuPowerFix\dell-gpu-power-fix.log and diagnose.txt. Read AGENTS.md and fix it.

The same works with Codex, Cursor, Copilot and others that read `AGENTS.md`.

## License

[MIT](LICENSE)

---
---

# 🇷🇺 Русский

[🇬🇧 English](#dellgpupowerfix-dell-30w-bug-fix) · **🇷🇺 Русский**

**Фикс бага Dell 30W: видеокарта NVIDIA в ноутбуке залипает на 30 Вт (или 25 Вт) вместо полной мощности.**

На ноутбуках Dell с NVIDIA Dynamic Boost (Precision, XPS, Alienware, G15/G16) лимит мощности
видеокарты иногда залипает на **30 Вт / 25 Вт** (Dell 30W bug, GPU stuck at 30W). `nvidia-smi` при этом
показывает активные **SW Power Cap** и **SW Thermal Slowdown**, хотя видеокарта холодная и зарядка подключена.
DellGpuPowerFix — маленькая программа для Windows: один exe на ~40 КБ, без установщика, без PowerShell
и без скачивания .NET. Она возвращает полный лимит, перезапуская **NVIDIA Platform Controllers and Framework (NVPCF)**,
службы **Intel Dynamic Tuning Technology (Intel DTT)** и, если нужно, саму видеокарту.

> ⬇️ **Скачать (один exe, без установки) → [последний релиз »](https://github.com/Rom1ko315/DellGpuPowerFix/releases/latest)**
>
> 🧪 **Проверено на:** Dell Precision 7770 · NVIDIA RTX A3000 12GB Laptop GPU · драйвер **621.40** · Windows 11 x64
>
> ⚠️ **Может сломаться после обновления драйвера NVIDIA**, см. [почему](#️-может-сломаться-после-обновления-драйвера).

---

## Проблема: баг Dell 30W (видеокарта залипает на 30 Вт)

На многих игровых ноутбуках и мобильных рабочих станциях Dell, а также на других ноутбуках с NVIDIA
Dynamic Boost лимит мощности видеокарты иногда залипает намного ниже штатного, например
**30 Вт вместо 115 Вт** (на некоторых моделях **25 Вт**). Случается это после загрузки, после сна или
просто так. Видеокарта работает в 3–4 раза слабее: игры и 3D тормозят, хотя температура нормальная
и зарядка подключена.

Что видно в `nvidia-smi -q -d POWER,PERFORMANCE`:

```
Current Power Limit   : 30.00 W
Default Power Limit   : 115.00 W
SW Power Cap          : Active
SW Thermal Slowdown   : Active      <- при ~68 °C, хотя цель 87 °C
```

**Почему так.** Ограничение ставит не сама видеокарта, а платформа ноутбука. Компонент Dynamic Boost —
**NVIDIA Platform Controllers and Framework (NVPCF)** — вместе с **Intel Dynamic Tuning Technology (Intel DTT)** /
Intel Innovation Platform Framework и контроллером ноутбука Dell (EC) делит бюджет мощности между
процессором и видеокартой. Иногда эта договорённость сбивается, и низкий потолок остаётся.
Тепловой режим в BIOS не помогает (он уже стоял на *Ultra Performance*), а `nvidia-smi -pl` на ноутбуках
запрещён (`Changing power management limit is not supported in current scope`).

## Что делает программа

Запускай её, когда видеокарта залипла. Она читает действующий лимит мощности; залипшим считается лимит
ниже 50% штатного, и только если он держится три замера подряд (~10 секунд). Тогда она лечит по шагам
и после каждого шага перепроверяет:

1. Перезапускает устройство **NVIDIA Platform Controllers and Framework (NVPCF)** (Dynamic Boost).
2. Перезапускает службы **Intel DTT** / Innovation Platform Framework, затем ещё раз NVPCF.
3. Перезапускает видеоадаптер NVIDIA. **Экран моргнёт**, открытые 3D-программы могут упасть,
   так что сначала сохранись.

От батареи урезание штатное, его программа не трогает. Всё пишется в лог.
Фоновой службы и автозапуска нет: программа работает, только когда ты её запустил.

Есть и **экспериментальное лечение причины**: отключить Dynamic Boost навсегда. Потолок станет
базовым (например, 115 Вт вместо 130), зато платформа, возможно, перестанет урезать видеокарту.
Если обновление драйвера включит Dynamic Boost обратно, пункт 1 снова его отключит.
Вернуть можно одним пунктом меню.

## Как скачать и пользоваться

1. Скачай `DellGpuPowerFix.exe` из [последнего релиза](https://github.com/Rom1ko315/DellGpuPowerFix/releases/latest).
   У exe нет цифровой подписи, поэтому SmartScreen может предупредить: *Подробнее → Выполнить в любом случае*.
   Контрольная сумма SHA-256 есть в описании релиза, а собрать exe можно и самому из исходников (ниже).
2. Когда видеокарта залипла на 30 Вт, запусти exe двойным кликом и нажми «Да» в окне UAC.
   Откроется меню, вверху виден текущий лимит:

| № | Действие |
|---|---|
| 1 | **Проверить и вылечить** |
| 2 | Отключить Dynamic Boost навсегда (эксперимент) |
| 3 | Вернуть Dynamic Boost |
| 4 | Диагностика → `diagnose.txt` |

Язык русский, если Windows на русском, иначе английский. Задать вручную: `--lang ru` или `--lang en`.

Командная строка: `DellGpuPowerFix.exe --help`. `--once` лечит без меню;
`--status` только показывает лимит и работает без прав админа (код 0 = OK, 2 = залип).

| Путь | Что это |
|---|---|
| `C:\ProgramData\DellGpuPowerFix\dell-gpu-power-fix.log` | Лог: что видела и что делала |
| `C:\ProgramData\DellGpuPowerFix\diagnose.txt` | Диагностика (пункт 4) |

Удалить: пункт **3**, если включал 2, затем удалить exe и папку `C:\ProgramData\DellGpuPowerFix`.

### Переход с GpuPowerGuard

Раньше проект назывался **GpuPowerGuard**, и в нём было фоновое наблюдение с автозапуском.
Этой функции больше нет. При первом запуске от админа DellGpuPowerFix сам удаляет старую задачу
автозапуска `GpuPowerGuard` (останавливая старое наблюдение) и сохраняет настройку «Dynamic Boost выключен».
После этого старую папку `C:\ProgramData\GpuPowerGuard` можно удалить.

## Если не помогает

Другие частые виновники бага Dell 30W:

- **Блок питания.** Подключи **родной блок питания Dell полной мощности** с круглым разъёмом.
  От USB-C зарядки многие ноутбуки сильно режут видеокарту, и программно это не лечится.
- **Баг датчика «на коленях».** Ноутбуки Dell снижают мощность, когда думают, что лежат на коленях.
  В Диспетчере устройств найди **Intel Integrated Sensor Solution** (в «Датчиках» или «Системных устройствах»),
  правый клик → *Отключить устройство*, перезагрузись. Если ничего не изменилось, включи обратно.
- **Быстрый запуск Windows** (Fast Startup). Из-за него залипшее состояние переживает «выключение».
  Отключи: Панель управления → Электропитание → *Действия кнопок питания* →
  *Изменение параметров, которые сейчас недоступны* → сними галочку *Включить быстрый запуск*.
- **Сброс контроллера (EC).** Выключи ноутбук, отключи зарядку и все USB-устройства,
  зажми кнопку питания на **40–60 секунд**, затем подключи зарядку и включи ноутбук.
- Попробуй пункт **2** (Dynamic Boost выкл). Если стало хуже, верни пунктом **3**.
- Запусти пункт **4** и открой issue, приложив `diagnose.txt` и лог.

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

**Проверено на** (14.12.2026):

| | |
|---|---|
| Ноутбук | Dell Precision 7770 |
| Видеокарта | NVIDIA RTX A3000 12GB Laptop GPU (115 Вт штатно, 130 Вт с Dynamic Boost) |
| Драйвер NVIDIA | **621.40** (CUDA 13.5), единственная проверенная версия |
| Система | Windows 11 Pro x64 |

- **Должно подойти** (не проверено, отчёты приветствуются) для других ноутбуков Dell с NVIDIA Dynamic Boost:
  Precision 7670 / 7770, XPS 15 / 17, Alienware, Dell G15 / G16;
  а также для других ноутбуков с NVIDIA Dynamic Boost: Lenovo Legion, ASUS ROG, MSI.
  На ноутбуках с процессором AMD шаг 2 (Intel DTT) просто пропускается.
- Нужны Windows 10 2004+ / Windows 11 x64, драйвер NVIDIA с `nvidia-smi` (он идёт в комплекте с драйвером) и .NET Framework 4.x (встроен в Windows).
- Более старые драйверы (до 621) должны работать через запасное поле `power.limit`, но заново не проверялись.
  Более новые могут сломать программу, см. [Может сломаться после обновления драйвера](#️-может-сломаться-после-обновления-драйвера).

## Сборка из исходников

```
build.cmd
```

Используется компилятор C#, встроенный в Windows
(`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`), ставить ничего не нужно.
Весь код в одном файле: [`src/DellGpuPowerFix.cs`](src/DellGpuPowerFix.cs).

## Как доработать с Claude Code или другим ИИ-агентом

Репозиторий подготовлен для агентов. В [`AGENTS.md`](AGENTS.md) есть всё нужное:
причина проблемы, что пробовали и что сработало, известные грабли (смена полей в драйвере,
ограничения C# 5, почему внутри нет PowerShell), сборка и порядок ремонта.
Файл `CLAUDE.md` подключает его в Claude Code автоматически.

```
git clone https://github.com/Rom1ko315/DellGpuPowerFix
cd DellGpuPowerFix
claude
```

Дальше опиши проблему и приложи лог, например:

> Видеокарта снова залипла на 30 Вт, DellGpuPowerFix не помог. Вот
> C:\ProgramData\DellGpuPowerFix\dell-gpu-power-fix.log и diagnose.txt. Прочитай AGENTS.md и почини.

Так же работает с Codex, Cursor, Copilot и другими агентами, которые читают `AGENTS.md`.

## Лицензия

[MIT](LICENSE)
