using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using Microsoft.Win32;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Collectors
{
    // Live latency test (LOCAL only, separate button). Measures LATENCY, not load -
    // it catches "everything idle but slow" cases that resource graphs miss.
    //   Resources : CPU %, disk queue, RAM free (sampled over a short window)
    //   Latencies : registry read / file open / process launch micro-benchmarks
    // Baselines are heuristic; a healthy machine reads ~1x, a filtered/hung one balloons.
    public class LatencyBenchmark
    {
        // Heuristic baselines for a healthy machine (ms for the fixed workload below)
        private const double RegBaselineMs  = 60;
        private const double FileBaselineMs = 150;
        private const double ProcBaselineMs = 450;   // 5 launches

        private const int ResourceSamples = 10;      // 10 x 500ms = ~5s window

        public LatencyTest Run()
        {
            var t = new LatencyTest
            {
                WasRun = true,
                Resources = new List<PerfItem>(),
                Latencies = new List<PerfItem>(),
                CpuLoad   = new List<PerfItem>()
            };

            // Idle resource sample + latency benches FIRST (before we heat the CPU),
            // then the active all-core load test LAST so it can't skew the others.
            try { SampleResources(t); }   catch (Exception ex) { Logger.Log("Latency.Resources: " + ex.Message); }
            try { BenchRegistry(t); }     catch (Exception ex) { Logger.Log("Latency.Registry: " + ex.Message); }
            try { BenchFiles(t); }        catch (Exception ex) { Logger.Log("Latency.Files: " + ex.Message); }
            try { BenchProcess(t); }      catch (Exception ex) { Logger.Log("Latency.Process: " + ex.Message); }
            try { BenchCpuLoad(t, 30); }  catch (Exception ex) { Logger.Log("Latency.CpuLoad: " + ex.Message); }

            Logger.Log("LatencyBenchmark done");
            return t;
        }

        // ── Resource sampling ─────────────────────────────────────────────────
        private void SampleResources(LatencyTest t)
        {
            double cpuMax = 0, cpuSum = 0;
            double dqMax = 0, dqSum = 0;
            int n = 0;

            PerformanceCounter cpu = null, disk = null;
            try { cpu  = new PerformanceCounter("Processor", "% Processor Time", "_Total"); cpu.NextValue(); } catch { }
            try { disk = new PerformanceCounter("PhysicalDisk", "Avg. Disk Queue Length", "_Total"); disk.NextValue(); } catch { }

            for (int i = 0; i < ResourceSamples; i++)
            {
                System.Threading.Thread.Sleep(500);
                double c = 0, d = 0;
                try { if (cpu  != null) c = cpu.NextValue(); } catch { }
                try { if (disk != null) d = disk.NextValue(); } catch { }
                cpuSum += c; if (c > cpuMax) cpuMax = c;
                dqSum  += d; if (d > dqMax) dqMax = d;
                n++;
            }
            if (cpu  != null) cpu.Dispose();
            if (disk != null) disk.Dispose();

            if (n > 0)
            {
                t.Resources.Add(new PerfItem
                {
                    Name = "CPU load",
                    Value = "avg " + Math.Round(cpuSum / n) + "%, peak " + Math.Round(cpuMax) + "%",
                    Level = cpuMax > 90 ? "bad" : (cpuSum / n > 70 ? "warn" : "ok")
                });
                t.Resources.Add(new PerfItem
                {
                    Name = "Disk queue",
                    Value = "avg " + Round1(dqSum / n) + ", peak " + Round1(dqMax),
                    Level = dqMax > 5 ? "bad" : (dqMax > 2 ? "warn" : "ok")
                });
            }

            // RAM free (one WMI read)
            try
            {
                using (var q = new ManagementObjectSearcher(
                    "SELECT TotalVisibleMemorySize, FreePhysicalMemory FROM Win32_OperatingSystem"))
                foreach (ManagementObject o in q.Get())
                {
                    double tot = Convert.ToDouble(o["TotalVisibleMemorySize"]);
                    double fr  = Convert.ToDouble(o["FreePhysicalMemory"]);
                    double pct = tot > 0 ? fr / tot * 100 : 0;
                    t.Resources.Add(new PerfItem
                    {
                        Name = "RAM free",
                        Value = Round1(fr / 1024.0 / 1024.0) + " GB (" + Math.Round(pct) + "%)",
                        Level = pct < 8 ? "bad" : (pct < 15 ? "warn" : "ok")
                    });
                }
            }
            catch { }
        }

        // ── Active CPU load test (throttle check) ─────────────────────────────
        // Loads every logical core to ~100% for N seconds and watches the effective
        // clock via "% Processor Performance". The DURATION-based Event 37 verdict is
        // ambiguous (firmware always reports a power-limit budget); this is the only
        // way to know if the limit actually caps speed:
        //   peak >> base  => turbo works, limit is cosmetic
        //   stuck ~base   => firmware really caps it
        //   droops        => thermal/power throttle under sustained load
        private static double _cpuSink;   // keeps the JIT from optimising the burn away

        private void BenchCpuLoad(LatencyTest t, int seconds)
        {
            double baseMhz = 0;
            try
            {
                using (var q = new ManagementObjectSearcher("SELECT MaxClockSpeed FROM Win32_Processor"))
                foreach (ManagementObject o in q.Get()) { baseMhz = Convert.ToDouble(o["MaxClockSpeed"]); break; }
            }
            catch { }
            t.CpuBaseMhz = baseMhz;

            int n = Environment.ProcessorCount; if (n < 1) n = 1;
            DateTime until = DateTime.UtcNow.AddSeconds(seconds);

            var threads = new List<System.Threading.Thread>();
            for (int i = 0; i < n; i++)
            {
                var th = new System.Threading.Thread(delegate()
                {
                    double x = 0; long k = 0;
                    while (DateTime.UtcNow < until)
                    {
                        x += Math.Sqrt((k % 100000) + 1); k++;
                        if (x > 1e17) x = 0;
                    }
                    _cpuSink += x;
                });
                th.IsBackground = true;
                threads.Add(th); th.Start();
            }

            // Let the clocks ramp, then sample "% Processor Performance" once a second.
            // The .NET PerformanceCounter API can't see the "Processor Information" set,
            // and this class's ProcessorFrequency field is cached/fixed on modern CPUs -
            // but PercentProcessorPerformance IS live (idle ~100%, turbo >110%). We turn
            // that into an effective MHz against the base clock.
            // Sample effective clock (% of base) AND actual utilization (% processor time)
            // together. Utilization tells us whether the load test really saturated the CPU -
            // if it didn't (busy machine, memory thrashing, servicing), the clock reading is
            // meaningless and must NOT be turned into a throttle verdict.
            var samples = new List<double>();   // perf, % of base
            var utils = new List<double>();     // % processor time
            System.Threading.Thread.Sleep(1500);
            while (DateTime.UtcNow < until)
            {
                double perf, util;
                if (SampleCurrent(out perf, out util))
                {
                    if (perf > 0) samples.Add(perf);
                    utils.Add(util);
                }
                System.Threading.Thread.Sleep(1000);
            }
            foreach (var th in threads) { try { th.Join(3000); } catch { } }

            if (baseMhz <= 0 || samples.Count == 0)
            {
                t.CpuLoad.Add(new PerfItem
                {
                    Name = "CPU under load",
                    Value = "could not measure frequency (counter unavailable)",
                    Level = "warn",
                    Source = "WMI Win32_PerfFormattedData_Counters_ProcessorInformation"
                });
                return;
            }

            double peakPct = 0; foreach (double s in samples) if (s > peakPct) peakPct = s;
            int from = samples.Count * 2 / 3; double sum = 0; int c = 0;
            for (int i = from; i < samples.Count; i++) { sum += samples[i]; c++; }
            double sustPct = c > 0 ? sum / c : peakPct;
            double peakMhz = baseMhz * peakPct / 100.0;
            double sustMhz = baseMhz * sustPct / 100.0;

            // Utilization actually reached over the same (last-third) window.
            int fromU = utils.Count * 2 / 3; double usum = 0; int uc = 0;
            for (int i = fromU; i < utils.Count; i++) { usum += utils[i]; uc++; }
            double sustUtil = uc > 0 ? usum / uc : 0;

            t.CpuBaseMhz = baseMhz;
            t.CpuPeakMhz = peakMhz;
            t.CpuSustainedMhz = sustMhz;
            t.CpuLoadPct = sustUtil;
            t.CpuTestRun = true;

            // Guard: if the CPU never got near full load (~85%+), the clocks are not a valid
            // throttle signal - report inconclusive instead of a misleading number/verdict.
            if (sustUtil < 85.0)
            {
                t.CpuLoadInconclusive = true;
                t.CpuReachedTurbo = false;
                t.CpuDrooped = false;
                t.CpuLoad.Add(new PerfItem
                {
                    Name = "CPU under load",
                    Value = "inconclusive - load test reached only " + Math.Round(sustUtil) + "% CPU (needs ~100%); " +
                            "measured base " + Math.Round(baseMhz) + " MHz, peak " + Math.Round(peakMhz) + " MHz. " +
                            "Machine was busy with other work (e.g. updates / low free RAM) - retry when idle.",
                    Level = "warn",
                    Source = "All-core load " + seconds + "s · WMI ProcessorInformation PercentProcessorPerformance + PercentProcessorTime"
                });
                return;
            }

            t.CpuReachedTurbo = peakMhz >= baseMhz * 1.10;    // >10% over base = turbo engaged
            t.CpuDrooped = sustMhz < peakMhz * 0.92;          // >8% drop under sustained load

            // Raw measurements only - no "held steady"/"drooped" verdict. Level is UI colour.
            string lvl = (t.CpuReachedTurbo && !t.CpuDrooped) ? "ok" : (t.CpuDrooped ? "warn" : "ok");
            t.CpuLoad.Add(new PerfItem
            {
                Name = "CPU under load",
                Value = "base " + Math.Round(baseMhz) + " MHz, peak " + Math.Round(peakMhz) + " MHz (" +
                        Math.Round(peakPct) + "% of base), sustained " + Math.Round(sustMhz) + " MHz, at " +
                        Math.Round(sustUtil) + "% load",
                Level = lvl,
                Source = "All-core load " + seconds + "s · WMI ProcessorInformation.PercentProcessorPerformance × base clock"
            });
        }

        // Live "% Processor Performance" (frequency as % of base; ~100% at base, >110% in
        // turbo) AND "% Processor Time" (actual utilization) for _Total, in one query.
        private static bool SampleCurrent(out double perfPct, out double utilPct)
        {
            perfPct = 0; utilPct = 0;
            try
            {
                using (var q = new ManagementObjectSearcher(
                    "SELECT PercentProcessorPerformance, PercentProcessorTime FROM Win32_PerfFormattedData_Counters_ProcessorInformation WHERE Name='_Total'"))
                foreach (ManagementObject o in q.Get())
                {
                    object p = o["PercentProcessorPerformance"];
                    object u = o["PercentProcessorTime"];
                    if (p != null) perfPct = Convert.ToDouble(p);
                    if (u != null) utilPct = Convert.ToDouble(u);
                    return true;
                }
            }
            catch { }
            return false;
        }

        // ── Registry read latency ─────────────────────────────────────────────
        private void BenchRegistry(LatencyTest t)
        {
            var sw = Stopwatch.StartNew();
            int reads = 0;
            using (RegistryKey k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            {
                if (k != null)
                {
                    string[] names = k.GetValueNames();
                    for (int pass = 0; pass < 250; pass++)
                        foreach (string nm in names) { object v = k.GetValue(nm); reads++; }
                }
            }
            sw.Stop();
            AddLatency(t, "Registry read", sw.Elapsed.TotalMilliseconds, RegBaselineMs,
                reads + " reads");
        }

        // ── File open latency ─────────────────────────────────────────────────
        private void BenchFiles(LatencyTest t)
        {
            string dir = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string[] files = Directory.GetFiles(dir, "*.dll");
            int max = Math.Min(files.Length, 200);

            var sw = Stopwatch.StartNew();
            int opened = 0;
            byte[] buf = new byte[512];
            for (int i = 0; i < max; i++)
            {
                try
                {
                    using (var fs = new FileStream(files[i], FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    { fs.Read(buf, 0, buf.Length); opened++; }
                }
                catch { }
            }
            sw.Stop();
            AddLatency(t, "File open", sw.Elapsed.TotalMilliseconds, FileBaselineMs,
                opened + " files");
        }

        // ── Process launch latency ────────────────────────────────────────────
        // The strongest "apps open slowly" proxy - catches AV/filter hooks on
        // process creation, which idle CPU/disk graphs never show.
        private void BenchProcess(LatencyTest t)
        {
            string cmd = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            const int launches = 5;

            var sw = Stopwatch.StartNew();
            int ok = 0;
            for (int i = 0; i < launches; i++)
            {
                try
                {
                    var psi = new ProcessStartInfo(cmd, "/c exit")
                    { UseShellExecute = false, CreateNoWindow = true };
                    using (Process p = Process.Start(psi)) { p.WaitForExit(5000); ok++; }
                }
                catch { }
            }
            sw.Stop();
            double perLaunch = ok > 0 ? sw.Elapsed.TotalMilliseconds / ok : 0;
            AddLatency(t, "Process launch", sw.Elapsed.TotalMilliseconds, ProcBaselineMs,
                Math.Round(perLaunch) + " ms/launch");
        }

        // ── Shared classification ─────────────────────────────────────────────
        private static void AddLatency(LatencyTest t, string name, double ms, double baseline, string detail)
        {
            double ratio = baseline > 0 ? ms / baseline : 1;
            string lvl = ratio >= 3 ? "bad" : (ratio >= 1.6 ? "warn" : "ok");
            t.Latencies.Add(new PerfItem
            {
                Name = name,
                Value = Round1(ratio) + "x (" + Math.Round(ms) + " ms, " + detail + ")",
                Level = lvl
            });
        }

        private static string Round1(double v)
        {
            return Math.Round(v, 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
