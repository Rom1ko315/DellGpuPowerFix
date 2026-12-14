// GpuPowerGuard - watches the NVIDIA laptop GPU power limit and un-sticks it when it gets stuck at ~20-30 W.
// No PowerShell inside: nvidia-smi, pnputil, schtasks, WMI only.
// UI language: Russian if Windows UI is Russian, English otherwise; override with --lang en|ru.
// Build: build.cmd (C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe, C# 5).
// Log: C:\ProgramData\GpuPowerGuard\gpu-power-guard.log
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
using System.Security;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;

static class GpuPowerGuard
{
    const string TaskName = "GpuPowerGuard";
    const string Version = "2.1.1";
    static readonly string LogDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GpuPowerGuard");
    static readonly string LogFile = Path.Combine(LogDir, "gpu-power-guard.log");
    static readonly string FlagFile = Path.Combine(LogDir, "dynamic-boost-off.flag");
    static readonly string DiagFile = Path.Combine(LogDir, "diagnose.txt");
    static readonly string Sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static bool Ru = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";
    static string T(string ru, string en) { return Ru ? ru : en; }

    static bool Watch;
    static int IntervalSec = 60, SettleSec = 15, StuckPct = 50;
    static string NvSmi;
    static bool LastOk;
    static DateTime LastGpuRestart = DateTime.MinValue;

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
    static List<Dev> Npcf() { return Devices("Name LIKE '%NVIDIA Platform Controller%'"); }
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

    // Intel services that split the power budget between CPU and GPU (Dynamic Tuning / Innovation Platform Framework)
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
        if (!IsStuck(p))
        {
            if (!(Watch && LastOk)) Info("OK: " + p);
            LastOk = true;
            return true;
        }
        if (OnBattery())
        {
            if (!Watch || LastOk) Warn(T("Работа от батареи - урезание штатное, пропускаю. ", "On battery - the cut is normal, skipping. ") + p);
            LastOk = false;
            return true;
        }
        // make sure it is not a short dip: 3 readings over ~10 s
        for (int i = 0; i < 2; i++)
        {
            Thread.Sleep(5000);
            p = GetPower();
            if (!IsStuck(p)) { Info(T("Лимит вернулся сам: ", "Limit recovered by itself: ") + p); LastOk = true; return true; }
        }

        LastOk = false;
        Warn(T("ПРОБЛЕМА: ", "PROBLEM: ") + p);
        bool boostOff = File.Exists(FlagFile);

        // step 1: NVIDIA Platform Controllers and Framework (Dynamic Boost)
        var npcf = Npcf().Where(d => !d.Disabled).ToList();
        if (!boostOff && npcf.Count > 0)
        {
            RestartDevs(T("Шаг 1", "Step 1"), npcf);
            if (Fixed("1")) return true;
        }
        else if (!boostOff) Warn(T("NVIDIA Platform Controllers and Framework не найден", "NVIDIA Platform Controllers and Framework not found"));

        // step 2: Intel Dynamic Tuning services + NPCF again
        RestartIntelServices();
        Thread.Sleep(5000);
        if (!boostOff && npcf.Count > 0) RestartDevs(T("Шаг 2", "Step 2"), npcf); else Thread.Sleep(SettleSec * 1000);
        if (Fixed("2")) return true;

        // step 3: the display adapter itself (screen blinks, 3D apps may crash)
        var gpus = NvidiaGpus();
        if (gpus.Count > 0)
        {
            var cur = GetPower();
            if (Watch && (DateTime.Now - LastGpuRestart).TotalMinutes < 60)
                Warn(T("Шаг 3 пропущен: видеоадаптер уже перезапускался меньше часа назад",
                       "Step 3 skipped: the display adapter was restarted less than an hour ago"));
            else if (Watch && !double.IsNaN(cur.Util) && cur.Util > 15)
                Warn(T("Шаг 3 пропущен: видеокарта занята (", "Step 3 skipped: the GPU is busy (") + F(cur.Util)
                     + T("%), не роняю программы", "%), not crashing your apps"));
            else
            {
                LastGpuRestart = DateTime.Now;
                RestartDevs(T("Шаг 3", "Step 3"), gpus);
                if (Fixed("3")) return true;
            }
        }

        Err(T("Автоисправление не помогло. Варианты: (1) меню -> 5 'Отключить Dynamic Boost навсегда'; " +
              "(2) BIOS -> тепловой режим Optimized/Ultra Performance, не Quiet/Cool; (3) родной блок питания полной мощности, не USB-C; " +
              "(4) меню -> 7 'Диагностика' и посмотреть ",
              "Auto-repair failed. Options: (1) menu -> 5 'Disable Dynamic Boost permanently'; " +
              "(2) BIOS -> thermal mode Optimized/Ultra Performance, not Quiet/Cool; (3) use the full-power OEM barrel charger, not USB-C; " +
              "(4) menu -> 7 'Diagnostics' and check ") + DiagFile);
        return false;
    }

    static bool Fixed(string step)
    {
        var p = GetPower();
        if (!IsStuck(p)) { Info(T("Исправлено на шаге ", "Fixed at step ") + step + ": " + p); LastOk = true; return true; }
        Warn(T("Шаг ", "Step ") + step + T(" не помог: ", " did not help: ") + p);
        return false;
    }

    // Dynamic Boost is permanently off: make sure a driver update did not turn it back on
    static void EnforceBoostOff()
    {
        if (!File.Exists(FlagFile)) return;
        foreach (var d in Npcf().Where(x => !x.Disabled))
        {
            Warn(T("Dynamic Boost снова включён (обновление драйвера?) - отключаю '", "Dynamic Boost is back on (driver update?) - disabling '") + d.Name + "'");
            Pnp("disable-device", d);
        }
    }

    static int BoostOff()
    {
        var list = Npcf();
        if (list.Count == 0) { Err(T("NVIDIA Platform Controllers and Framework не найден", "NVIDIA Platform Controllers and Framework not found")); return 1; }
        Info(T("До: ", "Before: ") + SafePower());
        foreach (var d in list.Where(x => !x.Disabled)) { Info(T("Отключаю '", "Disabling '") + d.Name + "'"); Pnp("disable-device", d); }
        File.WriteAllText(FlagFile, "Dynamic Boost off " + DateTime.Now.ToString(Inv));
        Thread.Sleep(SettleSec * 1000);
        Info(T("После: ", "After: ") + SafePower());
        Info(T("Dynamic Boost отключён навсегда. Режим наблюдения (автозапуск) будет держать его выключенным. Вернуть: меню -> 6",
               "Dynamic Boost is disabled permanently. Watch mode (autostart) keeps it off. To undo: menu -> 6"));
        return 0;
    }

    static int BoostOn()
    {
        try { File.Delete(FlagFile); } catch { }
        foreach (var d in Npcf().Where(x => x.Disabled)) { Info(T("Включаю '", "Enabling '") + d.Name + "'"); Pnp("enable-device", d); }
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
        sb.AppendLine("GpuPowerGuard " + Version + " diagnose " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv));
        sb.AppendLine("State: " + SafePower());
        SYSTEM_POWER_STATUS s; GetSystemPowerStatus(out s);
        sb.AppendLine("Power: ACLineStatus=" + s.ACLineStatus + " (1=AC), battery " + s.BatteryLifePercent + "%");
        sb.AppendLine("Dynamic Boost permanently off: " + File.Exists(FlagFile));
        sb.AppendLine("\n--- devices");
        foreach (var d in Npcf().Concat(NvidiaGpus()).Concat(Devices("Name LIKE '%Dynamic Tuning%'")))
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

    // ---------------- autostart ----------------
    static int Schtasks(string args) { int code; string o = Run(Path.Combine(Sys32, "schtasks.exe"), args, out code); if (code != 0) Warn("schtasks: " + o); return code; }

    static int InstallTask(string extraArgs)
    {
        string exe = Process.GetCurrentProcess().MainModule.FileName;
        string dest = Path.Combine(LogDir, "GpuPowerGuard.exe");
        int dummy;
        Run(Path.Combine(Sys32, "schtasks.exe"), "/End /TN " + TaskName, out dummy);
        if (!string.Equals(Path.GetFullPath(exe), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
        {
            Exception last = null;
            for (int i = 0; i < 10; i++)
            {
                try { File.Copy(exe, dest, true); last = null; break; } catch (Exception e) { last = e; Thread.Sleep(1000); }
            }
            if (last != null) { Err(T("Не удалось скопировать exe в ", "Cannot copy the exe to ") + dest + ": " + last.Message); return 1; }
        }
        string xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
"  <RegistrationInfo><Description>GpuPowerGuard: keeps the NVIDIA GPU power limit from getting stuck</Description></RegistrationInfo>\r\n" +
"  <Triggers><BootTrigger><Enabled>true</Enabled><Delay>PT30S</Delay></BootTrigger></Triggers>\r\n" +
"  <Principals><Principal id=\"Author\"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
"  <Settings>\r\n" +
"    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
"    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
"    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
"    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
"    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>\r\n" +
"    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
"    <RestartOnFailure><Interval>PT1M</Interval><Count>3</Count></RestartOnFailure>\r\n" +
"  </Settings>\r\n" +
"  <Actions Context=\"Author\"><Exec><Command>" + SecurityElement.Escape(dest) + "</Command><Arguments>" + SecurityElement.Escape(("--watch " + extraArgs).Trim()) + "</Arguments></Exec></Actions>\r\n" +
"</Task>\r\n";
        string xmlPath = Path.Combine(LogDir, "task.xml");
        File.WriteAllText(xmlPath, xml, Encoding.Unicode);
        if (Schtasks("/Create /TN " + TaskName + " /XML \"" + xmlPath + "\" /F") != 0) { Err(T("Не удалось создать задачу", "Cannot create the scheduled task")); return 1; }
        Schtasks("/Run /TN " + TaskName);
        Info(T("Автозапуск включён: задача '", "Autostart enabled: task '") + TaskName + T("' запущена, exe скопирован в ", "' is running, exe copied to ") + dest);
        return 0;
    }

    static int RemoveTask()
    {
        int c;
        Run(Path.Combine(Sys32, "schtasks.exe"), "/End /TN " + TaskName, out c);
        Run(Path.Combine(Sys32, "schtasks.exe"), "/Delete /TN " + TaskName + " /F", out c);
        Info(c == 0 ? T("Автозапуск убран", "Autostart removed") : T("Задачи автозапуска не было", "There was no autostart task"));
        return 0;
    }

    // ---------------- modes ----------------
    static int Once()
    {
        try { EnforceBoostOff(); return Repair() ? 0 : 2; }
        catch (Exception e) { Err(e.Message); return 1; }
    }

    static int RunWatch(bool fromMenu)
    {
        Watch = true;
        bool created;
        Mutex m;
        // the autostart copy runs as SYSTEM and owns this mutex; an admin user may get "access denied"
        // when opening it - that also means "another watcher is already running"
        try { m = new Mutex(true, @"Global\GpuPowerGuardWatch", out created); }
        catch (UnauthorizedAccessException) { m = null; created = false; }
        catch (WaitHandleCannotBeOpenedException) { m = null; created = false; }
        if (!created)
        {
            if (m != null) m.Dispose();
            if (!fromMenu)
            {
                Info(T("Наблюдение уже запущено в другом процессе (автозапуск?) - второе не запускаю",
                       "Watch mode is already running in another process (autostart?) - not starting a second one"));
                return 0;
            }
            Console.WriteLine(T("Наблюдение уже идёт в фоне (автозапуск). Показываю его лог в реальном времени, Enter - выход.\n",
                                "Watch mode is already running in the background (autostart). Showing its log live, press Enter to exit.\n"));
            TailLog();
            return 0;
        }
        using (m)
        {
            Info(T("Режим наблюдения запущен (", "Watch mode started (") + Version + T("), проверка каждые ", "), checking every ") + IntervalSec + T(" с", " s"));
            while (true)
            {
                bool ok = false;
                try { EnforceBoostOff(); ok = Repair(); } catch (Exception e) { Err(e.Message); }
                if (ok) Thread.Sleep(IntervalSec * 1000);
                else { Warn(T("Пауза 10 минут перед следующей попыткой", "Waiting 10 minutes before the next attempt")); Thread.Sleep(600 * 1000); }
            }
        }
    }

    // print the last lines of the log, then follow new lines until Enter
    static void TailLog()
    {
        long pos = 0;
        try
        {
            if (File.Exists(LogFile))
            {
                var lines = ReadShared(LogFile, 0, out pos).Replace("﻿", "").Split('\n');
                foreach (var l in lines.Skip(Math.Max(0, lines.Length - 15)))
                    if (l.Trim().Length > 0) Console.WriteLine(l.TrimEnd('\r'));
            }
        }
        catch (Exception e) { Console.WriteLine(e.Message); }
        while (true)
        {
            try { if (Console.KeyAvailable && Console.ReadKey(true).Key == ConsoleKey.Enter) return; }
            catch { Console.ReadLine(); return; }
            Thread.Sleep(1000);
            try { string add = ReadShared(LogFile, pos, out pos); if (add.Length > 0) Console.Write(add.Replace("\r\n", "\n").Replace("\n", Environment.NewLine)); }
            catch { }
        }
    }

    static string ReadShared(string path, long from, out long end)
    {
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (fs.Length < from) from = 0; // log was rotated
            fs.Seek(from, SeekOrigin.Begin);
            var bytes = new byte[fs.Length - from];
            int n = 0;
            while (n < bytes.Length) { int r = fs.Read(bytes, n, bytes.Length - n); if (r <= 0) break; n += r; }
            end = from + n;
            return new UTF8Encoding(false).GetString(bytes, 0, n);
        }
    }

    static void WaitEnter() { Console.Write(T("\nНажмите Enter, чтобы закрыть окно...", "\nPress Enter to close this window...")); Console.ReadLine(); }

    static int Menu(string langArg)
    {
        Console.WriteLine("GpuPowerGuard " + Version + T(" - лимит мощности NVIDIA GPU", " - NVIDIA GPU power limit guard"));
        Console.WriteLine(T("Сейчас: ", "Now: ") + SafePower());
        Console.WriteLine(T("Dynamic Boost выключен навсегда: ", "Dynamic Boost permanently off: ") + (File.Exists(FlagFile) ? T("да", "yes") : T("нет", "no")));
        Console.WriteLine(T("Лог: ", "Log: ") + LogFile + "\n");
        Console.WriteLine(T("  1 - проверить и вылечить сейчас", "  1 - check and repair now"));
        Console.WriteLine(T("  2 - наблюдать в этом окне", "  2 - watch in this window"));
        Console.WriteLine(T("  3 - включить автозапуск (следит всегда, в фоне)", "  3 - enable autostart (always watching in the background)"));
        Console.WriteLine(T("  4 - убрать автозапуск", "  4 - remove autostart"));
        Console.WriteLine(T("  5 - отключить Dynamic Boost навсегда (лимит больше не будет плавать)", "  5 - disable Dynamic Boost permanently (experimental fix of the cause)"));
        Console.WriteLine(T("  6 - вернуть Dynamic Boost", "  6 - re-enable Dynamic Boost"));
        Console.WriteLine(T("  7 - диагностика", "  7 - diagnostics"));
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
                case "2": return RunWatch(true); // returns only after Enter in the live log view
                case "3": code = InstallTask(langArg); break;
                case "4": code = RemoveTask(); break;
                case "5": code = BoostOff(); break;
                case "6": code = BoostOn(); break;
                case "7": code = Diagnose(); break;
                default: return 0;
            }
        }
        catch (Exception e) { Err(T("Ошибка: ", "Error: ") + e.Message); }
        WaitEnter();
        return code;
    }

    static void Help()
    {
        Console.WriteLine("GpuPowerGuard " + Version + "\n" + T(
"Без ключей - меню. Ключи:\n" +
"  --status       только показать лимит (без прав админа); код 0 = OK, 2 = залип\n" +
"  --once         проверить и вылечить\n" +
"  --watch        наблюдать постоянно\n" +
"  --install      автозапуск при старте Windows\n" +
"  --remove       убрать автозапуск\n" +
"  --boost-off    отключить Dynamic Boost навсегда\n" +
"  --boost-on     вернуть Dynamic Boost\n" +
"  --diagnose     собрать диагностику в diagnose.txt\n" +
"  --interval N   период проверки в --watch, с (60)\n" +
"  --settle N     ожидание после перезапуска устройства, с (15)\n" +
"  --stuck-pct N  залип = лимит ниже N% штатного (50)\n" +
"  --lang en|ru   язык",
"No arguments - menu. Options:\n" +
"  --status       just print the limit (no admin needed); exit 0 = OK, 2 = stuck\n" +
"  --once         check and repair\n" +
"  --watch        watch continuously\n" +
"  --install      autostart with Windows\n" +
"  --remove       remove autostart\n" +
"  --boost-off    disable Dynamic Boost permanently\n" +
"  --boost-on     re-enable Dynamic Boost\n" +
"  --diagnose     write diagnostics to diagnose.txt\n" +
"  --interval N   check period in --watch, s (60)\n" +
"  --settle N     wait after a device restart, s (15)\n" +
"  --stuck-pct N  stuck = limit below N% of default (50)\n" +
"  --lang en|ru   language"));
    }

    static int Main(string[] args)
    {
        try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }
        var a = args.Select(x => x.ToLowerInvariant().TrimStart('-', '/')).ToList();
        string langArg = "";
        for (int i = 0; i < a.Count - 1; i++)
        {
            int v;
            if (a[i] == "lang") { Ru = a[i + 1] == "ru"; langArg = "--lang " + (Ru ? "ru" : "en"); }
            if (!int.TryParse(a[i + 1], out v)) continue;
            if (a[i] == "interval") IntervalSec = Math.Max(10, v);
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

        if (a.Contains("remove")) return RemoveTask();
        if (a.Contains("install")) return InstallTask(langArg);
        if (NvSmi == null) { Err(T("nvidia-smi не найден (драйвер NVIDIA установлен?)", "nvidia-smi not found (is the NVIDIA driver installed?)")); if (interactive) WaitEnter(); return 1; }
        if (a.Contains("boost-off")) return BoostOff();
        if (a.Contains("boost-on")) return BoostOn();
        if (a.Contains("diagnose")) return Diagnose();
        if (a.Contains("watch")) return RunWatch(false);
        if (a.Contains("once")) return Once();
        return Menu(langArg);
    }
}
