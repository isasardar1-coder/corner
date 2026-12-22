// Port of windows/src/Need.cs: estimating your sleep need from the sleep log, helped by the 1-10 check-ins (NeedEstimate).
import Foundation

/// Works out how much sleep you seem to need. Every amount from `from` to `to` is weighed against three things:
///  1. what is usual for adults, and your own average (prior...): all there is on the first morning, and soon outweighed;
///  2. how long you sleep. A night you wake from by yourself lasts about your need, longer when the nights before were short,
///     and a little shorter when you went to bed late. A night ended by an alarm (or a child, or work) only says that you
///     would have slept at least that long. The morning check-in can say which it was (Night.wokeBy). Where it does not,
///     both are weighed: waking at the same clock time whatever your bedtime looks like an alarm, the same length does not;
///  3. how fresh you rate yourself after longer and shorter nights. This counts for less, because people short on sleep for
///     weeks stop noticing it, and least of all when it says that little sleep is enough.
/// The answer is a figure with the range it lies in 4 times out of 5. It is suggested once the range is narrow enough;
/// the Need setting changes only when you accept it. Everything tunable is here.
public enum NeedEstimate {
    public static let windowDays = 60         // only days this recent are used
    public static let minNights = 14          // entered nights needed before a figure is suggested
    public static let maxRange: Double = 1.0  // hours; while the likely range is wider than this, it is shown but not suggested
    public static let from: Double = 5.5      // the amounts of sleep that are weighed
    public static let to: Double = 10.5
    public static let step: Double = 0.125
    public static let floor: Double = 7.0     // never suggests less: the least that is advised for adults
    public static let quarter: Double = 0.25  // the figure is given to the quarter hour

    // 1. before anything is known about you
    public static let priorMean: Double = 8.2   // hours; what adults turn out to need, and how far they differ
    public static let priorSd: Double = 0.7
    public static let priorHabit: Double = 0.35 // someone who sleeps an hour more than habitMean needs this much more on average
    public static let habitMean: Double = 7.4

    // 2. the sleep log. Each list holds the values that are weighed, with how likely each is beforehand.
    static let rebound: [Double] = [0, 0.5, 1, 1.5, 2]              // extra sleep per hour that recent nights were short on average
    static let reboundP: [Double] = [0.15, 0.25, 0.3, 0.2, 0.1]
    static let spread: [Double] = [0.45, 0.7, 1.0]                  // hours; how much natural nights differ for no known reason
    static let spreadP: [Double] = [0.3, 0.45, 0.25]
    static let free: [Double] = [0.05, 0.2, 0.4, 0.65, 0.9]         // share of nights with no alarm
    static let freeP: [Double] = [0.15, 0.25, 0.25, 0.2, 0.15]
    static let alarm: [Double] = [-0.7, 0, 0.7, -0.7, 0, 0.7]       // hours; the usual alarm against your middle wake-up time...
    static let alarmSd: [Double] = [0.3, 0.3, 0.3, 0.8, 0.8, 0.8]   // ...and how close to it you get up
    static let alarmP: [Double] = [0.15, 0.3, 0.15, 0.1, 0.2, 0.1]
    public static let otherSd: Double = 1.8          // hours; how far from it the other alarms are...
    public static let alarmUsual: Double = 0.65      // ...and the share that are usual ones
    public static let reboundMax: Double = 2.0       // hours of recent shortfall beyond which nights do not get longer
    public static let recentDays: Double = 4.0       // how far back "recent nights" reach: a night counts for 1/e after this many days
    public static let lateBed: Double = 0.3          // hours a natural night is shorter for every hour you go to bed later than usual
    public static let slip: Double = 0.03            // chance that a night was entered wrongly, or the wrong button pressed
    public static let trustUnmarked: Double = 0.6    // how much a night counts when the check-in did not say what ended it...
    public static let trustUnmarkedLow: Double = 0.4 // ...and how much of that is left where such nights say you need less: an alarm at about the same time every day can look like having had enough
    public static let minMarked = 7                  // nights the check-in must have said it for before a figure is suggested

    // 3. the check-ins
    public static let minDays = 7             // days needed before they count...
    public static let minPerDay = 2           // ...each with an entered night and at least this many check-ins
    public static let sigma: Double = 1.5     // hours; how widely scores are pooled to find what is normal for a time of day
    public static let nightWeights: [Double] = [0.5, 0.3, 0.2] // how much last night, the night before and the one before that count
    static let slope: [Double] = [0, 0.3, 0.6, 1.0, 1.6]       // points of freshness lost per hour short
    static let slopeP: [Double] = [0.35, 0.2, 0.2, 0.15, 0.1]
    public static let trustUp: Double = 0.5   // how much they count where they say you need more...
    public static let trustDown: Double = 0.25 // ...and where they say you need less

    public final class Result {
        public var ready: Bool = false    // there is a figure to suggest
        public var need: Double = 0       // the figure and its likely range, hours (0 while no night is entered)
        public var low: Double = 0
        public var high: Double = 0
        public var nights: Int = 0        // entered nights that were used
        public var marked: Int = 0        // ...of which the check-in said what woke you
        public var days: Int = 0          // days with check-ins that could be used
        public var fresher: Double = 0    // how much fresher (points on the 1-10 scale) you rated days after nights at or above need than below it
        public var status: String = ""    // what it rests on and what would make it surer
        public var note: String = ""      // the figure, the range and status together
        public init() {}
    }

    static func dur(_ hours: Double) -> String {
        let m = Int(NetFormat.round(hours * 60))
        return String(m / 60) + "h" + (m % 60 > 0 ? " " + String(m % 60) + "m" : "")
    }

    static func average(_ v: [Double]) -> Double {
        var s = 0.0
        for x in v { s += x }
        return s / Double(v.count)
    }

    /// One point per usable day: recent sleep (hours) and how fresh you felt that day compared with your usual
    /// for the same hours since waking (points on the 1-10 scale).
    static func dayPoints(_ nights: [Night]?, _ checks: [Feedback.Entry]?, _ now: Date) -> [[Double]] {
        var byDay: [Date: Night] = [:]
        let ordered = stableSorted((nights ?? []).filter { $0.valid }) { $0.wokeAt < $1.wokeAt }
        for n in ordered { byDay[n.wokeAt.dateOnly] = n }
        let window = Double(windowDays)
        let rated = (checks ?? []).filter { $0.score > 0 && $0.at <= now && now.timeIntervalSince($0.at) / 86400 <= window }

        func usual(_ t: Double) -> Double {
            var w = 0.0
            var sum = 0.0
            for x in rated {
                let k = exp(-(t - x.sinceWake) * (t - x.sinceWake) / (2 * sigma * sigma))
                w += k
                sum += k * Double(x.score)
            }
            return sum / w
        }

        // group by the day as Corner counts it, in order of first appearance (LINQ GroupBy)
        var keys: [Date] = []
        var groups: [Date: [Feedback.Entry]] = [:]
        for x in rated {
            let k = SleepLog.today(x.at)
            if groups[k] == nil { keys.append(k); groups[k] = [] }
            groups[k]?.append(x)
        }

        var days: [[Double]] = []
        for key in keys {
            let g = groups[key] ?? []
            guard g.count >= minPerDay, let last = byDay[key], !last.assumed else { continue } // an assumed night is not a measurement
            var w = 0.0
            var sleep = 0.0
            for k in 0..<nightWeights.count {
                guard let n = byDay[key.addingDays(-k)], !n.assumed else { continue }
                sleep += nightWeights[k] * (k == 0 ? n.hours : n.totalHours) // earlier days count their naps; today's come after the fact
                w += nightWeights[k]
            }
            var diff = 0.0
            for x in g { diff += Double(x.score) - usual(x.sinceWake) }
            days.append([sleep / w, diff / Double(g.count)])
        }
        return days
    }

    static func bell(_ z: Double) -> Double { return exp(-0.5 * z * z) / 2.5066282746310002 }

    /// The chance that a normal draw is above z (Zelen and Severo's approximation, good to 7 decimals).
    static func above(_ z: Double) -> Double {
        let t: Double = 1 / (1 + 0.2316419 * abs(z))
        var p: Double = -1.821255978 + t * 1.330274429
        p = 1.781477937 + t * p
        p = -0.356563782 + t * p
        p = 0.319381530 + t * p
        let q: Double = bell(z) * t * p
        return z >= 0 ? q : 1 - q
    }

    static func median(_ v: [Double]) -> Double {
        let s = v.sorted()
        let n = s.count
        return n % 2 == 1 ? s[n / 2] : (s[n / 2 - 1] + s[n / 2]) / 2
    }

    static func amounts() -> [Double] {
        let n = Int(NetFormat.round((to - from) / step))
        return (0...n).map { from + Double($0) * step }
    }

    static func indexOfMax(_ v: [Double]) -> Int {
        var best = 0
        for i in 0..<v.count where v[i] > v[best] { best = i }
        return best
    }

    /// How well each amount of sleep explains the lengths of your nights (2 above), as log likelihood.
    static func fromNights(_ nights: [Night], _ tried: [Double]) -> [Double] {
        let G = tried.count, K = rebound.count, A = alarm.count, F = free.count, S = spread.count
        let size = G * K * A * F * S
        // chances multiplied up for each combination: nights the check-in said something about, and the rest
        var marked = [Double](repeating: 1, count: size)
        var rest = [Double](repeating: 1, count: size)
        // read once: a Night works its figures out from text every time it is asked
        let main: [Double] = nights.map { $0.hours }
        let whole: [Double] = nights.map { $0.totalHours }
        let date: [Date] = nights.map { $0.wokeAt.dateOnly }
        let bed: [Double] = nights.map { $0.asleepAt.timeIntervalSince($0.wokeAt.dateOnly) / 3600 }
        let up: [Double] = nights.map { $0.wokeAt.timeOfDay / 3600 }
        let usual: Double = average(whole)
        let midBed: Double = median(bed)
        let midUp: Double = median(up)
        var fn = [Double](repeating: 0, count: S)
        var sn = [Double](repeating: 0, count: S)
        var fa = [Double](repeating: 0, count: A)
        var sa = [Double](repeating: 0, count: A)
        var full = 0.0
        for d in 1...14 { full += exp(-Double(d) / recentDays) }

        for i in 0..<nights.count {
            var w = 0.0
            var sum = 0.0
            let slept: Double = main[i]
            var j = i - 1
            while j >= 0 {
                let ago = Double(CornerTime.days(from: date[j], to: date[i]))
                if ago > 14 { break }
                let k: Double = exp(-ago / recentDays)
                w += k
                sum += k * whole[j]
                j -= 1
            }
            let recent: Double = (sum + (full - w) * usual) / full // nights that were not entered are taken as your average one
            let late: Double = max(-2.5, min(2.5, bed[i] - midBed)) * lateBed
            for a in 0..<A {
                let z: Double = up[i] - midUp - alarm[a]
                let near: Double = bell(z / alarmSd[a]) / alarmSd[a]
                let far: Double = bell(z / otherSd) / otherSd
                fa[a] = alarmUsual * near + (1 - alarmUsual) * far
                sa[a] = alarmUsual * above(z / alarmSd[a]) + (1 - alarmUsual) * above(z / otherSd)
            }
            let by: Int = nights[i].wokeBy
            let self1: Bool = by == Night.bySelf
            let woken1: Bool = by == Night.woken
            var at = 0
            func weigh(_ into: inout [Double]) {
                into.withUnsafeMutableBufferPointer { buf in
                    for g in 0..<G {
                        let shortBy: Double = max(0, min(reboundMax, tried[g] - recent))
                        for k in 0..<K {
                            let mean: Double = tried[g] + rebound[k] * shortBy - late
                            for s in 0..<S {
                                let z: Double = (slept - mean) / spread[s]
                                fn[s] = bell(z) / spread[s]
                                sn[s] = above(z)
                            }
                            for a in 0..<A {
                                for f in 0..<F {
                                    let open: Double = free[f]
                                    let shut: Double = 1 - open
                                    for s in 0..<S {
                                        let own: Double = open * fn[s] + shut * fn[s] * sa[a] // you woke before any alarm
                                        let cut: Double = shut * fa[a] * sn[s]                // the alarm came first: you would have slept on
                                        var p: Double = own + cut
                                        if self1 { p = (1 - slip) * own + slip * cut }
                                        else if woken1 { p = (1 - slip) * cut + slip * own }
                                        buf[at] *= (1 - slip) * p + slip / 8 // never below 0.003, so 60 nights stay far inside what a double can hold
                                        at += 1
                                    }
                                }
                            }
                        }
                    }
                }
            }
            if self1 || woken1 { weigh(&marked) } else { weigh(&rest) }
        }
        // add up over everything but the need itself
        let said: Int = nights.filter { $0.wokeBy != 0 }.count
        let known: Double = Double(said) / Double(nights.count)
        let block = K * A * F * S
        var logs = [Double](repeating: 0, count: size)
        var top = -Double.infinity
        for i in 0..<size {
            let v: Double = log(marked[i]) + trustUnmarked * log(rest[i])
            logs[i] = v
            if v > top { top = v }
        }
        var r = [Double](repeating: 0, count: G)
        for g in 0..<G {
            var sum = 0.0
            var at = g * block
            for k in 0..<K {
                for a in 0..<A {
                    for f in 0..<F {
                        let before: Double = reboundP[k] * alarmP[a] * freeP[f]
                        for s in 0..<S {
                            sum += before * spreadP[s] * exp(logs[at] - top)
                            at += 1
                        }
                    }
                }
            }
            r[g] = log(max(sum, 1e-300))
        }
        let best = indexOfMax(r)
        let peak: Double = r[best]
        let keep: Double = known + (1 - known) * trustUnmarkedLow
        var g = best + 1
        while g < G {
            r[g] = peak + (r[g] - peak) * keep
            g += 1
        }
        return r
    }

    /// The same for how fresh you felt (3 above): freshness rises with sleep up to the need and is level beyond it.
    static func fromCheckIns(_ days: [[Double]], _ tried: [Double]) -> [Double] {
        var r = [Double](repeating: 0, count: tried.count)
        let n = days.count
        if n < minDays { return r }
        for g in 0..<tried.count {
            var like = 0.0
            for s in 0..<slope.count {
                let left: [Double] = days.map { d in d[1] - slope[s] * min(d[0], tried[g]) }
                let m: Double = average(left)
                var sq = 0.0
                for x in left { sq += (x - m) * (x - m) }
                like += slopeP[s] * pow((sq + 0.1) / Double(n), -Double(n - 1) / 2)
            }
            r[g] = log(like)
        }
        let best = indexOfMax(r)
        let top: Double = r[best]
        for g in 0..<r.count { r[g] = (r[g] - top) * (g < best ? trustUp : trustDown) }
        return r
    }

    static var made: Int? = nil     // the last answer, and what it was made from: Corner asks again at every refresh
    static var kept: Result? = nil

    /// The estimate, worked out again only when a night, a check-in, a shift or the day has changed.
    public static func current(_ nights: [Night], _ checks: [Feedback.Entry], _ now: Date) -> Result {
        var h = Hasher()
        h.combine(Tuning.mark(nights: nights))
        h.combine(Tuning.mark(checks: checks))
        h.combine(Tuning.mark(blocks: FixedBlocks.all))
        h.combine(SleepLog.today(now))
        let from: Int = h.finalize()
        if let k = kept, from == made { return k }
        let r: Result = build(nights, checks, now)
        kept = r
        made = from
        return r
    }

    public static func build(_ nights: [Night]?, _ checks: [Feedback.Entry]?, _ now: Date) -> Result {
        let r = Result()
        let today: Date = SleepLog.today(now)
        // sleep after a night shift is cut short by the daylight, not by having had enough (Shifts.swift)
        let usable: [Night] = (nights ?? []).filter { x in
            if !x.valid || x.assumed { return false }
            let on: Date = x.wokeAt.dateOnly
            return on <= today && CornerTime.days(from: on, to: today) < windowDays && FixedBlocks.nightBefore(x.wokeAt) == nil
        }
        let used: [Night] = stableSorted(usable) { $0.wokeAt < $1.wokeAt }
        r.nights = used.count
        r.marked = used.filter { $0.wokeBy != 0 }.count
        if used.isEmpty {
            r.status = "Corner works out your sleep need from your nights. None are entered yet."
            r.note = r.status
            return r
        }
        let days: [[Double]] = dayPoints(nights, checks, now)
        r.days = days.count

        let tried: [Double] = amounts()
        let a: [Double] = fromNights(used, tried)
        let b: [Double] = fromCheckIns(days, tried)
        let centre: Double = priorMean + priorHabit * (average(used.map { $0.totalHours }) - habitMean)
        var p = [Double](repeating: 0, count: tried.count)
        for i in 0..<tried.count {
            let off: Double = tried[i] - centre
            p[i] = a[i] + b[i] - 0.5 * off * off / (priorSd * priorSd)
        }
        let top: Double = p[indexOfMax(p)]
        var all = 0.0
        for i in 0..<p.count { p[i] = exp(p[i] - top); all += p[i] }
        /// The amount that this share of the weight lies under.
        func mark(_ share: Double) -> Double {
            var sum = 0.0
            for i in 0..<p.count {
                let q: Double = p[i] / all
                if sum + q >= share { return tried[i] - step / 2 + step * (share - sum) / q }
                sum += q
            }
            return to
        }
        var mean = 0.0
        for i in 0..<p.count { mean += tried[i] * p[i] }
        mean /= all
        let low: Double = mark(0.1)
        let high: Double = mark(0.9)
        r.need = max(floor, NetFormat.round(mean / quarter) * quarter)
        r.low = min(r.need, max(floor, NetFormat.round(low * 12) / 12)) // to five minutes
        r.high = max(r.need, NetFormat.round(high * 12) / 12)
        let over: [Double] = days.filter { $0[0] >= r.need - 1e-9 }.map { $0[1] }
        let under: [Double] = days.filter { $0[0] < r.need - 1e-9 }.map { $0[1] }
        if over.count >= 3 && under.count >= 3 { r.fresher = average(over) - average(under) }

        let enough: Bool = used.count >= minNights
        let narrow: Bool = high - low <= maxRange
        r.ready = enough && narrow && r.marked >= minMarked
        var status: String = "From " + String(used.count) + (used.count == 1 ? " night" : " nights")
        if r.marked > 0 { status += ", " + String(r.marked) + " of them with what woke you" }
        status += "."
        if !r.ready {
            if !enough { status += " Corner suggests a figure once " + String(minNights) + " nights are entered." }
            else if r.marked < minMarked { status += " Say in the morning check-in what woke you and it gets surer: " + String(r.marked) + " of " + String(minMarked) + " so far." }
            else { status += " Not narrow enough to suggest yet: a few nights with no alarm would narrow it." }
        }
        r.status = status
        r.note = "Best estimate of your need: " + dur(r.need) + ", likely between " + dur(r.low) + " and " + dur(r.high) + ". " + status
        return r
    }

    public static let declineDays = 14      // after "Keep mine", the suggestion waits this many days...
    public static let declineMove = 0.25    // ...unless the estimate moves this many hours (15 minutes) from the one turned down

    /// The day as a whole number of days since 30 Dec 1899 (DateTime.ToOADate of a date), for settings.json.
    public static func dayNumber(_ d: Date) -> Double {
        let base = CornerTime.calendar.date(from: DateComponents(year: 1899, month: 12, day: 30))!
        return Double(CornerTime.calendar.dateComponents([.day], from: base, to: d.dateOnly).day ?? 0)
    }

    /// Whether to offer the figure: there is one, it is 15 minutes or more from the setting, and it was not turned down
    /// in the last two weeks (a figure 15 minutes or more from the one turned down is offered at once).
    /// `declinedOn` is dayNumber of the day "Keep mine" was pressed, 0 if never. Port of ShouldOffer (Need.cs).
    public static func shouldOffer(_ h: Result?, _ current: Double, _ declinedNeed: Double, _ declinedOn: Double, _ today: Date) -> Bool {
        guard let h = h, h.ready, abs(h.need - current) >= declineMove - 0.001 else { return false }
        if declinedNeed <= 0 || declinedOn <= 0 { return true }
        return dayNumber(today) - declinedOn >= Double(declineDays) || abs(h.need - declinedNeed) >= declineMove - 0.001
    }

    /// The one line of evidence under the suggestion.
    public static func evidence(_ h: Result) -> String {
        var s: String = "From how long you slept over " + String(h.nights) + " nights, and how much longer after short ones. Likely between "
        s += dur(h.low) + " and " + dur(h.high) + "."
        if h.fresher >= 0.45 {
            s += " You also rated your energy about " + NetFormat.optional(h.fresher, 1) + " points higher after nights of " + dur(h.need) + " or more."
        }
        return s
    }
}
