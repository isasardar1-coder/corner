// Checks for Corner's sleep and energy model and for Plan. Run tests\run.ps1: it compiles this file together with
// src\*.cs into a console program and prints PASS or FAIL for each check. Not part of Corner.exe.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Corner;

namespace CornerTests
{
    static class Program
    {
        static int fails;
        static void Check(string what, bool ok, string detail = "")
        {
            if (!ok) fails++;
            Console.WriteLine((ok ? "  PASS  " : "  FAIL  ") + what + (detail != "" ? "   [" + detail + "]" : ""));
        }
        static string C(DateTime t) { return t.ToString("HH:mm"); }
        static string Z(Zone z) { return z == null ? "none" : C(z.From) + "-" + C(z.To); }
        static TimeSpan T(int h, int m) { return new TimeSpan(h, m, 0); }

        static void Describe(string name, EnergyDay e)
        {
            Console.WriteLine("  " + name + ": wake " + C(e.Wake) + " bed " + C(e.Bed) + " groggy<" + C(e.GroggyUntil) + " peak1 " + Z(e.Peak1) + " dip " + Z(e.Dip) + " peak2 " + Z(e.Peak2)
                + " debt " + e.DebtHours.ToString("0.00") + "h  E@10=" + e.At(e.Wake.Date.AddHours(10)).ToString("0.000") + " E@14.5=" + e.At(e.Wake.Date.AddHours(14.5)).ToString("0.000") + " E@19=" + e.At(e.Wake.Date.AddHours(19)).ToString("0.000"));
        }

        static List<Night> Repeat(TimeSpan asleep, TimeSpan woke, int nights, DateTime day)
        {
            var list = new List<Night>();
            for (int i = nights - 1; i >= 0; i--) list.Add(SleepLog.Build(asleep, woke, day.AddDays(-i)));
            return list;
        }

        static TaskItem Task(string title, string energy, int minutes, string kind = null)
        {
            return new TaskItem { Id = Guid.NewGuid().ToString("N"), Title = title, Energy = energy, Minutes = minutes, Kind = kind };
        }

        static double PeakShare(EnergyDay e, DateTime a, int minutes)
        {
            Func<Zone, double> overlap = z => z == null ? 0 : Math.Max(0, (Min(z.To, a.AddMinutes(minutes)) - Max(z.From, a)).TotalMinutes) / minutes;
            return overlap(e.Peak1) + overlap(e.Peak2);
        }
        static string ZoneOf(EnergyDay e, DateTime a, int minutes)
        {
            Func<Zone, double> overlap = z => z == null ? 0 : Math.Max(0, (Min(z.To, a.AddMinutes(minutes)) - Max(z.From, a)).TotalMinutes) / minutes;
            double p = PeakShare(e, a, minutes), d = overlap(e.Dip);
            string s = p >= 0.5 ? "peak" : d >= 0.5 ? "dip" : a.AddMinutes(minutes) <= e.GroggyUntil.AddMinutes(4) ? "groggy" : "between";
            return s + " (" + (int)Math.Round(p * 100) + "% peak, " + (int)Math.Round(d * 100) + "% dip)";
        }
        static DateTime Min(DateTime a, DateTime b) { return a < b ? a : b; }
        static DateTime Max(DateTime a, DateTime b) { return a > b ? a : b; }

        static void PrintPlan(EnergyDay e, List<PlanItem> plan)
        {
            foreach (var it in plan.OrderBy(x => x.Placed ? 0 : 1).ThenBy(x => x.Start))
                Console.WriteLine("    " + (it.Placed ? C(it.Start) + "-" + C(it.Start.AddMinutes(it.Minutes)) : "  -- no room") + "  " + (it.Level ?? "unset").PadRight(7) + (it.Physical ? "phys " : "     ") + it.Title.PadRight(28) + (it.Placed ? ZoneOf(e, it.Start, it.Minutes) + "  avgE=" + AvgE(e, it).ToString("0.000") : ""));
        }
        static double AvgE(EnergyDay e, PlanItem it)
        {
            double s = 0; int n = 0;
            for (var t = it.Start; t < it.Start.AddMinutes(it.Minutes); t = t.AddMinutes(5)) { s += e.At(t); n++; }
            return s / n;
        }

        // ------------------------------------------------------------------ simulated sleepers, for the sleep-need estimate

        static double Gauss(Random r) { return Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble()); }

        /// A made-up person whose true need is known. A night they wake from by themselves lasts about that long, longer when recent
        /// nights were short (`rebound` hours per hour) and shorter after a late bedtime; on the other days an alarm at about the same
        /// clock time ends it first. `alarmDays`: share of days with an alarm. `marked`: share of nights where the check-in said which.
        /// Scores drop by `perHour` points for every hour recent sleep falls short of the need.
        static void Sleeper(Random rng, DateTime day, double trueNeed, int days, double alarmDays, double alarmAt, double marked, double perHour, out List<Night> nights, out List<Feedback.Entry> checks, double looseAlarm = 0.3)
        {
            nights = new List<Night>(); checks = new List<Feedback.Entry>(); var lens = new List<double>();
            double rebound = 0.2 + 1.6 * rng.NextDouble(), spread = 0.4 + 0.55 * rng.NextDouble(), late = 0.6 * rng.NextDouble();
            double bedMean = alarmAt - trueNeed - 0.2 + 1.7 * rng.NextDouble(), bedSd = 0.4 + 0.6 * rng.NextDouble();
            for (int i = days - 1; i >= 0; i--)
            {
                double bed = bedMean + bedSd * Gauss(rng), sum = 0, w = 0;
                for (int j = 1; j <= Math.Min(14, lens.Count); j++) { double q = Math.Exp(-j / 4.0); sum += q * lens[lens.Count - j]; w += q; }
                double recent = w > 0 ? sum / w : trueNeed - 0.5;
                double len = trueNeed + rebound * Math.Max(0, Math.Min(2, trueNeed - recent)) - late * (bed - bedMean) + spread * Gauss(rng); int by = Night.Self;
                if (rng.NextDouble() < alarmDays) { double cut = alarmAt + looseAlarm * Gauss(rng) - bed; if (cut < len) { len = cut; by = Night.Woken; } }
                len = Math.Max(3.5, Math.Min(11.5, len)); lens.Add(len);
                var from = day.AddDays(-i).AddMinutes(Math.Round(bed * 60)); var n = Night.Make(from, from.AddMinutes(Math.Round(len * 60)), false);
                if (n.WokeAt.Date != day.AddDays(-i)) continue;
                if (rng.NextDouble() < marked) n.WokeBy = by;
                nights.Add(n);
                int k = lens.Count - 1; double felt = k < 2 ? len : 0.5 * lens[k] + 0.3 * lens[k - 1] + 0.2 * lens[k - 2];
                for (int c = 0; c < 3; c++)
                {
                    double t = 1 + rng.NextDouble() * 13;
                    double usual = 7.2 + 1.3 * Math.Cos(2 * Math.PI * (t - 3) / 12) - 0.08 * t; // a morning peak, an afternoon dip, an evening rise
                    checks.Add(new Feedback.Entry { At = n.WokeAt.AddHours(t), Score = (int)Math.Max(1, Math.Min(10, Math.Round(usual - perHour * Math.Max(0, trueNeed - felt) + Gauss(rng)))), Predicted = 0.5, SinceWake = t });
                }
            }
        }

        static void Sim()
        {
            var day = new DateTime(2026, 11, 21); var now = day.AddHours(23); const int People = 200;
            Console.WriteLine("Sleep-need estimate on made-up sleepers (" + People + " each, needs spread around 8h12). miss = average distance of the figure from the truth; range = how often the likely range holds it (80% is right).");
            Action<string, double, double, double, double> run = (name, alarmDays, marked, perHour, loose) =>
            {
                foreach (int days in new[] { 14, 30, 60 })
                {
                    int ready = 0, far = 0, hold = 0; double miss = 0, eight = 0, width = 0;
                    for (int seed = 1; seed <= People; seed++)
                    {
                        List<Night> n; List<Feedback.Entry> c; var rng = new Random(seed * 131); double trueNeed = Math.Max(6.3, Math.Min(9.9, 8.2 + 0.75 * Gauss(rng)));
                        Sleeper(rng, day, trueNeed, days, alarmDays, 5.5 + 3 * rng.NextDouble(), marked, perHour, out n, out c, loose);
                        var r = NeedEstimate.Build(n, c, now); double t = Math.Max(NeedEstimate.Floor, trueNeed), e = Math.Abs(r.Need - t);
                        miss += e; eight += Math.Abs(EnergyModel.DefaultNeed - t); width += r.High - r.Low; if (r.Low - 0.01 <= t && t <= r.High + 0.01) hold++;
                        if (r.Ready) { ready++; if (e > 0.75) far++; }
                    }
                    Console.WriteLine("  " + (name + ", " + days + " days").PadRight(52) + " miss " + (miss / People * 60).ToString("0").PadLeft(2) + " min (always 8h: " + (eight / People * 60).ToString("0") + "), range " + hold * 100 / People + "%, " + (width / People * 60).ToString("0") + " min wide, suggested " + ready * 100 / People + "%, of those off by >45 min " + (ready > 0 ? far * 100 / ready : 0) + "%");
                }
            };
            run("alarm 5 days in 7, marked", 5 / 7.0, 1, 0, 0.3);
            run("alarm 5 days in 7, not marked", 5 / 7.0, 0, 0, 0.3);
            run("alarm every day, marked", 1, 1, 0, 0.3);
            run("alarm every day, not marked", 1, 0, 0, 0.3);
            run("up at about the same time every day, not marked", 1, 0, 0, 0.8);
            run("never an alarm, marked", 0, 1, 0, 0.3);
            run("never an alarm, not marked", 0, 0, 0, 0.3);
            run("alarm 5 days in 7, half marked, scores follow", 5 / 7.0, 0.5, 1.2, 0.3);
        }

        static void Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "sim") { Sim(); return; }
            if (args.Length > 0 && args[0] == "seed")
            {   // fills the data folder (CORNER_DATA) with 40 days of a made-up sleeper who needs 7h30, to render the suggestion
                List<Night> n; List<Feedback.Entry> c;
                Sleeper(new Random(7), DateTime.Today, 7.5, 40, 5 / 7.0, 7, 1, 1.2, out n, out c);
                foreach (var x in n) SleepLog.Record(x);
                var lines = new List<string> { "time,score,predicted,hours_since_wake,active_min_today,active_min_session" };
                lines.AddRange(c.Where(x => x.At <= DateTime.Today.AddHours(15)).Select(x => x.At.ToString("yyyy-MM-ddTHH:mm") + "," + x.Score + ",0.500," + x.SinceWake.ToString("0.00", CultureInfo.InvariantCulture) + ",0,0"));
                System.IO.File.WriteAllLines(System.IO.Path.Combine(Environment.GetEnvironmentVariable("CORNER_DATA"), "checkins.csv"), lines);
                Console.WriteLine(NeedEstimate.Build(n, c, DateTime.Today.AddHours(15)).Note);
                return;
            }
            var day = new DateTime(2026, 11, 21);
            double need = 8;

            // ------------------------------------------------------------------ 1. curve from last night
            Console.WriteLine("== 1. Energy curve from last night's sleep");
            var normal = EnergyModel.Build(Repeat(T(23, 0), T(7, 0), 14, day), need, day);
            Describe("8h x14        ", normal);
            double dipMid = normal.Dip == null ? 0 : (normal.Dip.From.TimeOfDay.TotalHours + normal.Dip.To.TimeOfDay.TotalHours) / 2;
            Check("normal night: dip centred near 14:30", normal.Dip != null && Math.Abs(dipMid - 14.5) <= 0.5, "centre " + dipMid.ToString("0.00"));
            Check("normal night: no debt", normal.DebtHours < 0.01);
            Check("normal night: groggy -> peak1 -> dip -> peak2 in order", normal.Peak1 != null && normal.Peak2 != null && normal.Dip != null && normal.GroggyUntil <= normal.Peak1.From && normal.Peak1.To < normal.Dip.From && normal.Dip.To < normal.Peak2.From);

            var ns = Repeat(T(23, 0), T(7, 0), 13, day.AddDays(-1)); ns.Add(SleepLog.Build(T(2, 0), T(7, 0), day));
            var shortNight = EnergyModel.Build(ns, need, day);
            Describe("5h last night ", shortNight);
            Check("short night lowers the whole curve", Enumerable.Range(0, Math.Min(normal.Samples.Length, shortNight.Samples.Length)).All(i => shortNight.Samples[i] <= normal.Samples[i] + 1e-9));
            Check("short night: debt = 3h", Math.Abs(shortNight.DebtHours - 3) < 0.01, shortNight.DebtHours.ToString("0.00"));

            var nl = Repeat(T(23, 0), T(7, 0), 13, day.AddDays(-1)); nl.Add(SleepLog.Build(T(22, 0), T(8, 0), day));
            Describe("10h last night", EnergyModel.Build(nl, need, day));

            var nv = Repeat(T(23, 0), T(7, 0), 13, day.AddDays(-1)); nv.Add(SleepLog.Build(T(4, 0), T(7, 0), day));
            var veryShort = EnergyModel.Build(nv, need, day);
            Describe("3h last night ", veryShort);
            Check("3h night is lower than 5h night at 10:00", veryShort.At(day.AddHours(10)) < shortNight.At(day.AddHours(10)) - 0.005, veryShort.At(day.AddHours(10)).ToString("0.000") + " vs " + shortNight.At(day.AddHours(10)).ToString("0.000"));

            var sp = Repeat(T(23, 0), T(7, 0), 13, day.AddDays(-1));
            var split = SleepLog.BuildSplit(new[] { T(23, 30), T(5, 15) }, new[] { T(4, 30), T(7, 0) }, day);
            sp.Add(split);
            var es = EnergyModel.Build(sp, need, day);
            Describe("split 6h45    ", es);
            Check("split night totals 6h45", Math.Abs(split.Hours - 6.75) < 1e-9, split.Hours.ToString("0.000"));
            Check("split night: curve starts at 07:00", es.Wake == day.AddHours(7));
            var one = Repeat(T(23, 0), T(7, 0), 13, day.AddDays(-1)); one.Add(SleepLog.Build(T(0, 15), T(7, 0), day));
            var eo = EnergyModel.Build(one, need, day);
            Check("split costs a little vs. same sleep in one piece", es.At(day.AddHours(10)) < eo.At(day.AddHours(10)) && eo.At(day.AddHours(10)) - es.At(day.AddHours(10)) < 0.03, (eo.At(day.AddHours(10)) - es.At(day.AddHours(10))).ToString("0.0000"));
            var three = SleepLog.BuildSplit(new[] { T(22, 0), T(0, 15), T(5, 10) }, new[] { T(23, 30), T(4, 30), T(7, 30) }, day);
            Check("three periods, first ends before midnight: 1h30 + 4h15 + 2h20", three != null && Math.Abs(three.Hours - (1.5 + 4.25 + 2 + 20 / 60.0)) < 1e-9 && three.AsleepAt == day.AddDays(-1).AddHours(22), three == null ? "null" : three.Hours.ToString("0.000"));

            var lw = Repeat(T(23, 0), T(7, 0), 13, day.AddDays(-1)); lw.Add(SleepLog.Build(T(1, 0), T(9, 0), day));
            var late = EnergyModel.Build(lw, need, day);
            Describe("woke 09:00    ", late);
            Check("waking 2h late moves the dip about 1h later", late.Dip != null && Math.Abs((late.Dip.From - normal.Dip.From).TotalHours - 1) < 0.5, late.Dip == null ? "no dip" : (late.Dip.From - normal.Dip.From).TotalHours.ToString("0.00"));

            Console.WriteLine("  -- sweep of single-night patterns (14 nights each)");
            foreach (var p in new[] { new[] { 21, 0, 5, 0 }, new[] { 22, 0, 6, 0 }, new[] { 0, 0, 8, 0 }, new[] { 1, 0, 9, 0 }, new[] { 2, 0, 10, 0 }, new[] { 3, 0, 11, 0 }, new[] { 0, 30, 6, 30 }, new[] { 1, 0, 6, 0 }, new[] { 23, 0, 9, 0 } })
            {
                var e = EnergyModel.Build(Repeat(T(p[0], p[1]), T(p[2], p[3]), 14, day), need, day);
                Describe(p[0].ToString("00") + ":" + p[1].ToString("00") + "-" + p[2].ToString("00") + ":" + p[3].ToString("00") + "   ", e);
                Check("   zones present and ordered", e.Peak1 != null && e.Dip != null && e.Peak2 != null && e.Peak1.To <= e.Dip.From && e.Dip.To <= e.Peak2.From && e.Peak1.From >= e.Wake);
            }

            // zones once the check-in tuning is active: corrections with bumps must not make the zones vanish
            Console.WriteLine("  -- with a tuning correction added to the curve");
            var bumps = new Dictionary<string, Func<double, double>>
            {
                { "early lift, then low (0.5h +, 1.6h -)", t => 0.08 * Math.Exp(-(t - 0.5) * (t - 0.5) / 1.1) - 0.10 * Math.Exp(-(t - 1.6) * (t - 1.6) / 1.1) },
                { "sharper morning, flatter evening    ", t => 0.12 * Math.Exp(-(t - 2.2) * (t - 2.2) / 1.1) - 0.08 * Math.Exp(-(t - 12) * (t - 12) / 1.1) },
                { "late-evening bump (15h +)           ", t => 0.10 * Math.Exp(-(t - 15) * (t - 15) / 1.1) - 0.06 * Math.Exp(-(t - 13.5) * (t - 13.5) / 1.1) },
                { "ripple                              ", t => 0.05 * Math.Sin(t * 2.4) },
            };
            foreach (var b in bumps)
            {
                var e = EnergyModel.Build(Repeat(T(23, 0), T(7, 0), 14, day), need, day, b.Value);
                Describe(b.Key, e);
                Check("   tuned curve keeps peak, dip (12:30-16:30) and second peak", e.Peak1 != null && e.Dip != null && e.Peak2 != null && e.Dip.From.TimeOfDay.TotalHours >= 12.5 && e.Dip.To.TimeOfDay.TotalHours <= 16.5 && e.Peak1.To <= e.Dip.From && e.Dip.To <= e.Peak2.From);
            }

            // the check-ins may also move a peak or the dip in time (EnergyModel.Reshape), by 90 minutes at the most
            Console.WriteLine("  -- check-ins that put the afternoon top earlier");
            {
                var tmNights = Repeat(T(23, 0), T(7, 0), 14, day);
                Func<EnergyDay, int, int, int> tmTop = (tmE, tmA, tmB) => { int tmK = tmA; for (int tmI = tmA; tmI <= tmB; tmI++) if (tmE.Samples[tmI] > tmE.Samples[tmK]) tmK = tmI; return tmK; };
                Func<EnergyDay, int> tmLow = tmE => { int tmK = 24; for (int tmI = 24; tmI < tmE.Samples.Length - 24; tmI++) if (tmE.Samples[tmI] < tmE.Samples[tmK]) tmK = tmI; return tmK; };
                Func<EnergyDay, int, int, int> tmHumps = (tmE, tmA, tmB) => { int tmC = 0; for (int tmI = tmA + 1; tmI < tmB; tmI++) if (tmE.Samples[tmI] > tmE.Samples[tmI - 1] + 1e-12 && tmE.Samples[tmI] >= tmE.Samples[tmI + 1]) tmC++; return tmC; };
                Func<EnergyDay, double> tmStep = tmE => Enumerable.Range(1, tmE.Samples.Length - 1).Max(tmI => Math.Abs(tmE.Samples[tmI] - tmE.Samples[tmI - 1]));
                int tmEnd = normal.Samples.Length - 1, tmDip0 = tmLow(normal), tmTop0 = tmTop(normal, tmDip0, tmEnd);

                Func<double, double> tmEarly = t => 0.08 * Math.Exp(-(t - 9.5) * (t - 9.5) / 3) - 0.10 * Math.Exp(-(t - 13) * (t - 13) / 3);
                var tmE1 = EnergyModel.Build(tmNights, need, day, tmEarly);
                Describe("fresher at 16:30, flatter at 20:00   ", tmE1);
                int tmDip1 = tmLow(tmE1), tmTop1 = tmTop(tmE1, tmDip1, tmEnd);
                double tmMoved = (tmTop1 - tmTop0) * 5;
                Check("the afternoon top moves earlier, by 90 minutes at the most", tmMoved <= -15 && tmMoved >= -90, C(normal.TimeAt(tmTop0)) + " -> " + C(tmE1.TimeAt(tmTop1)));
                Check("...and its peak zone starts earlier with it", tmE1.Peak2 != null && tmE1.Peak2.From < normal.Peak2.From, Z(normal.Peak2) + " -> " + Z(tmE1.Peak2));
                Check("...its height is what the check-ins say for that moment", Math.Abs(tmE1.Samples[tmTop1] - (normal.Samples[tmTop1] + tmEarly(tmTop1 * 5 / 60.0))) < 1e-9, tmE1.Samples[tmTop1].ToString("0.000"));
                Check("the curve stays one even hump on each side of the dip, with no jump", tmHumps(tmE1, 0, tmDip1) == 1 && tmHumps(tmE1, tmDip1, tmEnd) == 1 && tmStep(tmE1) <= tmStep(normal) * 1.5 + 0.003,
                    tmHumps(tmE1, 0, tmDip1) + " + " + tmHumps(tmE1, tmDip1, tmEnd) + " humps, largest step " + tmStep(tmE1).ToString("0.000") + " (plain " + tmStep(normal).ToString("0.000") + ")");
                Check("zones stay in order: peak, dip, peak", tmE1.Peak1 != null && tmE1.Dip != null && tmE1.Peak1.To <= tmE1.Dip.From && tmE1.Dip.To <= tmE1.Peak2.From);

                var tmE2 = EnergyModel.Build(tmNights, need, day, t => 0.05);
                Check("check-ins that only say \"higher all day\" move nothing in time", Z(tmE2.Peak1) == Z(normal.Peak1) && Z(tmE2.Dip) == Z(normal.Dip) && Z(tmE2.Peak2) == Z(normal.Peak2) && tmTop(tmE2, tmDip0, tmEnd) == tmTop0, Z(tmE2.Peak1) + " / " + Z(tmE2.Dip) + " / " + Z(tmE2.Peak2));
                Check("...and lift the whole curve by that much", Enumerable.Range(0, tmEnd + 1).All(tmI => Math.Abs(tmE2.Samples[tmI] - normal.Samples[tmI] - 0.05) < 1e-9));

                // scores that tilt the afternoon hump hard towards its start (the dip is left alone): read moment by moment,
                // the best of the afternoon is more than three hours before the model's top
                var tmE3 = EnergyModel.Build(tmNights, need, day, t => t < 8 ? 0 : Math.Max(-0.15, Math.Min(0.15, -0.06 * (t - 10.5))));
                int tmDip3 = tmE3.Dip == null ? tmDip0 : (int)Math.Round((tmE3.Dip.From - tmE3.Wake).TotalMinutes / 5); // (the evening ends lower than the dip here, so the dip is taken from its zone)
                int tmTop3 = tmTop(tmE3, tmDip3, tmEnd);
                Check("check-ins asking for a move of hours: the top goes 90 minutes and no further", (tmTop0 - tmTop3) * 5 == 90 && tmE3.Dip != null && tmE3.Peak2 != null && tmE3.Dip.To <= tmE3.Peak2.From && tmHumps(tmE3, tmDip3, tmEnd) == 1,
                    C(normal.TimeAt(tmTop0)) + " -> " + C(tmE3.TimeAt(tmTop3)) + ", zones " + Z(tmE3.Dip) + " / " + Z(tmE3.Peak2));
                Check("the untuned figure kept with each check-in does not move with the tuning", Enumerable.Range(0, tmEnd + 1).All(tmI => tmE1.Raw[tmI] == normal.Raw[tmI]));
            }

            // ------------------------------------------------------------------ 2. debt
            Console.WriteLine("== 2. Sleep debt");
            SleepLog.Load();
            // your own log (a copy of sleep.json), on the day of its latest night; the debt is added up again here, straight from the file's times
            var realNights = SleepLog.Data.Nights.ToList(); // kept: the nap checks further down write their own nights over the copy
            var realDay = SleepLog.Latest != null ? SleepLog.Latest.WokeAt.Date : day;
            var real = EnergyModel.Build(SleepLog.Data.Nights, need, realDay);
            if (real != null)
            {
                Describe("real sleep.json", real);
                var window = SleepLog.Data.Nights.Where(x => x.WokeAt.Date > realDay.AddDays(-14) && x.WokeAt.Date <= realDay).ToList();
                double measured = window.Sum(x => need
                    - (x.Periods != null && x.Periods.Count > 1 ? x.Periods.Sum(p => (Night.P(p.Woke) - Night.P(p.Asleep)).TotalHours) : (x.WokeAt - x.AsleepAt).TotalHours)
                    - (x.Naps ?? new List<SleepSpan>()).Sum(p => (Night.P(p.Woke) - Night.P(p.Asleep)).TotalHours));
                // unlogged nights count as an average logged night (today's naps left out of the average), once 3 nights are logged
                double todayNaps = real.Naps.Sum(x => x.Hours);
                double guessed = window.Count >= 3 && window.Count < 14 ? (14 - window.Count) * (measured + todayNaps) / window.Count : 0;
                double hand = Math.Max(0, measured + guessed);
                Check("real data: debt matches an independent sum of the file", Math.Abs(real.DebtHours - hand) < 0.01, real.DebtHours.ToString("0.000") + " vs " + hand.ToString("0.000"));
                Console.WriteLine("  nights logged in window: " + window.Count + " of 14; measured " + measured.ToString("0.00") + "h + estimated " + guessed.ToString("0.00") + "h");
            }
            var d14 = EnergyModel.Build(Repeat(T(0, 0), T(7, 0), 20, day), need, day);
            Check("14 x 7h = 14h debt (older nights ignored)", Math.Abs(d14.DebtHours - 14) < 0.01, d14.DebtHours.ToString("0.00"));
            var mix = Repeat(T(0, 0), T(7, 0), 7, day.AddDays(-7)); mix.AddRange(Repeat(T(22, 0), T(7, 0), 7, day));
            var dm = EnergyModel.Build(mix, need, day);
            Check("7 x 7h then 7 x 9h = 0 debt", Math.Abs(dm.DebtHours) < 0.01, dm.DebtHours.ToString("0.00"));
            var d7 = EnergyModel.Build(Repeat(T(23, 30), T(7, 0), 14, day), need, day); // 14 x 7h30 = 7h debt
            Check("more debt -> lower energy at 10:00 and deeper dip", Math.Abs(d7.DebtHours - 7) < 0.01 && d14.At(day.AddHours(10)) < d7.At(day.AddHours(10)) && d14.At(day.AddHours(14.5)) < d7.At(day.AddHours(14.5)), d7.At(day.AddHours(10)).ToString("0.000") + " -> " + d14.At(day.AddHours(10)).ToString("0.000"));
            var d9 = EnergyModel.Build(Repeat(T(23, 0), T(7, 0), 14, day), 9, day);
            Check("need 9h with 8h nights x14 = 14h debt", Math.Abs(d9.DebtHours - 14) < 0.01, d9.DebtHours.ToString("0.00"));

            // nights that were never logged count as an average logged night
            var half = EnergyModel.Build(Repeat(T(0, 0), T(7, 0), 7, day), need, day);
            Check("7 nights of 7h logged, 7 not logged = 14h (7h measured + 7h estimated)", Math.Abs(half.DebtHours - 14) < 0.01 && Math.Abs(half.DebtEstimate - 7) < 0.01 && half.DebtLogged == 7, half.DebtHours.ToString("0.00") + ", estimate " + half.DebtEstimate.ToString("0.00"));
            Check("...and the curve is the same as with all 14 logged", Math.Abs(half.At(day.AddHours(10)) - d14.At(day.AddHours(10))) < 1e-9);
            var uneven = new List<Night> { SleepLog.Build(T(2, 0), T(7, 0), day.AddDays(-6)), SleepLog.Build(T(23, 0), T(7, 0), day.AddDays(-3)), SleepLog.Build(T(0, 0), T(7, 0), day.AddDays(-1)), SleepLog.Build(T(23, 0), T(7, 0), day) };
            var un = EnergyModel.Build(uneven, need, day); // shortfalls 3, 0, 1, 0: average 1h a night
            Check("4 logged (3h, 0, 1h, 0 short), 10 not logged = 4h + 10 x 1h = 14h", Math.Abs(un.DebtHours - 14) < 0.01, un.DebtHours.ToString("0.00"));
            var gaps = new List<Night> { SleepLog.Build(T(1, 0), T(7, 0), day.AddDays(-5)), SleepLog.Build(T(1, 0), T(7, 0), day) };
            var two = EnergyModel.Build(gaps, need, day);
            Check("only 2 nights logged: too few to estimate, debt = 4h measured", Math.Abs(two.DebtHours - 4) < 0.01 && two.DebtEstimate == 0, two.DebtHours.ToString("0.00"));
            var over = EnergyModel.Build(Repeat(T(22, 0), T(7, 0), 5, day), need, day);
            Check("5 nights of 9h logged, 9 not logged: no debt, never below zero", over.DebtHours == 0, over.DebtHours.ToString("0.00"));
            var napGap = Repeat(T(0, 0), T(7, 0), 7, day); var napGap2 = Repeat(T(0, 0), T(7, 0), 7, day);
            napGap2[6].Naps = new List<SleepSpan> { SleepSpan.Make(day.AddHours(14.5), day.AddHours(14.5).AddMinutes(30)) };
            double dropGap = EnergyModel.Build(napGap, need, day).DebtHours - EnergyModel.Build(napGap2, need, day).DebtHours;
            Check("with unlogged nights, a 30-minute nap still pays back exactly 30 minutes", Math.Abs(dropGap - 0.5) < 1e-6, (dropGap * 60).ToString("0.0") + " min");
            Console.WriteLine("  today not logged, 3 x 6h before: debt = " + EnergyModel.Build(Repeat(T(1, 0), T(7, 0), 3, day.AddDays(-1)), need, day).DebtHours.ToString("0.00") + "h (6h measured + 11 nights estimated at 2h)");

            // ------------------------------------------------------------------ 3. naps
            Console.WriteLine("== 3. Naps");
            Func<List<Night>> baseNights = () => { var l = Repeat(T(23, 0), T(7, 0), 13, day.AddDays(-1)); l.Add(SleepLog.BuildSplit(new[] { T(23, 30), T(5, 15) }, new[] { T(4, 30), T(7, 0) }, day)); return l; };
            var b0 = baseNights(); var e0 = EnergyModel.Build(b0, need, day);
            var b1 = baseNights(); b1[b1.Count - 1].Naps = new List<SleepSpan> { SleepSpan.Make(day.AddHours(14.5), day.AddHours(14.5).AddMinutes(25)) };
            var e1 = EnergyModel.Build(b1, need, day);
            Describe("no nap        ", e0); Describe("nap 14:30 25m ", e1);
            Check("nap: debt drops by exactly the nap length", Math.Abs((e0.DebtHours - e1.DebtHours) - 25 / 60.0) < 1e-6, (e0.DebtHours - e1.DebtHours).ToString("0.000"));
            Check("nap: curve before the nap is unchanged", Enumerable.Range(0, (int)(7.5 * 12)).All(i => Math.Abs(e0.Samples[i] - e1.Samples[i]) < 1e-12), "max change " + Enumerable.Range(0, (int)(7.5 * 12)).Max(i => Math.Abs(e0.Samples[i] - e1.Samples[i])).ToString("0.0000"));
            Check("nap: afternoon lifts afterwards (15:30, 16:30, 18:00)", new[] { 15.5, 16.5, 18 }.All(h => e1.At(day.AddHours(h)) > e0.At(day.AddHours(h)) + 0.01), string.Join(" ", new[] { 15.0, 15.5, 16.5, 18, 21 }.Select(h => h + ":" + (e1.At(day.AddHours(h)) - e0.At(day.AddHours(h))).ToString("+0.000;-0.000"))));
            Check("nap: short groggy stretch right at waking, gone in 20 min", e1.At(day.AddHours(14.5).AddMinutes(25)) - e0.At(day.AddHours(14.5).AddMinutes(25)) < e1.At(day.AddHours(14.5).AddMinutes(45)) - e0.At(day.AddHours(14.5).AddMinutes(45)));
            Check("nap before 16:00: bedtime not pushed", e1.BedPush == 0 && e1.Bed == e0.Bed);
            Check("nap: peak and dip zones stay where they were", Z(e0.Peak1) == Z(e1.Peak1) && Z(e0.Dip) == Z(e1.Dip) && Z(e0.Peak2) == Z(e1.Peak2), Z(e1.Peak1) + " / " + Z(e1.Dip) + " / " + Z(e1.Peak2));

            var b2 = baseNights(); b2[b2.Count - 1].Naps = new List<SleepSpan> { SleepSpan.Make(day.AddHours(17), day.AddHours(17).AddMinutes(40)) };
            var e2 = EnergyModel.Build(b2, need, day);
            Describe("nap 17:00 40m ", e2);
            Check("late nap pushes bedtime 60 min and says so", Math.Abs(e2.BedPush - 60) < 1e-6 && (e2.Bed - e0.Bed).TotalMinutes == 60 && e2.Summary(day.AddHours(18)).Contains("late nap"), e2.Summary(day.AddHours(18)));
            Check("long nap: heavier grogginess than a short one", (e2.At(day.AddHours(17).AddMinutes(40)) - e0.At(day.AddHours(17).AddMinutes(40))) < (e1.At(day.AddHours(14.5).AddMinutes(25)) - e0.At(day.AddHours(14.5).AddMinutes(25))));

            Func<double, double, double> push = (fromH, mins) => { var b = baseNights(); b[b.Count - 1].Naps = new List<SleepSpan> { SleepSpan.Make(day.AddHours(fromH), day.AddHours(fromH).AddMinutes(mins)) }; return EnergyModel.Build(b, need, day).BedPush; };
            Console.WriteLine("  bed push: nap 15:30-15:55 " + push(15.5, 25) + " min, 15:30-16:05 " + push(15.5, 35) + " min, 15:45-16:15 " + push(15.75, 30) + " min, 16:00-16:30 " + push(16, 30) + " min");
            Check("a nap that only just crosses 16:00 pushes bedtime only a little", push(15.5, 35) <= 10, push(15.5, 35) + " min");

            var b4 = baseNights(); b4[b4.Count - 1].Naps = new List<SleepSpan> { SleepSpan.Make(day.AddHours(14.5), day.AddHours(14.5).AddMinutes(25)), SleepSpan.Make(day.AddHours(14.5), day.AddHours(14.5).AddMinutes(25)), SleepSpan.Make(day.AddHours(14.6), day.AddHours(14.5).AddMinutes(25)) };
            var e4 = EnergyModel.Build(b4, need, day);
            Check("a nap already in the file twice is counted once in debt", Math.Abs((e0.DebtHours - e4.DebtHours) - 25 / 60.0) < 1e-6, "debt drop " + ((e0.DebtHours - e4.DebtHours) * 60).ToString("0") + " min");
            Check("a nap already in the file twice lifts once", Math.Abs(e4.At(day.AddHours(16)) - e1.At(day.AddHours(16))) < 1e-9, (e4.At(day.AddHours(16)) - e1.At(day.AddHours(16))).ToString("+0.000"));

            SleepLog.Data = new SleepData { Nights = baseNights() };
            bool a1 = SleepLog.AddNap(day, day.AddHours(14.5), day.AddHours(14.5).AddMinutes(25));
            bool a2 = SleepLog.AddNap(day, day.AddHours(14.6), day.AddHours(14.6).AddMinutes(25));
            Check("AddNap refuses a nap that overlaps one already logged", a1 && !a2, "first " + a1 + ", overlapping " + a2);
            bool a3 = SleepLog.AddNap(day, day.AddHours(6.5), day.AddHours(6.9));
            Check("AddNap refuses a nap inside the main sleep", !a3, "" + a3);
            bool a6 = SleepLog.AddNap(day, day.AddHours(16.5), day.AddHours(16.5).AddMinutes(20));
            Check("AddNap accepts a second, separate nap", a6 && SleepLog.ForDay(day).NapSpans.Count == 2);

            SleepLog.Data = new SleepData { Nights = Repeat(T(23, 0), T(7, 0), 3, day.AddDays(-1)) };
            bool a5 = SleepLog.AddNap(day, day.AddHours(13), day.AddHours(13).AddMinutes(20));
            var e5 = EnergyModel.Build(SleepLog.Data.Nights, need, day);
            Check("nap on a skipped morning still counts today", a5 && e5.Naps.Count == 1);

            // ------------------------------------------------------------------ 4. planner
            Console.WriteLine("== 4. Plan by effort");
            Func<List<TaskItem>> mk = () => new List<TaskItem>
            {
                Task("Tidy desk", null, 0), Task("Anki insertion", "low", 20), Task("Review animation", "medium", 30), Task("Emails", "low", 30),
                Task("Write concept 14", "high", 45), Task("Deep reading", "high", 60), Task("Workout", "high", 20, "physical"), Task("Admin forms", "low", 30), Task("Slides", "medium", 45)
            };
            var en = normal;
            var plan = Planner.Plan(mk(), en, null, en.Wake);
            Console.WriteLine("  free day, planned at wake (" + C(en.Wake) + "); zones " + Z(en.Peak1) + " / " + Z(en.Dip) + " / " + Z(en.Peak2) + ", groggy until " + C(en.GroggyUntil));
            PrintPlan(en, plan);
            Check("everything placed", plan.All(x => x.Placed));
            Check("no two tasks overlap", !plan.Where(x => x.Placed).Any(a => plan.Where(x => x.Placed && x != a).Any(b => a.Start < b.Start.AddMinutes(b.Minutes) && b.Start < a.Start.AddMinutes(a.Minutes))));
            // the planner works in 5-minute steps, so a zone edge can be up to a minute or two off the step
            Check("high mental tasks are fully on a peak", plan.Where(x => x.Level == "high" && !x.Physical).All(x => PeakShare(en, x.Start, x.Minutes) > 0.97));
            Check("no high task inside the groggy stretch", plan.Where(x => x.Level == "high" && !x.Physical).All(x => x.Start >= en.GroggyUntil.AddMinutes(-2.5)));
            Check("low tasks are in the groggy stretch or the dip, never on a peak", plan.Where(x => x.Level == "low").All(x => !ZoneOf(en, x.Start, x.Minutes).StartsWith("peak")));
            Check("physical task 16:00-20:00", plan.Where(x => x.Physical).All(x => x.Start.Hour >= 16 && x.Start.AddMinutes(x.Minutes) <= day.AddHours(20)));
            double hi = plan.Where(x => x.Level == "high" && !x.Physical).Average(x => AvgE(en, x)), me = plan.Where(x => x.Level == "medium").Average(x => AvgE(en, x)), lo = plan.Where(x => x.Level == "low").Average(x => AvgE(en, x));
            Check("average energy under tasks: high > medium > low", hi > me && me > lo, hi.ToString("0.000") + " / " + me.ToString("0.000") + " / " + lo.ToString("0.000"));

            // planning later in the day: from now on, never before now or past bedtime
            foreach (var at in new[] { day.AddHours(14), day.AddHours(18.5), en.Bed.AddMinutes(-80) })
            {
                var p2 = Planner.Plan(mk(), en, null, at);
                Console.WriteLine("  planned at " + at.ToString("HH:mm") + " (bed " + en.Bed.ToString("HH:mm") + ")");
                PrintPlan(en, p2);
                Check("planned at " + at.ToString("HH:mm") + ": something placed, nothing before now or past bed",
                    p2.Any(x => x.Placed) && p2.Where(x => x.Placed).All(x => x.Start >= at && x.Start.AddMinutes(x.Minutes) <= en.Bed));
            }

            if (real != null)
            {
                var mine = new List<TaskItem> { Task("Essay", "high", 90), Task("VO in 11 Labs", "medium", 30), Task("Emails", "low", 20), Task("Tidy desk", null, 0) };
                var p3 = Planner.Plan(mine, real, null, real.Wake.AddMinutes(20));
                Console.WriteLine("  real night, planned 20 min after waking; zones " + Z(real.Peak1) + " / " + Z(real.Dip) + " / " + Z(real.Peak2) + ", groggy until " + C(real.GroggyUntil));
                PrintPlan(real, p3);
                Check("Writing (90m high) sits fully on the morning peak", PeakShare(real, p3[0].Start, 90) > 0.97, ZoneOf(real, p3[0].Start, 90) + ", peak is " + (int)(real.Peak1.To - real.Peak1.From).TotalMinutes + " min");
            }

            // the seeded routine chain from the brief: voice-over -> transcript -> studio first, then Writing on the peak
            var rs = new List<Routine>
            {
                new Routine { Id = "r1", Title = "Voice-over", Minutes = 20, Energy = "low", Prefer = "early" }, new Routine { Id = "r2", Title = "Transcript", Minutes = 2, Energy = "low", After = "r1" },
                new Routine { Id = "r3", Title = "Studio start", Minutes = 15, Energy = "medium", After = "r2" }, new Routine { Id = "r5", Title = "Essay", Minutes = 90, Energy = "high" },
                new Routine { Id = "r6", Title = "Workout", Minutes = 20, Energy = "high", Kind = "physical" }, new Routine { Id = "r7", Title = "YouTube Watch Later", Minutes = 20, Energy = "medium", Prefer = "dip" },
            };
            var rt = rs.Select(r => new TaskItem { Id = Guid.NewGuid().ToString("N"), Title = r.Title, Energy = r.Energy, Minutes = r.Minutes, Kind = r.Kind, Routine = r.Id, RoutineDay = "2026-11-21" }).ToList();
            var p4 = Planner.Plan(rt, en, rs, en.Wake);
            Console.WriteLine("  seeded routines, free day, planned at wake");
            PrintPlan(en, p4);
            Func<string, PlanItem> by = id => p4.First(x => x.Routine == id);
            Check("routine chain first, in order, then Writing fully on the peak, YouTube in the dip", by("r1").Start < by("r2").Start && by("r2").Start < by("r3").Start && by("r3").Start < by("r5").Start && PeakShare(en, by("r5").Start, 90) > 0.97 && ZoneOf(en, by("r7").Start, 20).StartsWith("dip"));

            var tasks = mk();
            var first = Planner.Plan(tasks, e0, null, e0.Wake);
            foreach (var it in first.Where(x => x.Placed)) { var t = tasks.First(x => x.Id == it.Id); t.SetDue(it.Start, true); t.Planned = true; }
            var nowNap = day.AddHours(13);
            var b6 = baseNights(); b6[b6.Count - 1].Naps = new List<SleepSpan> { SleepSpan.Make(day.AddHours(12.5), day.AddHours(12.5).AddMinutes(25)) };
            var e6 = EnergyModel.Build(b6, need, day);
            var re = Planner.Plan(tasks, e6, null, nowNap, true);
            Console.WriteLine("  re-plan at 13:00 after a 12:30 nap (tasks already started are kept)");
            PrintPlan(e6, re);
            Check("re-plan: nothing before now", re.Where(x => x.Placed).All(x => x.Start >= nowNap));
            Check("re-plan: only tasks that had not started are moved", re.All(x => first.First(f => f.Id == x.Id).Start > nowNap || !first.First(f => f.Id == x.Id).Placed), re.Count + " re-planned of " + first.Count);

            // a nap logged in the future part of an old plan: plan must avoid it
            var napLater = baseNights(); napLater[napLater.Count - 1].Naps = new List<SleepSpan> { SleepSpan.Make(day.AddHours(8.5), day.AddHours(9)) };
            var e7 = EnergyModel.Build(napLater, need, day);
            var p7 = Planner.Plan(mk(), e7, null, e7.Wake);
            Check("plan never puts a task inside a logged nap", p7.Where(x => x.Placed).All(x => !(x.Start < day.AddHours(9) && day.AddHours(8.5) < x.Start.AddMinutes(x.Minutes))));

            var p5 = Planner.Plan(new List<TaskItem> { Task("Thesis", "high", 240) }, en, null, en.Wake);
            Console.WriteLine("  a high task longer than the peak");
            PrintPlan(en, p5);
            // every 4-hour slot that is at least 80% on the peak; the one chosen must be the one with the most energy under it
            double bestE = Enumerable.Range(0, 40).Select(k => en.Wake.AddMinutes(5 * k)).Where(t => PeakShare(en, t, 240) >= 0.8).Max(t => AvgE(en, new PlanItem { Start = t, Minutes = 240 }));
            Check("a high task longer than the peak takes the highest-energy slot that is mostly on it", p5[0].Placed && PeakShare(en, p5[0].Start, 240) >= 0.8 && AvgE(en, p5[0]) >= bestE - 1e-9, AvgE(en, p5[0]).ToString("0.0000") + " vs best " + bestE.ToString("0.0000"));

            // a 90-minute high task planned when only part of the first peak is left: offered as two sessions, spOne per peak
            {
                var spAt = en.Peak1.To.AddMinutes(-60); // an hour of the first peak left
                var wr = Task("Essay", "high", 90);
                var spOne = Planner.Propose(new List<TaskItem> { wr }, en, null, spAt, false, null);
                Console.WriteLine("  90m high task with 60m of the first peak left: " + string.Join(", ", spOne.Select(x => x.Placed ? EnergyDay.Clock(x.Start) : "--")) + (spOne[0].CanSplit ? " (offer " + spOne[0].SplitA + "m " + EnergyDay.Clock(spOne[0].SplitAt1) + " + " + spOne[0].SplitB + "m " + EnergyDay.Clock(spOne[0].SplitAt2) + ")" : ""));
                Check("split: offered when one session misses the first peak", spOne.Count == 1 && spOne[0].CanSplit && spOne[0].SplitA + spOne[0].SplitB == 90 && spOne[0].SplitA >= Planner.MinSession && spOne[0].SplitB >= Planner.MinSession);
                var spTwo = Planner.Propose(new List<TaskItem> { wr }, en, null, spAt, false, new[] { wr.Id });
                var s1 = spTwo.FirstOrDefault(x => x.SplitOf == 1); var s2 = spTwo.FirstOrDefault(x => x.SplitOf == 2);
                Check("split: two sessions, first wholly on peak 1, second wholly on peak 2", s1 != null && s2 != null && s1.Placed && s2.Placed
                    && s1.Start >= spAt && s1.Start >= en.Peak1.From && s1.Start.AddMinutes(s1.Minutes) <= en.Peak1.To
                    && s2.Start >= en.Peak2.From && s2.Start.AddMinutes(s2.Minutes) <= en.Peak2.To && s1.Minutes + s2.Minutes == 90);
                Check("split: as even as the peaks allow (45 + 45 here)", s1 != null && s1.Minutes == 45 && s2.Minutes == 45);
                var spEarly = Planner.Propose(new List<TaskItem> { Task("Essay", "high", 90) }, en, null, en.Wake, false, null);
                Check("split: not offered when the task fits wholly on the first peak", spEarly[0].Placed && !spEarly[0].CanSplit);
                var spLate = Planner.Propose(new List<TaskItem> { Task("Essay", "high", 90) }, en, null, en.Peak1.To.AddMinutes(10), false, null);
                Check("split: not offered once the first peak is over", !spLate[0].CanSplit);
                var shortT = Planner.Propose(new List<TaskItem> { Task("Short", "high", 50) }, en, null, spAt.AddMinutes(30), false, null);
                Check("split: not offered for a task under two sessions' worth (" + (2 * Planner.MinSession) + "m)", !shortT[0].CanSplit);
            }

            // ------------------------------------------------------------------ 4b2. the energy counter, matched to you
            Console.WriteLine("== 4b2. Energy counter corrections");
            {
                var cNow = new DateTime(2026, 11, 23, 12, 0, 0);
                var calnone = new List<Calibration.Entry>();
                Check("no corrections: the counter is the curve", Math.Abs(Calibration.Map(0.30, calnone, cNow) - 0.30) < 1e-9);
                var calone = new List<Calibration.Entry> { new Calibration.Entry { At = cNow, Model = 0.30, Felt = 0.63 } };
                Check("one correction: 30% read as 63%", Math.Abs(Calibration.Map(0.30, calone, cNow) - 0.63) < 1e-9);
                Check("one correction shifts the rest of the day too", Math.Abs(Calibration.Map(0.40, calone, cNow) - 0.73) < 1e-9);
                var calspread = new List<Calibration.Entry> {
                    new Calibration.Entry { At = cNow.AddHours(-5), Model = 0.30, Felt = 0.40 },
                    new Calibration.Entry { At = cNow.AddHours(-3), Model = 0.40, Felt = 0.60 },
                    new Calibration.Entry { At = cNow.AddHours(-1), Model = 0.50, Felt = 0.80 } };
                Check("several apart on the curve: the scale stretches", Math.Abs(Calibration.Map(0.45, calspread, cNow) - 0.70) < 1e-9);
                var calold = new List<Calibration.Entry> { new Calibration.Entry { At = cNow.AddDays(-90), Model = 0.30, Felt = 0.90 } };
                Check("corrections older than 60 days are left out", Math.Abs(Calibration.Map(0.30, calold, cNow) - 0.30) < 1e-9);
                Check("never above 100%", Calibration.Map(0.95, calone, cNow) <= 1);

                // what a correction may lead to: a re-plan, or a high-effort task now
                Func<int, int, Zone> zn = (a, b) => new Zone { From = cNow.Date.AddMinutes(a), To = cNow.Date.AddMinutes(b) };
                var dayA = new EnergyDay { Peak1 = zn(540, 690), Dip = zn(810, 930), Peak2 = zn(1080, 1260) };
                var dayB = new EnergyDay { Peak1 = zn(545, 695), Dip = zn(810, 930), Peak2 = zn(1080, 1260) };
                var dayC = new EnergyDay { Peak1 = zn(540, 720), Dip = zn(810, 930), Peak2 = zn(1080, 1260) };
                var dayD = new EnergyDay { Peak1 = zn(540, 690), Dip = null, Peak2 = zn(1080, 1260) };
                Check("re-plan: a 5-minute shift is not a move", !FeelPlan.ZonesMoved(dayA, dayB));
                Check("re-plan: the peak ending 30 min later is a move", FeelPlan.ZonesMoved(dayA, dayC));
                Check("re-plan: a dip that disappears is a move", FeelPlan.ZonesMoved(dayA, dayD));
                Func<string, string, DateTime?, TaskItem> tk = (title, lvl, due) => { var t = new TaskItem { Id = title, Title = title, Energy = lvl }; if (due != null) t.SetDue(due, true); return t; };
                var hiTasks = new List<TaskItem> { tk("Email", "low", null), tk("Essay", "high", cNow.AddHours(6)), tk("Report", "high", null) };
                var hiPick = FeelPlan.HighNow(hiTasks, 0.63, 30, cNow, false);
                Check("energy now: offers the high-effort task timed later today", hiPick != null && hiPick.Title == "Essay");
                Check("energy now: no offer when you feel only a little above the counter", FeelPlan.HighNow(hiTasks, 0.63, 55, cNow, false) == null);
                Check("energy now: no offer when you feel low", FeelPlan.HighNow(hiTasks, 0.40, 10, cNow, false) == null);
                Check("energy now: no offer while a task timer runs", FeelPlan.HighNow(hiTasks, 0.63, 30, cNow, true) == null);
                hiTasks.Add(tk("Deep read", "high", cNow.AddMinutes(30)));
                Check("energy now: no offer when one is coming up within the hour", FeelPlan.HighNow(hiTasks, 0.63, 30, cNow, false) == null);
            }

            // ------------------------------------------------------------------ 4c. updates
            Console.WriteLine("== 4c. Updates");
            {
                Check("update: v9.0.0 is newer than this build", Updater.IsNewer("v9.0.0"));
                Check("update: this build's own tag is not newer", !Updater.IsNewer("v" + Updater.Version));
                Check("update: v1.0.0 is not newer", !Updater.IsNewer("v1.0.0"));
                Check("update: a tag that is not a version is ignored", !Updater.IsNewer("nightly") && !Updater.IsNewer(null));
                Check("update: version as a number", Updater.Number("1.2.3") == 10203 && Updater.Number("v1.1") == 10100);
                string upTag, upUrl;
                string upJson = "{\"tag_name\": \"v1.2.0\", \"assets\": [{\"name\": \"Corner-Mac-Swift.zip\", \"browser_download_url\": \"https://github.com/x/y/releases/download/v1.2.0/Corner-Mac-Swift.zip\"}, {\"name\": \"Corner-Windows.zip\", \"browser_download_url\": \"https://github.com/x/y/releases/download/v1.2.0/Corner-Windows.zip\"}]}";
                Check("update: reads the tag and the Windows zip from a release", Updater.ParseRelease(upJson, out upTag, out upUrl) && upTag == "v1.2.0" && upUrl.EndsWith("/v1.2.0/Corner-Windows.zip"));
                Check("update: a release without the Windows zip is skipped", !Updater.ParseRelease("{\"tag_name\": \"v2.0.0\", \"assets\": []}", out upTag, out upUrl));
            }

            // ------------------------------------------------------------------ 4b. completion log (done.csv, days.csv)
            Console.WriteLine("== 4b. Completion log");
            {
                foreach (var f in new[] { "done.csv", "days.csv" }) { var fp = System.IO.Path.Combine(Store.Dir, f); if (System.IO.File.Exists(fp)) System.IO.File.Delete(fp); }
                var d0 = day; var at = d0.AddHours(10);
                var lgHi = Task("Write, the \"big\" one", "high", 60); lgHi.Planned = true; lgHi.SetDue(d0.AddHours(9.5), true); lgHi.Planned = true;
                var med = Task("Review", "medium", 30); var low = Task("Emails", "low", 20); var low2 = Task("Tidy", "low", 15);
                var lgRt = Task("Reading", "medium", 30); lgRt.Routine = "r1"; lgRt.RoutineDay = d0.ToString("yyyy-MM-dd");
                var later = Task("Next week", "high", 30); later.SetDue(d0.AddDays(7), false);
                TaskLog.Done(lgHi, at, d0, 52.5, "peak"); lgHi.Done = true;
                TaskLog.Done(med, at.AddHours(1), d0, 0, "between"); med.Done = true;
                TaskLog.Done(low, at.AddHours(2), d0, 0, "dip"); low.Done = true;
                TaskLog.Undone(low.Id, d0); low.Done = false; // unticked again: no longer counts as done
                var rows = TaskLog.ReadDone();
                Check("done.csv: one row per task that stayed done, title with comma and quotes intact", rows.Count == 2 && rows[0].Title == "Write, the \"big\" one" && rows[0].TimerMinutes == 52.5 && rows[0].Planned && rows[0].Zone == "peak", rows.Count + " rows");
                var all = new List<TaskItem> { lgHi, med, low, low2, lgRt, later };
                var sum = TaskLog.Summarise(d0, all, rows, 7.25, 1.5);
                Console.WriteLine("  " + sum.Done + " done of " + sum.Tasks + ", high " + sum.DoneBy[0] + "/" + sum.TotalBy[0] + ", routines " + sum.RoutinesDone + "/" + sum.RoutinesSent + ", on peak " + sum.HighDoneOnPeak);
                Check("day summary: 2 done of 5 (a task due next week is not counted)", sum.Done == 2 && sum.Open == 3 && sum.Tasks == 5);
                Check("day summary: by effort, routines, placed by Plan, high on a peak", sum.DoneBy[0] == 1 && sum.TotalBy[0] == 1 && sum.TotalBy[2] == 2 && sum.RoutinesSent == 1 && sum.RoutinesDone == 0 && sum.PlacedDone == 1 && sum.HighDoneOnPeak == 1);
                TaskLog.WriteDay(sum);
                var back = TaskLog.ReadDays();
                Check("days.csv reads back what was written", back.Count == 1 && back[0].Done == 2 && back[0].Tasks == 5 && back[0].TotalBy[2] == 2 && back[0].HighDoneOnPeak == 1);
            }

            // ------------------------------------------------------------------ 4d. your own curve, learned from the check-ins (Personal.cs)
            Console.WriteLine("== 4d. Your own curve and percentage (Personal.cs)");
            {
                var pcNights = Repeat(T(23, 0), T(7, 0), 30, day); var pcNow = day.AddHours(22); var pcPlain = EnergyModel.Build(pcNights, need, day);
                Func<Func<DateTime, double, double>, int, List<Feedback.Entry>> pcRate = (says, days) =>
                {
                    var l = new List<Feedback.Entry>();
                    for (int i = days; i >= 1; i--) foreach (double t in new[] { 1.5, 4, 7, 10, 13 })
                    { var at = day.AddDays(-i).AddHours(7 + t); double c = EnergyModel.Build(pcNights, need, day.AddDays(-i)).RawAt(at); l.Add(new Feedback.Entry { At = at, SinceWake = t, Predicted = c, Score = (int)Math.Max(1, Math.Min(10, Math.Round(says(at, c)))) }); }
                    return l;
                };
                Func<List<Feedback.Entry>, Personal.Fit> pcFit = l => Personal.Learn(Personal.Observe(l, pcNights, need, pcNow));
                Check("no check-ins: nothing learned", pcFit(new List<Feedback.Entry>()) == null);

                var pcSame = pcFit(pcRate((at, c) => 7 + 9 * (c - 0.4), 20)); var pcC = pcSame.Correction(pcPlain.Wake);
                double pcBig = Enumerable.Range(1, 30).Max(i => Math.Abs(pcC(i * 0.5)));
                Check("scores that follow the model: the curve is left as it is, within what whole-number scores can say (half a point is 0.055)", pcBig < 0.055, "largest change " + pcBig.ToString("0.000"));

                // an evening person: rates low in the morning and high in the evening
                var pcOwl = pcFit(pcRate((at, c) => 7 + 9 * (c - 0.4) + 0.25 * (at.Hour - 14), 20)); var pcO = pcOwl.Correction(pcPlain.Wake); var pcTuned = EnergyModel.Build(pcNights, need, day, pcOwl.Correction);
                Check("fresher in the evening than the model says: the evening is lifted against the morning", pcO(12) > pcO(2) + 0.08 && pcTuned.AllAt(day.AddHours(20)) - pcTuned.AllAt(day.AddHours(9)) > pcPlain.AllAt(day.AddHours(20)) - pcPlain.AllAt(day.AddHours(9)) + 0.05, pcO(2).ToString("0.000") + " at 2 h, " + pcO(12).ToString("0.000") + " at 12 h");
                Check("no point moves by more than MaxShift", Enumerable.Range(0, 48).All(i => Math.Abs(pcO(i * 0.5)) <= Tuning.MaxShift + 1e-12));

                // the percentage follows how high you rate yourself, which the shape of the curve cannot show
                var pcHigh = pcFit(pcRate((at, c) => 8.5 + 6 * (c - 0.4), 20)); var pcE = EnergyModel.Build(pcNights, need, day, pcHigh.Correction); var pcAt = day.AddHours(14);
                double pcP = Personal.Percent(pcHigh, pcE.AllAt(pcAt), pcE.Wake, pcAt, new List<Calibration.Entry>()), pcWant = (8.5 + 6 * (pcPlain.RawAt(pcAt) - 0.4) - 1) / 9;
                Check("someone who rates themselves high all day: the percentage is what they would say", Math.Abs(pcP - pcWant) < 0.06, "shown " + (pcP * 100).ToString("0") + "%, they would say " + (pcWant * 100).ToString("0") + "%, the bare curve " + (pcE.AllAt(pcAt) * 100).ToString("0") + "%");
                var pcTyped = new List<Calibration.Entry> { new Calibration.Entry { At = pcAt, Model = pcE.AllAt(pcAt), Felt = 0.40 } };
                double pcT0 = Personal.Percent(pcHigh, pcE.AllAt(pcAt), pcE.Wake, pcAt, pcTyped), pcT5 = Personal.Percent(pcHigh, pcE.AllAt(pcAt), pcE.Wake, pcAt.AddDays(5), pcTyped), pcU5 = Personal.Percent(pcHigh, pcE.AllAt(pcAt), pcE.Wake, pcAt.AddDays(5), new List<Calibration.Entry>());
                Check("40% typed in: shown close to 40% at once", Math.Abs(pcT0 - 0.40) < 0.05, (pcT0 * 100).ToString("0") + "%");
                Check("...and forgotten five days later", Math.Abs(pcT5 - pcU5) < 0.01, (pcT5 * 100).ToString("0") + "% against " + (pcU5 * 100).ToString("0") + "%");

                // tonight's bedtime: the middle of the last few, not last night's alone
                var pcLate = Repeat(T(23, 0), T(7, 0), 14, day.AddDays(-1)); pcLate.Add(SleepLog.Build(T(2, 30), T(8, 0), day));
                Check("one late night (02:30): tonight's bedtime is still 23:00", EnergyModel.Build(pcLate, need, day).Bed == day.AddHours(23), C(EnergyModel.Build(pcLate, need, day).Bed));
                var pcMix = Repeat(T(23, 40), T(7, 0), 2, day.AddDays(-3)); pcMix.AddRange(Repeat(T(0, 20), T(7, 0), 3, day));
                Check("bedtimes on both sides of midnight (23:40 and 00:20): the middle one, 00:20", EnergyModel.Build(pcMix, need, day).Bed == day.AddDays(1).AddMinutes(20), C(EnergyModel.Build(pcMix, need, day).Bed));
            }

            // ------------------------------------------------------------------ 5. sleep-need suggestion
            Console.WriteLine("== 5. Sleep-need estimate (simulated sleepers with a known need; \"run.ps1 sim\" runs 200 of each)");
            var late23 = day.AddHours(23);
            Func<int, double, int, double, double, NeedEstimate.Result> sleeper = (seed, trueNeed, days, alarmDays, marked) =>
            {
                List<Night> n; List<Feedback.Entry> c;
                Sleeper(new Random(seed), day, trueNeed, days, alarmDays, 7, marked, 0, out n, out c);
                return NeedEstimate.Build(n, c, late23);
            };
            var clear = sleeper(7, 8.5, 45, 5 / 7.0, 1);
            Check("needs 8h30, 45 marked nights: suggests within 30 min, range contains 8h30", clear.Ready && Math.Abs(clear.Need - 8.5) <= 0.5 + 1e-9 && clear.Low <= 8.5 && clear.High >= 8.5, clear.Note);
            foreach (double sn in new[] { 7.25, 8.0, 9.0 })
            {
                int snReady = 0, snFar = 0, snHold = 0; double snMiss = 0;
                for (int seed = 1; seed <= 40; seed++) { var r = sleeper(seed, sn, 45, 5 / 7.0, 1); snMiss += Math.Abs(r.Need - sn) / 40; if (r.Low - 0.01 <= sn && sn <= r.High + 0.01) snHold++; if (r.Ready) { snReady++; if (Math.Abs(r.Need - sn) > 0.75) snFar++; } }
                Check("40 people who need " + sn.ToString("0.00") + " h, alarm 5 days in 7, marked: most get a figure, none off by more than 45 min", snReady >= 30 && snFar == 0 && snMiss <= 0.35, snReady + " suggested, miss " + (snMiss * 60).ToString("0") + " min on average, range holds the truth for " + snHold);
            }
            int unReady = 0; double unMiss = 0;
            for (int seed = 1; seed <= 40; seed++) { var r = sleeper(seed, 8.5, 45, 1, 0); if (r.Ready) unReady++; unMiss += r.Need / 40; }
            Check("an alarm every day and nothing marked: a figure is shown but never suggested", unReady == 0 && unMiss > 7.5, "average figure " + unMiss.ToString("0.00") + " h for a need of 8.50");
            {
                List<Night> n; List<Feedback.Entry> c;
                Sleeper(new Random(3), day, 9, 45, 1, 6, 1, 0, out n, out c); double snAvg = n.Average(x => x.Hours); var r = NeedEstimate.Build(n, c, late23);
                Check("always cut short by an alarm: the estimate is above what they get, not equal to it", r.Need >= snAvg + 0.25, "sleeps " + snAvg.ToString("0.00") + ", " + r.Note);
                foreach (var x in n) x.Assumed = true;
                Check("assumed nights (skipped mornings) are not used", NeedEstimate.Build(n, c, late23).Nights == 0);
            }
            var few = sleeper(7, 8.5, 10, 5 / 7.0, 1);
            Check("10 days: not suggested, and it says from how many nights", !few.Ready && few.Need > 0 && few.Nights <= 10 && few.Note.Contains("once 14 nights"), few.Note);
            var none = NeedEstimate.Build(new List<Night>(), new List<Feedback.Entry>(), late23);
            Check("no nights: no figure, and it says so", !none.Ready && none.Need == 0 && none.Note.Contains("None are entered"), none.Note);
            int lowBall = 0;
            for (int seed = 1; seed <= 40; seed++) { var r = sleeper(seed, 6.25, 45, 0, 1); if (r.Need < NeedEstimate.Floor - 1e-9 || r.Low < NeedEstimate.Floor - 1e-9) lowBall++; }
            Check("a true need of 6h15: never says under the 7h floor", lowBall == 0);
            {
                var wbNight = Night.Make(day.AddHours(-1), day.AddHours(7), false);
                Func<Night, string> wbText = x => { using (var ms = new System.IO.MemoryStream()) { new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(Night)).WriteObject(ms, x); return System.Text.Encoding.UTF8.GetString(ms.ToArray()); } };
                bool wbPlain = !wbText(wbNight).Contains("WokeBy"); wbNight.WokeBy = Night.Woken;
                Check("sleep.json: what woke you is written only when it was said", wbPlain && wbText(wbNight).Contains("\"WokeBy\":2"), wbText(wbNight));
            }
            // when the morning card offers the figure (NeedEstimate.ShouldOffer)
            var noToday = day.Date;
            Check("evidence line names the nights and the range", clear.Ready && NeedEstimate.Evidence(clear).Contains(clear.Nights + " nights") && NeedEstimate.Evidence(clear).Contains("Likely between"), NeedEstimate.Evidence(clear));
            Check("offered when 15 min or more from the setting, never turned down", NeedEstimate.ShouldOffer(clear, clear.Need - 0.25, 0, 0, noToday));
            Check("not offered when within 15 min of the setting", !NeedEstimate.ShouldOffer(clear, clear.Need - 0.1, 0, 0, noToday));
            Check("not offered when not ready", !NeedEstimate.ShouldOffer(few, 7, 0, 0, noToday));
            Check("turned down 14 days ago, same figure: offered again", NeedEstimate.ShouldOffer(clear, clear.Need + 1, clear.Need, noToday.AddDays(-14).ToOADate(), noToday));
            Check("turned down 5 days ago, figure moved 15 min: offered again", NeedEstimate.ShouldOffer(clear, clear.Need + 1, clear.Need - 0.25, noToday.AddDays(-5).ToOADate(), noToday));
            Check("turned down 5 days ago, figure the same: not offered (setting far off)", !NeedEstimate.ShouldOffer(clear, clear.Need + 1, clear.Need, noToday.AddDays(-5).ToOADate(), noToday));
            var mine2 = NeedEstimate.Build(realNights, Feedback.Read(), DateTime.Now);
            Console.WriteLine("  your own data: " + mine2.Note);

            // ------------------------------------------------------------------ work log, habits and the order by priority (Work.cs)
            Console.WriteLine("== Work log, habits, priority");
            Check("parts of the day: 08:00 morning, 12:30 noon, 15:00 afternoon, 19:00 and 02:00 evening",
                Habits.Part(day.AddHours(8)) == 0 && Habits.Part(day.AddHours(12.5)) == 1 && Habits.Part(day.AddHours(15)) == 2 && Habits.Part(day.AddHours(19)) == 3 && Habits.Part(day.AddHours(2)) == 3);
            var pwRow = new WorkRow { Start = day.AddHours(9).AddSeconds(5), End = day.AddHours(9.75), Minutes = 44.9, Id = "a1", Title = "Write, \"concept\" 14", Effort = "high", Kind = "mental", Planned = 45, E0 = 48, E1 = 61, Ended = "paused" };
            WorkRow pwBack;
            bool pwOk = WorkLog.Parse(WorkLog.Line(pwRow), out pwBack);
            Check("a row of work.csv reads back as written (title with a comma and quotes, energy 48 -> 61, no typed %)",
                pwOk && pwBack.Start == pwRow.Start && pwBack.End == pwRow.End && pwBack.Title == pwRow.Title && pwBack.Effort == "high" && pwBack.E0 == 48 && pwBack.E1 == 61 && pwBack.Felt < 0 && pwBack.Ended == "paused" && pwBack.Planned == 45, WorkLog.Line(pwRow));
            if (System.IO.File.Exists(WorkLog.File)) System.IO.File.Delete(WorkLog.File);
            WorkLog.Forget(); WorkLog.Add(pwRow); WorkLog.Forget();
            var pwLines = System.IO.File.ReadAllLines(WorkLog.File);
            Check("work.csv: a heading, then one row per stretch", pwLines.Length == 2 && pwLines[0].EndsWith(WorkLog.Head) && WorkLog.Rows.Count == 1 && WorkLog.Rows[0].Id == "a1");
            Check("a stretch across midnight ends the next day", WorkLog.Parse("2026-11-20,23:50:00,00:10:00,20,x,Late,low,mental,no,30,40,35,,paused,evening", out pwBack) && pwBack.End == new DateTime(2026, 11, 21, 0, 10, 0));

            // Done shows how long and from when to when (WorkLog.SpanOf, Dur)
            Func<string, double, double, WorkRow> dnW = (id, hour, mins) => new WorkRow { Start = day.AddHours(hour), End = day.AddHours(hour).AddMinutes(mins), Minutes = mins, Id = id, Title = id };
            var dnRows = new List<WorkRow> { dnW("a", 9, 20), dnW("b", 9.5, 30), dnW("a", 11, 25), dnW("a", 11.5, 0), dnW("a", -30, 40), dnW("a", 26, 10) };
            var dnSpan = WorkLog.SpanOf(dnRows, "a", day);
            Check("a done task's work today: 20 + 25 + 10 min, 09:00 to 02:10 (the small hours count; an earlier day and an empty row do not)",
                dnSpan != null && Math.Abs(dnSpan.Minutes - 55) < 0.01 && dnSpan.From == day.AddHours(9) && dnSpan.To == day.AddHours(26).AddMinutes(10));
            Check("a task never timed today has no span", WorkLog.SpanOf(dnRows, "c", day) == null && WorkLog.SpanOf(dnRows, "b", day.AddDays(1)) == null);
            Check("work paused and left: not closed while its day lasts (worked until 02:10 that night), closed for that day the day after",
                WorkLog.ClosedDay(dnRows, "a", day) == null && WorkLog.ClosedDay(dnRows, "a", day.AddDays(1)) == day, WorkLog.LastEnd(dnRows, "a").Value.ToString("s"));
            Check("work left for days is closed for the day it was done on; a task never timed is never closed",
                WorkLog.ClosedDay(dnRows, "b", day.AddDays(3)) == day && WorkLog.ClosedDay(dnRows, "c", day.AddDays(3)) == null && WorkLog.LastEnd(dnRows, "c") == null);
            Func<string, string> lenOf = s => { string le; int lm; string lr = TaskTags.Extract(s, out le, out lm); return lm + "|" + lr; };
            Check("a task's length as typed: 45m, 45 min, 45 minutes, 2h, 2 hours, 1.5h; the rest is the title",
                lenOf("Report 45m") == "45|Report" && lenOf("Report 45 min") == "45|Report" && lenOf("Report 45 minutes") == "45|Report" && lenOf("Report 2h") == "120|Report" && lenOf("Report 2 hours") == "120|Report" && lenOf("Report 1.5h") == "90|Report",
                lenOf("Report 45 min") + " " + lenOf("Report 1.5h"));
            Check("not a length: \"in 20 min\" (a reminder), \"5 m\", a bare number",
                lenOf("Call Sam in 20 min") == "0|Call Sam in 20 min" && lenOf("Run 5 m") == "0|Run 5 m" && lenOf("Chapter 12") == "0|Chapter 12", lenOf("Call Sam in 20 min") + " " + lenOf("Run 5 m"));
            Check("lengths in words: under 1m, 45m, 1h, 1h 05m", WorkLog.Dur(0.3) == "under 1m" && WorkLog.Dur(44.6) == "45m" && WorkLog.Dur(60) == "1h" && WorkLog.Dur(65) == "1h 05m", WorkLog.Dur(65));

            // the days before today (History)
            Func<string, int, double, double, TaskLog.Row> hyD = (id, daysAgo, hour, timer) => new TaskLog.Row { Day = day.AddDays(-daysAgo), At = day.AddDays(-daysAgo).AddHours(hour), Id = id, Title = id, TimerMinutes = timer };
            var hyDone = new List<TaskLog.Row> { hyD("a", 0, 11.5, 45), hyD("b", 0, 10, 0), hyD("late", 0, 1.5, 0), hyD("old", 3, 10, 18) };
            var hyDays = History.Days(dnRows, hyDone);
            Check("history: the days with a tick or timed work, oldest first (3 days ago, work 2 days ago, today)",
                hyDays.Count == 3 && hyDays[0] == day.AddDays(-3) && hyDays[1] == day.AddDays(-2) && hyDays[2] == day, string.Join(" ", hyDays.Select(d => d.ToString("MM-dd"))));
            var hyOf = History.Of(dnRows, hyDone, day);
            Check("history: a day's finished tasks, latest first, a tick at 01:30 that night before the rest; each with its work that day",
                hyOf.Count == 3 && hyOf[0].Id == "late" && hyOf[1].Id == "a" && hyOf[2].Id == "b" && hyOf[1].Span != null && Math.Abs(hyOf[1].Span.Minutes - 55) < 0.01 && hyOf[2].Span != null && hyOf[0].Span == null, string.Join(" ", hyOf.Select(i => i.Id)));
            Check("history: the day's time worked is every timed stretch, finished or not (55 + 30), and 40 two days ago",
                Math.Abs(History.Worked(dnRows, day) - 85) < 0.01 && Math.Abs(History.Worked(dnRows, day.AddDays(-2)) - 40) < 0.01 && History.Worked(dnRows, day.AddDays(-3)) == 0);
            var hyOld = History.Of(dnRows, hyDone, day.AddDays(-3));
            Check("history: a tick from before work.csv keeps its timer minutes and says when it was ticked",
                hyOld.Count == 1 && WorkLog.Note(hyOld[0].Span, hyOld[0].At, hyOld[0].TimerMinutes) == "18m · " + EnergyDay.Clock(hyOld[0].At) && WorkLog.Note(null, hyOld[0].At) == EnergyDay.Clock(hyOld[0].At), WorkLog.Note(hyOld[0].Span, hyOld[0].At, hyOld[0].TimerMinutes));

            Func<string, int, double, double, string, WorkRow> pwW = (title, daysAgo, hour, mins, effort) =>
                new WorkRow { Start = day.AddDays(-daysAgo).AddHours(hour), End = day.AddDays(-daysAgo).AddHours(hour).AddMinutes(mins), Minutes = mins, Id = title + daysAgo, Title = title, Effort = effort, Kind = "mental", Ended = "completed" };
            var pwLog = new List<WorkRow>
            {
                pwW("Emails", 1, 8, 22, "low"), pwW("Emails", 2, 9, 31, "low"), pwW("emails ", 4, 8.5, 18, "low"), pwW("Emails", 0, 8, 60, "low"),
                pwW("Gym", 1, 9, 50, "high"), pwW("Gym", 3, 9, 50, "high"),
                pwW("Reading", 1, 20, 40, "low"), pwW("Reading", 2, 20, 40, "low"), pwW("Reading", 3, 21, 40, "low"),
                pwW("Old habit", 30, 8, 30, "low"), pwW("Old habit", 31, 8, 30, "low"), pwW("Old habit", 32, 8, 30, "low")
            };
            var pwUsual = Habits.Usual(pwLog, 0, day.AddHours(9));
            Check("usual in the morning: only what was done on 3 of the last 28 days (not twice, not a month ago, not in the evening)",
                pwUsual.Count == 1 && pwUsual[0].Title == "Emails" && pwUsual[0].Days == 3, string.Join(", ", pwUsual.Select(pwH => pwH.Title + " x" + pwH.Days)));
            Check("its length is the middle of the real minutes, to the nearest five; today is not counted", pwUsual.Count == 1 && pwUsual[0].Minutes == 20, pwUsual.Count == 1 ? pwUsual[0].Minutes + " min" : "");
            Check("usual in the evening: Reading", Habits.Usual(pwLog, 3, day.AddHours(20)).Select(pwH => pwH.Title).SequenceEqual(new[] { "Reading" }));

            var pwPeak = normal.Peak1.From.AddMinutes(10); var pwDip = normal.Dip.From.AddMinutes(10);
            Func<string, string, int, TaskItem> pwT = (title, effort, mins) => new TaskItem { Id = title, Title = title, Energy = effort, Minutes = mins };
            Func<IEnumerable<Ranked>, string> pwNames = pwRs => string.Join(" > ", pwRs.Select(pwR => pwR.Task.Title));
            var pwTasks = new List<TaskItem> { pwT("Tidy desk", "low", 15), pwT("Review", "medium", 30), pwT("Write concept", "high", 45), pwT("Plain", null, 0) };
            var pwOnPeak = Priority.Rank(pwTasks, normal, pwPeak, 0.6, null, null);
            Check("on a peak: the high-effort task first, the low-effort one last, and it says why",
                pwOnPeak[0].Task.Title == "Write concept" && pwOnPeak[0].Why == "fits your peak" && pwOnPeak.Last().Task.Title == "Tidy desk", pwNames(pwOnPeak));
            var pwInDip = Priority.Rank(pwTasks, normal, pwDip, 0.5, null, null);
            Check("in the dip: the low-effort task first, the high-effort one last",
                pwInDip[0].Task.Title == "Tidy desk" && pwInDip[0].Why == "light work for the dip" && pwInDip.Last().Task.Title == "Write concept", pwNames(pwInDip));
            var pwDue = pwT("Call the bank", "low", 10); pwDue.SetDue(pwPeak.AddMinutes(-30), true);
            var pwLater = pwT("Next week's thing", "high", 45); pwLater.SetDue(pwPeak.Date.AddDays(3), false);
            var pwMore = new List<TaskItem> { pwLater, pwDue }; pwMore.AddRange(pwTasks);
            var pwMixed = Priority.Rank(pwMore, normal, pwPeak, 0.6, null, null);
            Check("a time you set that has passed comes first, with no word of \"overdue\"; a task dated for a later day comes last",
                pwMixed[0].Task == pwDue && pwMixed[0].Why == "due at " + EnergyDay.Clock(pwPeak.AddMinutes(-30)) && pwMixed.Last().Task == pwLater && pwMixed.Last().Later, pwNames(pwMixed));
            Check("the task being worked on stays first", Priority.Rank(pwTasks, normal, pwPeak, 0.6, null, "Tidy desk")[0].Task.Title == "Tidy desk");
            var pwPlanned = pwT("Placed by an old schedule", "low", 10); pwPlanned.SetDue(pwPeak.AddMinutes(-30), true); pwPlanned.Planned = true;
            Check("a time an old schedule gave a task does not count as due", Priority.Rank(new List<TaskItem> { pwPlanned, pwTasks[2] }, normal, pwPeak, 0.6, null, null)[0].Task == pwTasks[2]);
            var pwTwo = new List<TaskItem> { pwT("Notes", "low", 20), pwT("Emails", "low", 20) };
            var pwHabit = Priority.Rank(pwTwo, normal, day.AddHours(9), 0.5, pwLog, null);
            Check("of two like tasks, the one you usually do at this time of day goes first", pwHabit[0].Task.Title == "Emails" && pwHabit[0].Why == "usual for your morning", pwNames(pwHabit) + " (" + pwHabit[0].Why + ")");
            var pwGym = pwT("Gym", "high", 45); pwGym.Kind = "physical";
            var pwAt17 = Priority.Rank(new List<TaskItem> { pwT("Notes", null, 20), pwGym }, normal, day.AddHours(17), 0.5, null, null);
            Check("physical work goes first in the late afternoon", pwAt17[0].Task == pwGym && pwAt17[0].Why == "good time for physical work", pwNames(pwAt17));
            var pwTired = Priority.Rank(new List<TaskItem> { pwT("Hard", "high", 30), pwT("Easy", "low", 30) }, null, day.AddHours(22), 0.2, null, null);
            Check("no curve and a low counter: the low-effort task first", pwTired[0].Task.Title == "Easy" && pwTired[0].Why == "low energy now", pwNames(pwTired));
            Check("same input, same order (ties keep the list's order)", pwNames(Priority.Rank(pwTasks, normal, pwPeak, 0.6, null, null)) == pwNames(pwOnPeak)
                && pwNames(Priority.Rank(new List<TaskItem> { pwT("A", null, 0), pwT("B", null, 0), pwT("C", null, 0) }, normal, pwPeak, 0.6, null, null)) == "A > B > C");

            // ticking a task off counts as doing it, timer or not (Habits.WithDone); and the groggy stretch after waking
            Func<string, int, double, double, TaskLog.Row> hcD = (title, daysAgo, hour, timer) =>
                new TaskLog.Row { Day = SleepLog.Today(day.AddDays(-daysAgo).AddHours(hour)), At = SleepLog.Today(day.AddDays(-daysAgo).AddHours(hour)) + day.AddDays(-daysAgo).AddHours(hour).TimeOfDay, // (as ReadDone gives it: Corner's day and the clock time)
                    Id = title + daysAgo, Title = title, Effort = "medium", Kind = "mental", Minutes = 30, TimerMinutes = timer };
            var hcDone = new List<TaskLog.Row> { hcD("Voice-over", 1, 10, 0), hcD("Voice-over", 2, 11, 0), hcD("Voice-over", 3, 9.5, 0), hcD("Emails", 1, 8.4, 0), hcD("Gym", 2, 9, 0) };
            var hcLog = Habits.WithDone(pwLog, hcDone);
            var hcUsual = Habits.Usual(hcLog, 0, day.AddHours(9));
            Check("ticked off on 3 mornings with no timer: usual for the morning, at the length it was given",
                hcUsual.Any(hcH => hcH.Title == "Voice-over" && hcH.Days == 3 && hcH.Minutes == 30), string.Join(", ", hcUsual.Select(hcH => hcH.Title + " x" + hcH.Days + " " + hcH.Minutes + "m")));
            Check("a tick on a day the task was also timed is not counted twice (Emails stays at 3 days, 20 min)",
                hcUsual.Any(hcH => hcH.Title == "Emails" && hcH.Days == 3 && hcH.Minutes == 20) && hcLog.Count == pwLog.Count + 4, hcLog.Count + " rows from " + pwLog.Count + " + " + hcDone.Count);
            Check("timed on two mornings and ticked on a third: usual, at the length it really took (Gym, 50 min)", hcUsual.Any(hcH => hcH.Title == "Gym" && hcH.Days == 3 && hcH.Minutes == 50));
            var hcOld = Habits.WithDone(new List<WorkRow>(), new List<TaskLog.Row> { hcD("Sketch", 1, 10, 18), hcD("Sketch", 2, 10, 22), hcD("Sketch", 3, 10, 41) });
            Check("ticks from before work.csv keep their own timer minutes (18, 22, 41 -> 20)", Habits.Usual(hcOld, 0, day.AddHours(9)).Any(hcH => hcH.Title == "Sketch" && hcH.Minutes == 20));
            var hcNight = Habits.WithDone(new List<WorkRow>(), new List<TaskLog.Row> { hcD("Late thing", 1, 25.5, 0) });
            Check("a tick at 01:30 stands on the night it happened, in the evening part", hcNight[0].Start == day.AddHours(1.5) && Habits.Part(hcNight[0].Start) == 3, hcNight[0].Start.ToString("s"));
            Check("ticked-off work counts in the share of the morning by effort", Habits.TypeShare(hcLog, 0, day.AddHours(9), "medium", "mental") > 0.3, Habits.TypeShare(hcLog, 0, day.AddHours(9), "medium", "mental").ToString("0.00"));

            var hcWake = normal.Wake.AddMinutes(20);
            var hcGroggy = Priority.Rank(pwTasks, normal, hcWake, 0.9, null, null);
            Check("still waking up (" + C(hcWake) + ", groggy until " + C(normal.GroggyUntil) + "): the low-effort task first, the high-effort one last, even with a high counter",
                hcGroggy[0].Task.Title == "Tidy desk" && hcGroggy[0].Why == "easy start while you wake up" && hcGroggy.Last().Task.Title == "Write concept", pwNames(hcGroggy));
            var hcAfter = Priority.Rank(pwTasks, normal, normal.GroggyUntil.AddMinutes(10), 0.9, null, null);
            Check("once the groggy stretch is over: the high-effort task first again", hcAfter[0].Task.Title == "Write concept", pwNames(hcAfter));
            var hcEnd = Priority.Rank(new List<TaskItem> { pwT("Long write", "high", 90), pwT("Tidy desk", "low", 15) }, normal, normal.Peak1.To.AddMinutes(-5), 0.6, null, null);
            Check("a 90-minute high task 5 minutes before the peak ends: still first, and the reason says when the peak ends",
                hcEnd[0].Task.Title == "Long write" && hcEnd[0].Why == "your peak lasts until " + EnergyDay.Clock(normal.Peak1.To), hcEnd[0].Why);

            // the colon put into sleep and wake times as the digits are typed (ClockText, Energy.cs)
            Func<string, string> ctType = keys =>
            {
                string box = ""; bool auto = true;
                foreach (char k in keys)
                {
                    if (k == '<') { if (box.Length > 0) box = ClockText.Shape(box.Substring(0, box.Length - 1), "", 1, ref auto); }
                    else box = ClockText.Shape(box + k, k.ToString(), 0, ref auto);
                }
                return box;
            };
            Check("typing 1245 shows 12:45", ctType("1245") == "12:45", ctType("1245"));
            Check("typing 930 shows 9:30", ctType("930") == "9:30", ctType("930"));
            Check("typing 12 stays 12, typing 6 stays 6", ctType("12") == "12" && ctType("6") == "6");
            Check("typing 12:45 with the colon gives 12:45, not 1:245", ctType("12:45") == "12:45", ctType("12:45"));
            Check("backspacing 12:45 is not fought over", ctType("1245<") == "12:4" && ctType("1245<<") == "12:" && ctType("1245<<<") == "12", ctType("1245<") + " / " + ctType("1245<<") + " / " + ctType("1245<<<"));
            Check("backspacing past the colon and typing again puts it back (1245, back 3, then 45 -> 12:45)", ctType("1245<<<45") == "12:45", ctType("1245<<<45"));
            Check("fixing the last digit: 12:45, back 1, 6 -> 12:46", ctType("1245<6") == "12:46", ctType("1245<6"));
            Check("after clearing, the colon comes back", ctType("1245<<<<<630") == "6:30", ctType("1245<<<<<630"));
            Check("letters are dropped", ctType("12a45") == "12:45", ctType("12a45"));
            bool ctAuto = true;
            Check("pasting 1245 over a selection shows 12:45", ClockText.Shape("1245", "1245", 4, ref ctAuto) == "12:45");
            TimeSpan ctT;
            Check("12:45 as typed still reads as a time", SleepLog.TryParseClock("12:45", true, out ctT) && ctT == new TimeSpan(12, 45, 0));
            // ---- adding a task (AddTask.cs, TaskTags)
            Console.WriteLine();
            Console.WriteLine("Adding a task: energy and time");
            Check("hours and minutes as typed: 1h30, 1h30m, 1h 30m, 2h 5 min; not \"in 1h30\"",
                lenOf("Report 1h30") == "90|Report" && lenOf("Report 1h30m") == "90|Report" && lenOf("Report 1h 30m draft") == "90|Report draft" && lenOf("Report 2h 5 min") == "125|Report" && lenOf("Report 2h 5 pages") == "120|Report 5 pages" && lenOf("Call in 1h30") == "0|Call in 1h30",
                lenOf("Report 1h 30m draft") + " " + lenOf("Report 2h 5 min") + " " + lenOf("Call in 1h30"));
            Check("pressing a button takes the typed tag out of the title, and only that",
                TaskTags.Drop("Report !high 45m tomorrow", true) == "Report 45m tomorrow" && TaskTags.Drop("Report !high 45m tomorrow", false) == "Report !high tomorrow" && TaskTags.Drop("Report 1h30 ", false) == "Report " && TaskTags.Drop("Report ", false) == "Report ",
                "[" + TaskTags.Drop("Report !high 45m tomorrow", true) + "] [" + TaskTags.Drop("Report 1h30 ", false) + "]");
            var atTasks = new List<TaskItem> { new TaskItem { Id = "1", Title = "Water plants" }, new TaskItem { Id = "2", Title = "Essay", Energy = "high", Minutes = 90 } };
            var atLog = new List<WorkRow>
            {
                new WorkRow { Title = "Water plants", Effort = "low", Planned = 30, Start = day.AddDays(-9) }, new WorkRow { Title = "water  Plants", Effort = "medium", Planned = 45, Start = day.AddDays(-2) },
                new WorkRow { Title = "Water plants", Start = day.AddDays(-1) }, new WorkRow { Title = "Essay", Effort = "low", Planned = 15, Start = day.AddDays(-1) }, new WorkRow { Title = "Gym", Effort = "high", Kind = "physical", Planned = 60, Start = day.AddDays(-1) }
            };
            var atRoutines = new List<Routine> { new Routine { Title = "Stretch", Energy = "low", Minutes = 5 } };
            Func<string, string> atWas = title => { var w = LastTime.Find(title, atTasks, atLog, atRoutines); return w == null ? "-" : w.Energy + " " + w.Minutes + (w.Kind == null ? "" : " " + w.Kind); };
            Check("a task done before brings its latest energy and time; one in the list first, then the logs, then routines",
                atWas("Water Plants ") == "medium 45" && atWas("essay") == "high 90" && atWas("gym") == "high 60 physical" && atWas("stretch") == "low 5", atWas("Water Plants ") + ", " + atWas("essay") + ", " + atWas("gym") + ", " + atWas("stretch"));
            Check("a new title, part of an old one, or nothing brings nothing", atWas("Water") == "-" && atWas("Water plants again") == "-" && atWas("") == "-" && LastTime.Find("Gym", null, null, null) == null);
            var atBig = Enumerable.Range(0, 20000).Select(n => new WorkRow { Title = "Some task number " + n % 500, Effort = "low", Planned = 30, Start = day.AddMinutes(-n) }).ToList();
            var atWatch = System.Diagnostics.Stopwatch.StartNew(); LastTime.Find("Essay chapter 4", atTasks, atBig, atRoutines);
            Check("looking it up stays quick while typing (20,000 rows of history)", atWatch.ElapsedMilliseconds < 60, atWatch.ElapsedMilliseconds + " ms");

            // ---- shifts and fixed blocks (Shifts.cs)
            Console.WriteLine();
            Console.WriteLine("Shifts and fixed blocks");
            var sbDay = new DateTime(2026, 12, 14); // a Monday
            var sbA = new FixedBlock { Id = "a" };
            Check("\"Clinic mon,wed 9:00-13:00\" is a weekly block, not a shift",
                FixedBlocks.Apply(sbA, "Clinic mon,wed 9:00-13:00", sbDay) && sbA.Title == "Clinic" && sbA.Days == "mon,wed" && sbA.Start == "09:00" && sbA.End == "13:00" && !sbA.Shift, FixedBlocks.Format(sbA));
            var sbB = new FixedBlock { Id = "b" };
            Check("\"Night shift tomorrow 20:00-08:00\" is a shift on the next day, ending the morning after",
                FixedBlocks.Apply(sbB, "Night shift tomorrow 20:00-08:00", sbDay) && sbB.Title == "Night shift" && sbB.Days == "2026-12-15" && sbB.Shift
                && FixedBlocks.On(sbB, new DateTime(2026, 12, 15)).To == new DateTime(2026, 12, 16, 8, 0, 0), FixedBlocks.Format(sbB));
            var sbC = new FixedBlock { Id = "c" };
            Check("\"On call 2026-12-16 8:00-8:00\" is a 24-hour shift",
                FixedBlocks.Apply(sbC, "On call 2026-12-16 8:00-8:00", sbDay) && sbC.Shift && (FixedBlocks.On(sbC, new DateTime(2026, 12, 16)).To - FixedBlocks.On(sbC, new DateTime(2026, 12, 16)).From).TotalHours == 24, FixedBlocks.Format(sbC));
            var sbD = new FixedBlock { Id = "d" };
            Check("\"Surgery weekdays 9-5\" reads 5 as 17:00", FixedBlocks.Apply(sbD, "Surgery weekdays 9-5", sbDay) && sbD.Start == "09:00" && sbD.End == "17:00" && sbD.Days == "weekdays", FixedBlocks.Format(sbD));
            var sbE = new FixedBlock { Id = "e" };
            Check("a line with no hours is refused", !FixedBlocks.Apply(sbE, "Rounds on monday", sbDay) && sbE.Title == null);
            var sbF = new FixedBlock { Id = "f" };
            Check("a typed line survives Format and Apply again", FixedBlocks.Apply(sbF, FixedBlocks.Format(sbB), sbDay) && sbF.Title == sbB.Title && sbF.Days == sbB.Days && sbF.Start == sbB.Start && sbF.End == sbB.End && sbF.Shift);

            var sbSaved = FixedBlocks.Data;
            var sbNight = new FixedBlock { Id = "n1", Title = "Night shift", Start = "20:00", End = "08:00", Days = "2026-12-14", Shift = true };
            FixedBlocks.Data = new BlockData { Blocks = new List<FixedBlock>() };
            Check("no shifts: 05:00 belongs to the new day", SleepLog.Today(sbDay.AddDays(1).AddHours(5)) == sbDay.AddDays(1));
            FixedBlocks.Data.Blocks.Add(sbNight);
            Check("during a night shift, 05:00 still belongs to the day the shift started", SleepLog.Today(sbDay.AddDays(1).AddHours(5)) == sbDay);
            Check("two hours after the shift ends it is the new day", SleepLog.Today(sbDay.AddDays(1).AddHours(10.5)) == sbDay.AddDays(1));

            var sbNights = Repeat(T(23, 0), T(7, 0), 7, sbDay);
            FixedBlocks.Data.Blocks.Clear();
            var sbPlain = EnergyModel.Build(sbNights, 8, sbDay);
            FixedBlocks.Data.Blocks.Add(sbNight);
            var sbFirst = EnergyModel.Build(sbNights, 8, sbDay);
            Describe("first night shift", sbFirst);
            Check("a night shift tonight: bed is 45 minutes after it ends (08:45), not 23:00",
                sbPlain.Bed == sbDay.AddHours(23) && sbFirst.Bed == sbDay.AddDays(1).AddHours(8.75) && sbFirst.ShiftBed, C(sbPlain.Bed) + " -> " + sbFirst.Bed.ToString("ddd HH:mm"));
            Check("and the curve is lowest in the small hours of the shift",
                sbFirst.At(sbDay.AddDays(1).AddHours(5)) < sbFirst.At(sbDay.AddHours(21)) && sbFirst.At(sbDay.AddDays(1).AddHours(5)) < sbFirst.At(sbDay.AddHours(10)),
                "21:00 " + sbFirst.At(sbDay.AddHours(21)).ToString("0.00") + ", 05:00 " + sbFirst.At(sbDay.AddDays(1).AddHours(5)).ToString("0.00"));
            var sbAfter = new List<Night>(sbNights) { SleepLog.Build(T(9, 0), T(15, 0), sbDay.AddDays(1)) };
            var sbOff = EnergyModel.Build(sbAfter, 8, sbDay.AddDays(1));
            Describe("day off after it", sbOff);
            Check("the day after a night shift, with nothing on tonight: up at 15:00, bed at the usual 23:00",
                sbOff.Wake == sbDay.AddDays(1).AddHours(15) && sbOff.Bed == sbDay.AddDays(1).AddHours(23) && sbOff.NightsInRow == 1, sbOff.Bed.ToString("ddd HH:mm"));
            FixedBlocks.Data.Blocks.Add(new FixedBlock { Id = "n2", Title = "Night shift", Start = "20:00", End = "08:00", Days = "2026-12-15", Shift = true });
            var sbSecond = EnergyModel.Build(sbAfter, 8, sbDay.AddDays(1));
            Describe("second night shift", sbSecond);
            Check("a second night shift: bed after it ends, and the rhythm may move further than on a day schedule",
                sbSecond.Bed == sbDay.AddDays(2).AddHours(8.75) && sbSecond.NightsInRow == 1, sbSecond.Bed.ToString("ddd HH:mm"));

            FixedBlocks.Data.Blocks.Clear();
            FixedBlocks.Data.Blocks.Add(new FixedBlock { Id = "k", Title = "Clinic", Start = "09:00", End = "13:00", Days = "daily" });
            var sbTasks = new List<TaskItem> { Task("Write concept", "high", 90), Task("Emails", "low", 30), Task("Review", "medium", 45) };
            var sbPlan = Planner.Plan(sbTasks, sbPlain, null, sbDay.AddHours(7));
            PrintPlan(sbPlain, sbPlan);
            var sbClinicFrom = sbDay.AddHours(9); var sbClinicTo = sbDay.AddHours(13);
            Check("Plan places nothing inside the clinic block",
                sbPlan.All(x => x.Placed) && sbPlan.All(x => x.Start.AddMinutes(x.Minutes) <= sbClinicFrom || x.Start >= sbClinicTo));
            FixedBlocks.Data = sbSaved;

            Console.WriteLine(fails == 0 ? "ALL PASS" : fails + " FAILED");
        }
    }
}
