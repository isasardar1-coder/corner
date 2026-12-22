// Corner - estimating your sleep need from the sleep log, helped by the 1-10 check-ins.
using System;
using System.Collections.Generic;
using System.Linq;

namespace Corner
{
    /// Works out how much sleep you seem to need. Every amount from From to To is weighed against three things:
    ///  1. what is usual for adults, and your own average (Prior...): all there is on the first morning, and soon outweighed;
    ///  2. how long you sleep. A night you wake from by yourself lasts about your need, longer when the nights before were short,
    ///     and a little shorter when you went to bed late. A night ended by an alarm (or a child, or work) only says that you
    ///     would have slept at least that long. The morning check-in can say which it was (Night.WokeBy). Where it does not,
    ///     both are weighed: waking at the same clock time whatever your bedtime looks like an alarm, the same length does not;
    ///  3. how fresh you rate yourself after longer and shorter nights. This counts for less, because people short on sleep for
    ///     weeks stop noticing it, and least of all when it says that little sleep is enough.
    /// The answer is a figure with the range it lies in 4 times out of 5. It is suggested once the range is narrow enough;
    /// the Need setting changes only when you accept it. Everything tunable is here.
    public static class NeedEstimate
    {
        public const int WindowDays = 60;       // only days this recent are used
        public const int MinNights = 14;        // entered nights needed before a figure is suggested
        public const double MaxRange = 1.0;     // hours; while the likely range is wider than this, it is shown but not suggested
        public const double From = 5.5, To = 10.5, Step = 0.125; // the amounts of sleep that are weighed
        public const double Floor = 7.0;        // never suggests less: the least that is advised for adults
        public const double Round = 0.25;       // the figure is given to the quarter hour

        // 1. before anything is known about you
        public const double PriorMean = 8.2, PriorSd = 0.7;  // hours; what adults turn out to need, and how far they differ
        public const double PriorHabit = 0.35, HabitMean = 7.4; // someone who sleeps an hour more than HabitMean needs this much more on average

        // 2. the sleep log. Each list holds the values that are weighed, with how likely each is beforehand.
        static readonly double[] Rebound = { 0, 0.5, 1, 1.5, 2 }, ReboundP = { 0.15, 0.25, 0.3, 0.2, 0.1 }; // extra sleep per hour that recent nights were short on average
        static readonly double[] Spread = { 0.45, 0.7, 1.0 }, SpreadP = { 0.3, 0.45, 0.25 };              // hours; how much natural nights differ for no known reason
        static readonly double[] Free = { 0.05, 0.2, 0.4, 0.65, 0.9 }, FreeP = { 0.15, 0.25, 0.25, 0.2, 0.15 }; // share of nights with no alarm
        static readonly double[] Alarm = { -0.7, 0, 0.7, -0.7, 0, 0.7 }, AlarmSd = { 0.3, 0.3, 0.3, 0.8, 0.8, 0.8 }, AlarmP = { 0.15, 0.3, 0.15, 0.1, 0.2, 0.1 }; // hours; the usual alarm against your middle wake-up time, and how close to it you get up
        public const double OtherSd = 1.8, AlarmUsual = 0.65; // hours; how far from it the other alarms are, and the share that are usual ones
        public const double ReboundMax = 2.0;   // hours of recent shortfall beyond which nights do not get longer
        public const double RecentDays = 4.0;   // how far back "recent nights" reach: a night counts for 1/e after this many days
        public const double LateBed = 0.3;      // hours a natural night is shorter for every hour you go to bed later than usual
        public const double Slip = 0.03;        // chance that a night was entered wrongly, or the wrong button pressed
        public const double TrustUnmarked = 0.6; // how much a night counts when the check-in did not say what ended it...
        public const double TrustUnmarkedLow = 0.4; // ...and how much of that is left where such nights say you need less: an alarm at about the same time every day can look like having had enough
        public const int MinMarked = 7;         // nights the check-in must have said it for before a figure is suggested

        // 3. the check-ins
        public const int MinDays = 7;           // days needed before they count...
        public const int MinPerDay = 2;         // ...each with an entered night and at least this many check-ins
        public const double Sigma = 1.5;        // hours; how widely scores are pooled to find what is normal for a time of day
        public static readonly double[] NightWeights = { 0.5, 0.3, 0.2 }; // how much last night, the night before and the one before that count
        static readonly double[] Slope = { 0, 0.3, 0.6, 1.0, 1.6 }, SlopeP = { 0.35, 0.2, 0.2, 0.15, 0.1 }; // points of freshness lost per hour short
        public const double TrustUp = 0.5, TrustDown = 0.25; // how much they count where they say you need more, and where they say you need less

        public class Result
        {
            public bool Ready;              // there is a figure to suggest
            public double Need, Low, High;  // the figure and its likely range, hours (0 while no night is entered)
            public int Nights;              // entered nights that were used
            public int Marked;              // ...of which the check-in said what woke you
            public int Days;                // days with check-ins that could be used
            public double Fresher;          // how much fresher (points on the 1-10 scale) you rated days after nights at or above Need than below it
            public string Status;           // what it rests on and what would make it surer
            public string Note;             // the figure, the range and Status together
        }

        static string Dur(double hours)
        {
            int m = (int)Math.Round(hours * 60);
            return m / 60 + "h" + (m % 60 > 0 ? " " + m % 60 + "m" : "");
        }

        /// One point per usable day: recent sleep (hours) and how fresh you felt that day compared with your usual
        /// for the same hours since waking (points on the 1-10 scale).
        static List<double[]> DayPoints(IList<Night> nights, IList<Feedback.Entry> checks, DateTime now)
        {
            var byDay = new Dictionary<DateTime, Night>();
            foreach (var n in (nights ?? new List<Night>()).Where(x => x != null && x.Valid).OrderBy(x => x.WokeAt)) byDay[n.WokeAt.Date] = n;
            var rated = (checks ?? new List<Feedback.Entry>()).Where(x => x.Score > 0 && x.At <= now && (now - x.At).TotalDays <= WindowDays).ToList();

            Func<double, double> usual = t =>
            {
                double w = 0, sum = 0;
                foreach (var x in rated) { double k = Math.Exp(-(t - x.SinceWake) * (t - x.SinceWake) / (2 * Sigma * Sigma)); w += k; sum += k * x.Score; }
                return sum / w;
            };

            var days = new List<double[]>();
            foreach (var g in rated.GroupBy(x => SleepLog.Today(x.At)))
            {
                Night last;
                if (g.Count() < MinPerDay || !byDay.TryGetValue(g.Key, out last) || last.Assumed) continue; // an assumed night is not a measurement
                double w = 0, sleep = 0;
                for (int k = 0; k < NightWeights.Length; k++)
                {
                    Night n;
                    if (!byDay.TryGetValue(g.Key.AddDays(-k), out n) || n.Assumed) continue;
                    sleep += NightWeights[k] * (k == 0 ? n.Hours : n.TotalHours); // earlier days count their naps; today's come after the fact
                    w += NightWeights[k];
                }
                days.Add(new[] { sleep / w, g.Average(x => x.Score - usual(x.SinceWake)) });
            }
            return days;
        }

        static double Bell(double z) { return Math.Exp(-0.5 * z * z) / 2.5066282746310002; }

        /// The chance that a normal draw is above z (Zelen and Severo's approximation, good to 7 decimals).
        static double Above(double z)
        {
            double t = 1 / (1 + 0.2316419 * Math.Abs(z));
            double q = Bell(z) * t * (0.319381530 + t * (-0.356563782 + t * (1.781477937 + t * (-1.821255978 + t * 1.330274429))));
            return z >= 0 ? q : 1 - q;
        }

        static double Median(IEnumerable<double> v) { var s = v.OrderBy(x => x).ToList(); int n = s.Count; return n % 2 == 1 ? s[n / 2] : (s[n / 2 - 1] + s[n / 2]) / 2; }

        static double[] Tried() { return Enumerable.Range(0, (int)Math.Round((To - From) / Step) + 1).Select(i => From + i * Step).ToArray(); }

        /// How well each amount of sleep explains the lengths of your nights (2 above), as log likelihood.
        static double[] FromNights(List<Night> nights, double[] tried)
        {
            int G = tried.Length, K = Rebound.Length, A = Alarm.Length, F = Free.Length, S = Spread.Length;
            // chances multiplied up for each combination: nights the check-in said something about, and the rest
            var marked = new double[G * K * A * F * S]; var rest = new double[marked.Length];
            for (int i = 0; i < marked.Length; i++) marked[i] = rest[i] = 1;
            // read once: a Night works its figures out from text every time it is asked
            var main = nights.Select(n => n.Hours).ToArray(); var whole = nights.Select(n => n.TotalHours).ToArray(); var date = nights.Select(n => n.WokeAt.Date).ToArray();
            double usual = whole.Average();
            Func<Night, double> bed = n => (n.AsleepAt - n.WokeAt.Date).TotalHours, up = n => n.WokeAt.TimeOfDay.TotalHours;
            double midBed = Median(nights.Select(bed)), midUp = Median(nights.Select(up));
            var fn = new double[S]; var sn = new double[S]; var fa = new double[A]; var sa = new double[A];
            double full = 0; for (int d = 1; d <= 14; d++) full += Math.Exp(-d / RecentDays);
            for (int i = 0; i < nights.Count; i++)
            {
                var n = nights[i]; double w = 0, sum = 0, slept = main[i];
                for (int j = i - 1; j >= 0; j--)
                {
                    double ago = (date[i] - date[j]).TotalDays; if (ago > 14) break;
                    double k = Math.Exp(-ago / RecentDays); w += k; sum += k * whole[j];
                }
                double recent = (sum + (full - w) * usual) / full; // nights that were not entered are taken as your average one
                double late = Math.Max(-2.5, Math.Min(2.5, bed(n) - midBed)) * LateBed;
                for (int a = 0; a < A; a++)
                {
                    double z = up(n) - midUp - Alarm[a];
                    fa[a] = AlarmUsual * Bell(z / AlarmSd[a]) / AlarmSd[a] + (1 - AlarmUsual) * Bell(z / OtherSd) / OtherSd;
                    sa[a] = AlarmUsual * Above(z / AlarmSd[a]) + (1 - AlarmUsual) * Above(z / OtherSd);
                }
                int at = 0; bool self1 = n.WokeBy == Night.Self, woken1 = n.WokeBy == Night.Woken; var into = self1 || woken1 ? marked : rest;
                for (int g = 0; g < G; g++)
                {
                    double shortBy = Math.Max(0, Math.Min(ReboundMax, tried[g] - recent));
                    for (int k = 0; k < K; k++)
                    {
                        double mean = tried[g] + Rebound[k] * shortBy - late;
                        for (int s = 0; s < S; s++) { double z = (slept - mean) / Spread[s]; fn[s] = Bell(z) / Spread[s]; sn[s] = Above(z); }
                        for (int a = 0; a < A; a++)
                            for (int f = 0; f < F; f++)
                                for (int s = 0; s < S; s++)
                                {
                                    double self = Free[f] * fn[s] + (1 - Free[f]) * fn[s] * sa[a]; // you woke before any alarm
                                    double woken = (1 - Free[f]) * fa[a] * sn[s];                    // the alarm came first: you would have slept on
                                    double p = self1 ? (1 - Slip) * self + Slip * woken : woken1 ? (1 - Slip) * woken + Slip * self : self + woken;
                                    into[at++] *= (1 - Slip) * p + Slip / 8; // never below 0.003, so 60 nights stay far inside what a double can hold
                                }
                    }
                }
            }
            // add up over everything but the need itself
            double known = nights.Count(n => n.WokeBy != 0) / (double)nights.Count;
            var r = new double[G]; int block = K * A * F * S;
            var log = new double[marked.Length]; for (int i = 0; i < log.Length; i++) log[i] = Math.Log(marked[i]) + TrustUnmarked * Math.Log(rest[i]);
            double top = log.Max();
            for (int g = 0; g < G; g++)
            {
                double sum = 0; int at = g * block;
                for (int k = 0; k < K; k++) for (int a = 0; a < A; a++) for (int f = 0; f < F; f++) for (int s = 0; s < S; s++)
                    sum += ReboundP[k] * AlarmP[a] * FreeP[f] * SpreadP[s] * Math.Exp(log[at++] - top);
                r[g] = Math.Log(Math.Max(sum, 1e-300));
            }
            int best = Array.IndexOf(r, r.Max()); double peak = r[best];
            for (int g = best + 1; g < G; g++) r[g] = peak + (r[g] - peak) * (known + (1 - known) * TrustUnmarkedLow);
            return r;
        }

        /// The same for how fresh you felt (3 above): freshness rises with sleep up to the need and is level beyond it.
        static double[] FromCheckIns(List<double[]> days, double[] tried)
        {
            var r = new double[tried.Length]; int n = days.Count;
            if (n < MinDays) return r;
            for (int g = 0; g < tried.Length; g++)
            {
                double like = 0;
                for (int s = 0; s < Slope.Length; s++)
                {
                    var left = days.Select(d => d[1] - Slope[s] * Math.Min(d[0], tried[g])).ToList(); double m = left.Average();
                    like += SlopeP[s] * Math.Pow((left.Sum(x => (x - m) * (x - m)) + 0.1) / n, -(n - 1) / 2.0);
                }
                r[g] = Math.Log(like);
            }
            int best = Array.IndexOf(r, r.Max()); double top = r[best];
            for (int g = 0; g < r.Length; g++) r[g] = (r[g] - top) * (g < best ? TrustUp : TrustDown);
            return r;
        }

        static string made; static Result kept; // the last answer, and what it was made from: Corner asks again at every refresh

        /// The estimate, worked out again only when a night, a check-in or the day has changed.
        public static Result Current(IList<Night> nights, IList<Feedback.Entry> checks, DateTime now)
        {
            long mark = 17;
            foreach (var x in checks) mark = unchecked(mark * 31 + x.At.Ticks + x.Score);
            foreach (var n in nights) mark = unchecked(((mark * 31 + n.AsleepAt.Ticks) * 31 + n.WokeAt.Ticks) * 31 + (long)(n.TotalHours * 3600) * 4 + n.WokeBy + (n.Assumed ? 1000 : 0));
            string from = mark + "|" + SleepLog.Today(now).Ticks;
            if (from != made) { kept = Build(nights, checks, now); made = from; }
            return kept;
        }

        public static Result Build(IList<Night> nights, IList<Feedback.Entry> checks, DateTime now)
        {
            var r = new Result(); var today = SleepLog.Today(now);
            // sleep after a night shift is cut short by the daylight, not by having had enough (Shifts.cs)
            var used = (nights ?? new List<Night>()).Where(x => x != null && x.Valid && !x.Assumed && x.WokeAt.Date <= today && (today - x.WokeAt.Date).TotalDays < WindowDays && FixedBlocks.NightBefore(x.WokeAt) == null).OrderBy(x => x.WokeAt).ToList();
            r.Nights = used.Count; r.Marked = used.Count(x => x.WokeBy != 0);
            if (used.Count == 0) { r.Status = r.Note = "Corner works out your sleep need from your nights. None are entered yet."; return r; }
            var days = DayPoints(nights, checks, now); r.Days = days.Count;

            var tried = Tried(); var a = FromNights(used, tried); var b = FromCheckIns(days, tried);
            double centre = PriorMean + PriorHabit * (used.Average(x => x.TotalHours) - HabitMean);
            var p = tried.Select((t, i) => a[i] + b[i] - 0.5 * (t - centre) * (t - centre) / (PriorSd * PriorSd)).ToArray();
            double top = p.Max(); p = p.Select(x => Math.Exp(x - top)).ToArray(); double all = p.Sum();
            Func<double, double> mark = share =>
            {   // the amount that this share of the weight lies under
                double sum = 0;
                for (int i = 0; i < p.Length; i++) { double q = p[i] / all; if (sum + q >= share) return tried[i] - Step / 2 + Step * (share - sum) / q; sum += q; }
                return To;
            };
            double mean = tried.Select((t, i) => t * p[i]).Sum() / all, low = mark(0.1), high = mark(0.9);
            r.Need = Math.Max(Floor, Math.Round(mean / Round) * Round);
            r.Low = Math.Min(r.Need, Math.Max(Floor, Math.Round(low * 12) / 12)); r.High = Math.Max(r.Need, Math.Round(high * 12) / 12); // to five minutes
            var over = days.Where(d => d[0] >= r.Need - 1e-9).ToList(); var under = days.Where(d => d[0] < r.Need - 1e-9).ToList();
            if (over.Count >= 3 && under.Count >= 3) r.Fresher = over.Average(d => d[1]) - under.Average(d => d[1]);

            bool enough = used.Count >= MinNights, narrow = high - low <= MaxRange;
            r.Ready = enough && narrow && r.Marked >= MinMarked;
            r.Status = "From " + used.Count + (used.Count == 1 ? " night" : " nights") + (r.Marked > 0 ? ", " + r.Marked + " of them with what woke you" : "") + "."
                + (r.Ready ? "" : !enough ? " Corner suggests a figure once " + MinNights + " nights are entered." : r.Marked < MinMarked ? " Say in the morning check-in what woke you and it gets surer: " + r.Marked + " of " + MinMarked + " so far." : " Not narrow enough to suggest yet: a few nights with no alarm would narrow it.");
            r.Note = "Best estimate of your need: " + Dur(r.Need) + ", likely between " + Dur(r.Low) + " and " + Dur(r.High) + ". " + r.Status;
            return r;
        }

        public const int DeclineDays = 14;      // after "Keep mine", the suggestion waits this many days...
        public const double DeclineMove = 0.25; // ...unless the estimate moves this many hours (15 minutes) from the one turned down

        /// Whether to put the suggestion in front of you: there is a figure, it is 15 minutes or more from your setting, and
        /// it was not turned down in the last two weeks (a new figure 15 minutes or more from the one turned down is asked at once).
        /// `declinedOn` is the day "Keep mine" was pressed (DateTime.ToOADate), 0 if never or not recorded.
        public static bool ShouldOffer(Result h, double current, double declinedNeed, double declinedOn, DateTime today)
        {
            if (h == null || !h.Ready || Math.Abs(h.Need - current) < DeclineMove - 0.001) return false;
            if (declinedNeed <= 0 || declinedOn <= 0) return true;
            return (today.Date - DateTime.FromOADate(declinedOn).Date).TotalDays >= DeclineDays || Math.Abs(h.Need - declinedNeed) >= DeclineMove - 0.001;
        }

        /// The one line of evidence under the suggestion.
        public static string Evidence(Result h)
        {
            string pts = h.Fresher >= 0.45 ? " You also rated your energy about " + h.Fresher.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " points higher after nights of " + Dur(h.Need) + " or more." : "";
            return "From how long you slept over " + h.Nights + " nights, and how much longer after short ones. Likely between " + Dur(h.Low) + " and " + Dur(h.High) + "." + pts;
        }
    }
}
