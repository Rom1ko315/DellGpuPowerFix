// DellGpuPowerFix - fix for the "Dell 30W bug": un-sticks an NVIDIA laptop GPU whose power limit got stuck at ~20-30 W.
// Run it when the GPU is stuck: it checks the limit and repairs it. No background service, no autostart.
// No PowerShell inside: nvidia-smi, pnputil, schtasks (only to remove old autostart tasks), WMI.
// UI language: Russian if Windows UI is Russian, English otherwise; override with --lang en|ru.
// Build: build.cmd (C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe, C# 5).
// Log: C:\ProgramData\DellGpuPowerFix\dell-gpu-power-fix.log
// License: MIT
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;

static class DellGpuPowerFix
{
    const string Version = "2.2.0";
    static readonly string LogDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "DellGpuPowerFix");
    static readonly string LogFile = Path.Combine(LogDir, "dell-gpu-power-fix.log");
    static readonly string FlagFile = Path.Combine(LogDir, "dynamic-boost-off.flag");
    static readonly string DiagFile = Path.Combine(LogDir, "diagnose.txt");
    // autostart tasks of older versions (GpuPowerGuard <= 2.1.1 and early DellGpuPowerFix builds); removed on start
    static readonly string[] OldTaskNames = { "GpuPowerGuard", "DellGpuPowerFix" };
    static readonly string LegacyDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GpuPowerGuard");
    static readonly string Sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static bool Ru = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";
    static string T(string ru, string en) { return Ru ? ru : en; }

    static int SettleSec = 15, StuckPct = 50;
    static string NvSmi;

    // ---------------- WinAPI ----------------
    [StructLayout(LayoutKind.Sequential)]
    struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);

    static bool OnBattery()
    {
        SYSTEM_POWER_STATUS s;
        if (!GetSystemPowerStatus(out s)) return false;
        return s.ACLineStatus == 0 && s.BatteryFlag != 128;
    }

    static bool IsAdmin()
    {
        return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    }

    // ---------------- log ----------------
    static void Log(string level, string msg)
    {
        string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv) + " [" + level + "] " + msg;
        Console.WriteLine(line);
        try { File.AppendAllText(LogFile, line + "\r\n", new UTF8Encoding(false)); } catch { }
    }
    static void Info(string m) { Log("INFO", m); }
    static void Warn(string m) { Log("WARN", m); }
    static void Err(string m) { Log("ERROR", m); }

    // ---------------- processes ----------------
    static string Run(string file, string args, out int code, int timeoutSec = 120)
    {
        var enc = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = enc, StandardErrorEncoding = enc
        };
        try
        {
            using (var p = Process.Start(psi))
            {
                var err = p.StandardError.ReadToEndAsync();
                string o = p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(timeoutSec * 1000)) { try { p.Kill(); } catch { } code = -1; return o + " (timeout)"; }
                code = p.ExitCode;
                return (o + err.Result).Trim();
            }
        }
        catch (Exception e) { code = -1; return e.Message; }
    }

    // ---------------- nvidia-smi ----------------
    static string FindNvSmi()
    {
        foreach (var p in new[] {
            Path.Combine(Sys32, "nvidia-smi.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"NVIDIA Corporation\NVSMI\nvidia-smi.exe") })
            if (File.Exists(p)) return p;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            try { var p = Path.Combine(dir.Trim(), "nvidia-smi.exe"); if (File.Exists(p)) return p; } catch { }
        }
        return null;
    }

    static double Num(string s)
    {
        if (s == null) return double.NaN;
        s = s.Trim();
        if (s.EndsWith("W")) s = s.Substring(0, s.Length - 1).Trim();
        double d;
        return double.TryParse(s, NumberStyles.Float, Inv, out d) ? d : double.NaN;
    }

    // one field of the first GPU; null if the driver does not know it
    static string Field(string name)
    {
        int code;
        string o = Run(NvSmi, "--query-gpu=" + name + " --format=csv,noheader,nounits", out code, 30);
        if (code != 0) return null;
        string first = o.Split('\n')[0].Trim();
        if (first.StartsWith("Field") || first.Contains("Invalid")) return null;
        return first;
    }

    // "Current Power Limit" from nvidia-smi -q (always English, whatever the Windows language)
    static double LimitFromReport()
    {
        int code;
        string o = Run(NvSmi, "-q -d POWER", out code, 30);
        if (code != 0) return double.NaN;
        foreach (var key in new[] { "Current Power Limit", "Enforced Power Limit" })
            foreach (var ln in o.Split('\n'))
            {
                int i = ln.IndexOf(':');
                if (i < 0 || ln.Substring(0, i).Trim() != key) continue;
                double v = Num(ln.Substring(i + 1));
                if (!double.IsNaN(v)) return v;
            }
        return double.NaN;
    }

    class Power
    {
        public double Limit, Default, Max, Draw, Util; public string Reasons;
        public override string ToString()
        {
            return string.Format(Inv, T("лимит {0} Вт (штатный {1}, макс {2}), потребление {3} Вт, загрузка {4}%, причины: {5}",
                                        "limit {0} W (default {1}, max {2}), draw {3} W, load {4}%, reasons: {5}"),
                F(Limit), F(Default), F(Max), F(Draw), F(Util), Reasons);
        }
    }
    static string F(double v) { return double.IsNaN(v) ? T("н/д", "n/a") : v.ToString("0.##", Inv); }

    static Power GetPower()
    {
        var p = new Power();
        // driver 621+: power.limit = [N/A]; the real ceiling is enforced.power.limit
        p.Limit = Num(Field("enforced.power.limit"));
        if (double.IsNaN(p.Limit)) p.Limit = Num(Field("power.limit"));
        if (double.IsNaN(p.Limit)) p.Limit = LimitFromReport();
        p.Default = Num(Field("power.default_limit"));
        p.Max = Num(Field("power.max_limit"));
        p.Draw = Num(Field("power.draw"));
        p.Util = Num(Field("utilization.gpu"));
        p.Reasons = DecodeReasons(Field("clocks_event_reasons.active") ?? Field("clocks_throttle_reasons.active"));
        if (double.IsNaN(p.Limit) || double.IsNaN(p.Default))
            throw new Exception(T("драйвер не сообщает лимит мощности (лимит=", "the driver does not report the power limit (limit=")
                + F(p.Limit) + T(", штатный=", ", default=") + F(p.Default) + T("). Запустите --diagnose", "). Run --diagnose"));
        return p;
    }

    static string DecodeReasons(string hex)
    {
        if (hex == null) return F(double.NaN);
        ulong v;
        if (!ulong.TryParse(hex.Trim().Replace("0x", ""), NumberStyles.HexNumber, Inv, out v)) return hex;
        if (v == 0) return T("нет", "none");
        var names = new Dictionary<ulong, string> {
            {0x1,T("простой","idle")},{0x2,"app clocks"},{0x4,"SW power cap"},{0x8,"HW slowdown"},{0x10,"sync boost"},
            {0x20,"SW thermal"},{0x40,"HW thermal"},{0x80,"HW power brake"},{0x100,"display clock"} };
        var list = names.Where(kv => (v & kv.Key) != 0).Select(kv => kv.Value).ToList();
        return string.Join(", ", list) + " (0x" + v.ToString("X", Inv) + ")";
    }

    static bool IsStuck(Power p) { return p.Limit < p.Default * StuckPct / 100.0; }

    // ---------------- devices ----------------
    class Dev { public string Name, Id; public uint Err; public bool Disabled { get { return Err == 22; } } }

    static List<Dev> Devices(string where)
    {
        var list = new List<Dev>();
        try
        {
            using (var s = new ManagementObjectSearcher("root\\CIMV2", "SELECT Name, PNPDeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE " + where))
                foreach (ManagementObject o in s.Get())
                    list.Add(new Dev { Name = (string)o["Name"] ?? "?", Id = (string)o["PNPDeviceID"], Err = o["ConfigManagerErrorCode"] == null ? 0 : (uint)o["ConfigManagerErrorCode"] });
        }
        catch (Exception e) { Warn(T("Не удалось получить список устройств: ", "Cannot list devices: ") + e.Message); }
        return list;
    }
    // NVPCF = NVIDIA Platform Controllers and Framework (Dynamic Boost)
    static List<Dev> Nvpcf() { return Devices("Name LIKE '%NVIDIA Platform Controller%'"); }
    static List<Dev> NvidiaGpus() { return Devices("PNPClass = 'Display' AND Name LIKE '%NVIDIA%'"); }

    static bool Pnp(string verb, Dev d)
    {
        int code;
        string o = Run(Path.Combine(Sys32, "pnputil.exe"), "/" + verb + " \"" + d.Id + "\"", out code, 90);
        if (code == 0) return true;
        if (code == 3010) { Warn("pnputil " + verb + T(": нужна перезагрузка для '", ": reboot required for '") + d.Name + "'"); return true; }
        Warn("pnputil " + verb + " '" + d.Name + "' " + T("код ", "code ") + code + ": " + o.Replace("\r", " ").Replace("\n", " "));
        return false;
    }

    static void RestartDevs(string title, List<Dev> devs)
    {
        foreach (var d in devs)
        {
            Info(title + T(": перезапускаю '", ": restarting '") + d.Name + "'");
            Pnp("disable-device", d);
            Thread.Sleep(3000);
            Pnp("enable-device", d);
        }
        Thread.Sleep(SettleSec * 1000);
    }

    // Intel services that split the power budget between CPU and GPU (Intel DTT / Innovation Platform Framework)
    static readonly string[] IntelServices = { "ipfsvc", "dptftcs", "esifsvc" };

    static void RestartIntelServices()
    {
        foreach (var name in IntelServices)
        {
            try
            {
                using (var sc = new ServiceController(name))
                {
                    if (sc.Status != ServiceControllerStatus.Running) continue;
                    var deps = sc.DependentServices.Where(x => x.Status == ServiceControllerStatus.Running).Select(x => x.ServiceName).ToList();
                    Info(T("Шаг 2: перезапускаю службу ", "Step 2: restarting service ") + sc.DisplayName);
                    sc.Stop(); sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                    sc.Start(); sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                    foreach (var dn in deps) using (var ds = new ServiceController(dn)) { try { ds.Start(); } catch { } }
                }
            }
            catch (InvalidOperationException) { /* service not installed */ }
            catch (Exception e) { Warn(T("Служба ", "Service ") + name + ": " + e.Message); }
        }
    }

    // ---------------- repair ----------------
    static bool Repair()
    {
        var p = GetPower();
        if (!IsStuck(p)) { Info("OK: " + p); return true; }
        if (OnBattery())
        {
            Warn(T("Работа от батареи - урезание штатное, пропускаю. ", "On battery - the cut is normal, skipping. ") + p);
            return true;
        }
        // make sure it is not a short dip: 3 readings over ~10 s
        for (int i = 0; i < 2; i++)
        {
            Thread.Sleep(5000);
            p = GetPower();
            if (!IsStuck(p)) { Info(T("Лимит вернулся сам: ", "Limit recovered by itself: ") + p); return true; }
        }

        Warn(T("ПРОБЛЕМА: ", "PROBLEM: ") + p);
        bool boostOff = File.Exists(FlagFile);

        // step 1: NVIDIA Platform Controllers and Framework (Dynamic Boost)
        var nvpcf = Nvpcf().Where(d => !d.Disabled).ToList();
        if (!boostOff && nvpcf.Count > 0)
        {
            RestartDevs(T("Шаг 1", "Step 1"), nvpcf);
            if (Fixed("1")) return true;
        }
        else if (!boostOff) Warn(T("NVIDIA Platform Controllers and Framework не найден", "NVIDIA Platform Controllers and Framework not found"));

        // step 2: Intel DTT services + NVPCF again
        RestartIntelServices();
        Thread.Sleep(5000);
        if (!boostOff && nvpcf.Count > 0) RestartDevs(T("Шаг 2", "Step 2"), nvpcf); else Thread.Sleep(SettleSec * 1000);
        if (Fixed("2")) return true;

        // step 3: the display adapter itself (screen blinks, 3D apps may crash)
        var gpus = NvidiaGpus();
        if (gpus.Count > 0)
        {
            RestartDevs(T("Шаг 3", "Step 3"), gpus);
            if (Fixed("3")) return true;
        }

        Err(T("Автоисправление не помогло. Варианты: (1) меню -> 2 'Отключить Dynamic Boost навсегда'; " +
              "(2) отключить 'Intel Integrated Sensor Solution' и быстрый запуск Windows, сбросить контроллер (см. README); " +
              "(3) родной блок питания полной мощности, не USB-C; (4) меню -> 4 'Диагностика' и посмотреть ",
              "Auto-repair failed. Options: (1) menu -> 2 'Disable Dynamic Boost permanently'; " +
              "(2) disable 'Intel Integrated Sensor Solution' and Windows Fast Startup, reset the EC (see README); " +
              "(3) use the full-power OEM barrel charger, not USB-C; (4) menu -> 4 'Diagnostics' and check ") + DiagFile);
        return false;
    }

    static bool Fixed(string step)
    {
        var p = GetPower();
        if (!IsStuck(p)) { Info(T("Исправлено на шаге ", "Fixed at step ") + step + ": " + p); return true; }
        Warn(T("Шаг ", "Step ") + step + T(" не помог: ", " did not help: ") + p);
        return false;
    }

    // Dynamic Boost is permanently off: make sure a driver update did not turn it back on
    static void EnforceBoostOff()
    {
        if (!File.Exists(FlagFile)) return;
        foreach (var d in Nvpcf().Where(x => !x.Disabled))
        {
            Warn(T("Dynamic Boost снова включён (обновление драйвера?) - отключаю '", "Dynamic Boost is back on (driver update?) - disabling '") + d.Name + "'");
            Pnp("disable-device", d);
        }
    }

    static int BoostOff()
    {
        var list = Nvpcf();
        if (list.Count == 0) { Err(T("NVIDIA Platform Controllers and Framework не найден", "NVIDIA Platform Controllers and Framework not found")); return 1; }
        Info(T("До: ", "Before: ") + SafePower());
        foreach (var d in list.Where(x => !x.Disabled)) { Info(T("Отключаю '", "Disabling '") + d.Name + "'"); Pnp("disable-device", d); }
        File.WriteAllText(FlagFile, "Dynamic Boost off " + DateTime.Now.ToString(Inv));
        Thread.Sleep(SettleSec * 1000);
        Info(T("После: ", "After: ") + SafePower());
        Info(T("Dynamic Boost отключён навсегда. Если обновление драйвера включит его снова, пункт 1 отключит его обратно. Вернуть: меню -> 3",
               "Dynamic Boost is disabled permanently. If a driver update turns it back on, menu item 1 disables it again. To undo: menu -> 3"));
        return 0;
    }

    static int BoostOn()
    {
        try { File.Delete(FlagFile); } catch { }
        foreach (var d in Nvpcf().Where(x => x.Disabled)) { Info(T("Включаю '", "Enabling '") + d.Name + "'"); Pnp("enable-device", d); }
        Thread.Sleep(SettleSec * 1000);
        Info(T("Dynamic Boost включён. ", "Dynamic Boost is on. ") + SafePower());
        return 0;
    }

    static string SafePower() { try { return GetPower().ToString(); } catch (Exception e) { return e.Message; } }

    // ---------------- diagnostics ----------------
    static int Diagnose()
    {
        var sb = new StringBuilder();
        int code;
        sb.AppendLine("DellGpuPowerFix " + Version + " diagnose " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv));
        sb.AppendLine("State: " + SafePower());
        SYSTEM_POWER_STATUS s; GetSystemPowerStatus(out s);
        sb.AppendLine("Power: ACLineStatus=" + s.ACLineStatus + " (1=AC), battery " + s.BatteryLifePercent + "%");
        sb.AppendLine("Dynamic Boost permanently off: " + File.Exists(FlagFile));
        sb.AppendLine("\n--- devices");
        foreach (var d in Nvpcf().Concat(NvidiaGpus()).Concat(Devices("Name LIKE '%Dynamic Tuning%' OR Name LIKE '%Integrated Sensor%' OR Name LIKE '%ISS Dynamic%'")))
            sb.AppendLine(string.Format("{0} | code {1}{2} | {3}", d.Name, d.Err, d.Disabled ? " (disabled)" : "", d.Id));
        sb.AppendLine("\n--- services");
        foreach (var n in IntelServices)
            try { using (var sc = new ServiceController(n)) sb.AppendLine(n + ": " + sc.Status + " (" + sc.DisplayName + ")"); } catch { sb.AppendLine(n + ": not installed"); }
        sb.AppendLine("\n--- power scheme");
        sb.AppendLine(Run(Path.Combine(Sys32, "powercfg.exe"), "/getactivescheme", out code));
        sb.AppendLine("\n--- Dell BIOS (thermal mode etc.; empty on non-Dell)");
        try
        {
            using (var q = new ManagementObjectSearcher("root\\dcim\\sysman\\biosattributes", "SELECT * FROM EnumerationAttribute"))
                foreach (ManagementObject o in q.Get())
                {
                    object cv = o["CurrentValue"], pv = o["PossibleValue"];
                    string cur = cv is string[] ? string.Join(",", (string[])cv) : Convert.ToString(cv);
                    string pos = pv is string[] ? string.Join("/", (string[])pv) : Convert.ToString(pv);
                    sb.AppendLine(o["AttributeName"] + " = " + cur + "   [" + pos + "]");
                }
        }
        catch (Exception e) { sb.AppendLine("n/a: " + e.Message); }
        try
        {
            var p = GetPower();
            sb.AppendLine("\n--- probe nvidia-smi -pl " + F(p.Default));
            sb.AppendLine(Run(NvSmi, "-pl " + p.Default.ToString("0", Inv), out code) + " (code " + code + ")");
        }
        catch (Exception e) { sb.AppendLine("probe -pl: " + e.Message); }
        sb.AppendLine("\n--- nvidia-smi -q -d POWER,PERFORMANCE,TEMPERATURE");
        sb.AppendLine(Run(NvSmi, "-q -d POWER,PERFORMANCE,TEMPERATURE", out code));
        File.WriteAllText(DiagFile, sb.ToString().Replace("\r\n", "\n").Replace("\n", "\r\n"), new UTF8Encoding(true));
        Console.WriteLine(sb.ToString());
        Info(T("Диагностика записана в ", "Diagnostics saved to ") + DiagFile);
        return 0;
    }

    // ---------------- cleanup after older versions ----------------
    // Older versions had a background watcher started by a scheduled task. That feature is gone:
    // remove those tasks (stopping the old watcher) and keep the "Dynamic Boost off" setting.
    static void CleanupOldVersions()
    {
        var schtasks = Path.Combine(Sys32, "schtasks.exe");
        foreach (var name in OldTaskNames)
        {
            int code;
            Run(schtasks, "/Query /TN " + name, out code);
            if (code != 0) continue;
            Run(schtasks, "/End /TN " + name, out code);
            Run(schtasks, "/Delete /TN " + name + " /F", out code);
            if (code == 0) Info(T("Удалена задача автозапуска старой версии: ", "Removed the autostart task of an older version: ") + name);
            else Warn(T("Не удалось удалить задачу автозапуска ", "Cannot remove the autostart task ") + name);
        }
        try
        {
            string oldFlag = Path.Combine(LegacyDir, "dynamic-boost-off.flag");
            if (File.Exists(oldFlag) && !File.Exists(FlagFile))
            {
                File.Copy(oldFlag, FlagFile);
                Info(T("Перенесена настройка 'Dynamic Boost выключен' из ", "Migrated the 'Dynamic Boost off' setting from ") + LegacyDir);
            }
        }
        catch (Exception e) { Warn(e.Message); }
    }

    // ---------------- modes ----------------
    static int Once()
    {
        try { EnforceBoostOff(); return Repair() ? 0 : 2; }
        catch (Exception e) { Err(e.Message); return 1; }
    }

    static void WaitEnter() { Console.Write(T("\nНажмите Enter, чтобы закрыть окно...", "\nPress Enter to close this window...")); Console.ReadLine(); }

    static int Menu()
    {
        Console.WriteLine("DellGpuPowerFix " + Version + T(" - фикс бага Dell 30W (лимит мощности NVIDIA GPU)", " - Dell 30W bug fix (NVIDIA GPU power limit)"));
        Console.WriteLine(T("Сейчас: ", "Now: ") + SafePower());
        Console.WriteLine(T("Dynamic Boost выключен навсегда: ", "Dynamic Boost permanently off: ") + (File.Exists(FlagFile) ? T("да", "yes") : T("нет", "no")));
        Console.WriteLine(T("Лог: ", "Log: ") + LogFile + "\n");
        Console.WriteLine(T("  1 - проверить и вылечить", "  1 - check and repair"));
        Console.WriteLine(T("  2 - отключить Dynamic Boost навсегда (эксперимент: может убрать причину)", "  2 - disable Dynamic Boost permanently (experimental fix of the cause)"));
        Console.WriteLine(T("  3 - вернуть Dynamic Boost", "  3 - re-enable Dynamic Boost"));
        Console.WriteLine(T("  4 - диагностика", "  4 - diagnostics"));
        Console.WriteLine(T("  0 - выход", "  0 - exit"));
        Console.Write(T("\nВыбор: ", "\nChoice: "));
        string c = (Console.ReadLine() ?? "").Trim();
        Console.WriteLine();
        int code = 1;
        try
        {
            switch (c)
            {
                case "1": code = Once(); break;
                case "2": code = BoostOff(); break;
                case "3": code = BoostOn(); break;
                case "4": code = Diagnose(); break;
                default: return 0;
            }
        }
        catch (Exception e) { Err(T("Ошибка: ", "Error: ") + e.Message); }
        WaitEnter();
        return code;
    }

    static void Help()
    {
        Console.WriteLine("DellGpuPowerFix " + Version + "\n" + T(
"Фикс бага Dell 30W: возвращает лимит мощности видеокарты NVIDIA, залипший на 20-30 Вт.\n" +
"Без ключей - меню. Ключи:\n" +
"  --status       только показать лимит (без прав админа); код 0 = OK, 2 = залип\n" +
"  --once         проверить и вылечить\n" +
"  --boost-off    отключить Dynamic Boost навсегда\n" +
"  --boost-on     вернуть Dynamic Boost\n" +
"  --diagnose     собрать диагностику в diagnose.txt\n" +
"  --settle N     ожидание после перезапуска устройства, с (15)\n" +
"  --stuck-pct N  залип = лимит ниже N% штатного (50)\n" +
"  --lang en|ru   язык",
"Dell 30W bug fix: restores an NVIDIA laptop GPU power limit stuck at 20-30 W.\n" +
"No arguments - menu. Options:\n" +
"  --status       just print the limit (no admin needed); exit 0 = OK, 2 = stuck\n" +
"  --once         check and repair\n" +
"  --boost-off    disable Dynamic Boost permanently\n" +
"  --boost-on     re-enable Dynamic Boost\n" +
"  --diagnose     write diagnostics to diagnose.txt\n" +
"  --settle N     wait after a device restart, s (15)\n" +
"  --stuck-pct N  stuck = limit below N% of default (50)\n" +
"  --lang en|ru   language"));
    }

    static int Main(string[] args)
    {
        try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }
        var a = args.Select(x => x.ToLowerInvariant().TrimStart('-', '/')).ToList();
        for (int i = 0; i < a.Count - 1; i++)
        {
            int v;
            if (a[i] == "lang") Ru = a[i + 1] == "ru";
            if (!int.TryParse(a[i + 1], out v)) continue;
            if (a[i] == "settle") SettleSec = Math.Max(3, v);
            if (a[i] == "stuck-pct") StuckPct = Math.Min(95, Math.Max(10, v));
        }
        bool interactive = a.Count == 0 || (a.Count == 2 && a[0] == "lang");

        if (a.Contains("help") || a.Contains("?") || a.Contains("h")) { Help(); return 0; }

        NvSmi = FindNvSmi();

        if (a.Contains("status"))
        {
            if (NvSmi == null) { Console.WriteLine(T("nvidia-smi не найден", "nvidia-smi not found")); return 1; }
            try { var p = GetPower(); Console.WriteLine((IsStuck(p) ? T("ЗАЛИП: ", "STUCK: ") : "OK: ") + p); return IsStuck(p) ? 2 : 0; }
            catch (Exception e) { Console.WriteLine(e.Message); return 1; }
        }

        if (!IsAdmin())
        {
            try
            {
                Process.Start(new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,
                    string.Join(" ", args.Select(x => "\"" + x + "\""))) { UseShellExecute = true, Verb = "runas" });
                return 0;
            }
            catch (Win32Exception e)
            {
                Console.WriteLine(T("Нужны права администратора: ", "Administrator rights are required: ") + e.Message);
                if (interactive) WaitEnter();
                return 1;
            }
        }

        Directory.CreateDirectory(LogDir);
        try
        {
            if (File.Exists(LogFile) && new FileInfo(LogFile).Length > (1 << 20))
            { File.Copy(LogFile, LogFile + ".old", true); File.Delete(LogFile); }
        }
        catch { }
        CleanupOldVersions();

        if (NvSmi == null) { Err(T("nvidia-smi не найден (драйвер NVIDIA установлен?)", "nvidia-smi not found (is the NVIDIA driver installed?)")); if (interactive) WaitEnter(); return 1; }
        if (a.Contains("boost-off")) return BoostOff();
        if (a.Contains("boost-on")) return BoostOn();
        if (a.Contains("diagnose")) return Diagnose();
        if (a.Contains("once")) return Once();
        return Menu();
    }
}
