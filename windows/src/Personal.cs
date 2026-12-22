// Corner - your own energy curve: what the 1-10 check-ins say about you, on top of the sleep model (Energy.cs).
using System;
using System.Collections.Generic;
using System.Linq;

namespace Corner
{
    /// Learns how your ratings differ from the sleep model. A rating is taken to be
    ///   your level (with a slow drift over the weeks) + your scale x the model's curve
    ///   + a smooth difference by hours since waking + a smooth difference by the clock + chance.
    /// All of it is worked out together (Gaussian-process regression, solved exactly), so nothing has to be switched on
    /// by a count: with few check-ins every part stays near the model, and each part moves only as far as the check-ins
    /// support. Hours since waking and the clock are kept apart, so a day you wake at 5 is not read like one you wake at 8.
    /// Everything tunable is here. The figures are in points of the 1-10 scale unless said otherwise.
    public static class Personal
    {
        public const double Level = 7.0, LevelSd = 2.0;      // the rating expected at a curve level of Mid, and how far people differ from it
        public const double Mid = 0.40;                      // the curve level the scale turns around
        public const double Scale = 9.0, ScaleSd = 3.6;      // points per 1.0 on the curve, and how far people differ
        public const double ScaleMin = 4.0, ScaleMax = 20.0;
        public const double WakeSd = 0.6, WakeWidth = 2.0;   // the difference by hours since waking: its size, and how many hours wide it is
        public const double ClockSd = 0.6, ClockWidth = 1.75; // the same by the clock
        public const double DriftSd = 0.6, DriftDays = 30;   // how your use of the scale wanders, and over how many days
        public const double Noise = 0.85;                    // how much a rating varies for no reason the model knows
        public const int UseMax = 240;                       // the latest this-many check-ins are used

        public class Obs { public DateTime At; public double Score, Model, SinceWake; } // Model: the untuned curve at that moment (0-1)

        public class Fit
        {
            Obs[] o; double[] a; // the check-ins and the weight each one gets
            public int Count { get { return o.Length; } }
            public double Slope; // your points per 1.0 on the curve

            internal Fit(Obs[] obs)
            {
                o = obs; int n = o.Length;
                var y = new double[n]; var k = new double[n, n];
                for (int i = 0; i < n; i++)
                {
                    y[i] = o[i].Score - Level - Scale * (o[i].Model - Mid);
                    for (int j = 0; j <= i; j++)
                        k[i, j] = LevelSd * LevelSd + ScaleSd * ScaleSd * (o[i].Model - Mid) * (o[j].Model - Mid)
                            + Wake(o[i].SinceWake - o[j].SinceWake) + Clock(Hour(o[i].At) - Hour(o[j].At)) + Drift(o[i].At, o[j].At)
                            + (i == j ? Noise * Noise : 0);
                }
                a = Solve(k, y);
                double s = 0; for (int i = 0; i < n; i++) s += a[i] * (o[i].Model - Mid);
                Slope = Math.Max(ScaleMin, Math.Min(ScaleMax, Scale + ScaleSd * ScaleSd * s));
            }

            static double Hour(DateTime t) { return t.TimeOfDay.TotalHours; }
            static double Wake(double d) { return WakeSd * WakeSd * Math.Exp(-d * d / (2 * WakeWidth * WakeWidth)); }
            static double Clock(double d)
            {
                d = Math.Abs(d) % 24; if (d > 12) d = 24 - d; // 23:00 and 01:00 are two hours apart
                return ClockSd * ClockSd * Math.Exp(-d * d / (2 * ClockWidth * ClockWidth));
            }
            static double Drift(DateTime x, DateTime y) { return DriftSd * DriftSd * Math.Exp(-Math.Abs((x - y).TotalDays) / DriftDays); }

            /// How far you differ from the model at this moment of a day (points).
            double Differ(double sinceWake, double clock)
            {
                double s = 0;
                for (int i = 0; i < o.Length; i++) s += a[i] * (Wake(sinceWake - o[i].SinceWake) + Clock(clock - Hour(o[i].At)));
                return s;
            }

            const double DayFrom = 0.5, DayTo = 15.5; // hours since waking over which a day's average is taken
            double DayMean(DateTime wake)
            {
                double s = 0; int n = 0;
                for (double t = DayFrom; t <= DayTo; t += 0.5) { s += Differ(t, Hour(wake) + t); n++; }
                return s / n;
            }

            /// What to add to the model's curve on a day that starts at `wake`, by hours since waking (0-1 units). It averages
            /// nothing over the day: it changes the shape. How high you rate yourself in general is in Rating.
            public Func<double, double> Correction(DateTime wake)
            {
                double mean = DayMean(wake), h = Hour(wake);
                return t => Math.Max(-Tuning.MaxShift, Math.Min(Tuning.MaxShift, (Differ(t, h + t) - mean) / Slope));
            }

            /// The rating (1-10) you would give at `now` when the corrected curve stands at `curve`, on a day that started at `wake`.
            public double Rating(double curve, DateTime wake, DateTime now)
            {
                double s = Level + DayMean(wake);
                for (int i = 0; i < o.Length; i++) s += a[i] * (LevelSd * LevelSd + Drift(now, o[i].At));
                return s + Slope * (curve - Mid);
            }
        }

        /// Solves k x = y for a symmetric positive matrix of which the lower half is filled in (Cholesky; k is overwritten).
        static double[] Solve(double[,] k, double[] y)
        {
            int n = y.Length; var x = (double[])y.Clone();
            for (int j = 0; j < n; j++)
            {
                double d = k[j, j]; for (int m = 0; m < j; m++) d -= k[j, m] * k[j, m];
                d = Math.Sqrt(Math.Max(d, 1e-9)); k[j, j] = d;
                for (int i = j + 1; i < n; i++)
                {
                    double s = k[i, j]; for (int m = 0; m < j; m++) s -= k[i, m] * k[j, m];
                    k[i, j] = s / d;
                }
            }
            for (int i = 0; i < n; i++) { for (int m = 0; m < i; m++) x[i] -= k[i, m] * x[m]; x[i] /= k[i, i]; }
            for (int i = n - 1; i >= 0; i--) { for (int m = i + 1; m < n; m++) x[i] -= k[m, i] * x[m]; x[i] /= k[i, i]; }
            return x;
        }

        /// The check-ins as the model sees them now: the curve is worked out again for each day from the sleep log, so a night
        /// corrected later, a changed sleep need or a newer version of the model counts for old check-ins too.
        public static List<Obs> Observe(IList<Feedback.Entry> all, IList<Night> nights, double need, DateTime now, Dictionary<DateTime, EnergyDay> days = null)
        {
            var list = new List<Obs>(); if (days == null) days = new Dictionary<DateTime, EnergyDay>(); // `days`: curves already worked out, kept by the caller
            foreach (var x in all.Where(x => x.Score > 0 && x.At <= now && (now - x.At).TotalDays <= Tuning.WindowDays).OrderBy(x => x.At))
            {
                var day = SleepLog.Today(x.At); EnergyDay e;
                if (!days.TryGetValue(day, out e)) days[day] = e = EnergyModel.Build(nights, need, day);
                bool known = e != null && x.At >= e.Wake;
                if (!known && x.Predicted <= 0) continue;
                list.Add(new Obs { At = x.At, Score = x.Score, Model = known ? e.RawAt(x.At) : x.Predicted, SinceWake = known ? (x.At - e.Wake).TotalHours : x.SinceWake });
            }
            return list.Count > UseMax ? list.Skip(list.Count - UseMax).ToList() : list;
        }

        public const double TypedDays = 1;       // a percentage you typed in counts fully at once and fades over about this many days...
        public const double TypedShrink = 0.1;   // ...(by then the check-ins say it better); this keeps one slip of the finger from counting for all

        /// The energy percentage: the rating you would give now (1-10) as 0-1. A percentage you typed in lately moves it further.
        public static double Percent(Fit fit, double curve, DateTime wake, DateTime now, IList<Calibration.Entry> typed)
        {
            Func<double, double> says = c => (fit.Rating(c, wake, now) - 1) / 9;
            double w = 0, off = 0;
            foreach (var x in typed.Where(x => x.At <= now))
            {
                double k = Math.Exp(-(now - x.At).TotalDays / TypedDays);
                w += k; off += k * (x.Felt - Math.Max(0, Math.Min(1, says(x.Model))));
            }
            return Math.Max(0, Math.Min(1, Math.Max(0, Math.Min(1, says(curve))) + off / (Math.Max(1, w) + TypedShrink)));
        }

        /// The number on the energy card, 0-1. Until there are enough check-ins (or with tuning off) it is the curve's level, matched to the percentages you typed.
        public static double Now(EnergyDay e, DateTime now)
        {
            var fit = Tuning.On ? Tuning.Current(now) : null;
            return fit == null ? Calibration.Map(e.AllAt(now), now) : Percent(fit, e.AllAt(now), e.Wake, now, Calibration.Read());
        }

        public static Fit Learn(IList<Obs> obs) { return obs == null || obs.Count == 0 ? null : new Fit(obs.ToArray()); }
    }
}
