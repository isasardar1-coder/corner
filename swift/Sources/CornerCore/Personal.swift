// Port of windows/src/Personal.cs: your own energy curve, what the 1-10 check-ins say about you on top of the sleep
// model (Energy.swift).
import Foundation

/// Learns how your ratings differ from the sleep model. A rating is taken to be
///   your level (with a slow drift over the weeks) + your scale x the model's curve
///   + a smooth difference by hours since waking + a smooth difference by the clock + chance.
/// All of it is worked out together (Gaussian-process regression, solved exactly), so nothing has to be switched on
/// by a count: with few check-ins every part stays near the model, and each part moves only as far as the check-ins
/// support. Hours since waking and the clock are kept apart, so a day you wake at 5 is not read like one you wake at 8.
/// Everything tunable is here. The figures are in points of the 1-10 scale unless said otherwise.
public enum Personal {
    public static let level: Double = 7.0       // the rating expected at a curve level of mid, and how far people differ from it
    public static let levelSd: Double = 2.0
    public static let mid: Double = 0.40        // the curve level the scale turns around
    public static let scale: Double = 9.0       // points per 1.0 on the curve, and how far people differ
    public static let scaleSd: Double = 3.6
    public static let scaleMin: Double = 4.0
    public static let scaleMax: Double = 20.0
    public static let wakeSd: Double = 0.6      // the difference by hours since waking: its size, and how many hours wide it is
    public static let wakeWidth: Double = 2.0
    public static let clockSd: Double = 0.6     // the same by the clock
    public static let clockWidth: Double = 1.75
    public static let driftSd: Double = 0.6     // how your use of the scale wanders, and over how many days
    public static let driftDays: Double = 30
    public static let noise: Double = 0.85      // how much a rating varies for no reason the model knows
    public static let useMax = 240              // the latest this-many check-ins are used

    public struct Obs {
        public let at: Date
        public let score: Double
        public let model: Double      // the untuned curve at that moment (0-1)
        public let sinceWake: Double
    }

    static func hour(_ t: Date) -> Double { return t.timeOfDay / 3600 }

    static func wakeK(_ d: Double) -> Double { return wakeSd * wakeSd * exp(-d * d / (2 * wakeWidth * wakeWidth)) }

    static func clockK(_ x: Double) -> Double {
        var d: Double = abs(x).truncatingRemainder(dividingBy: 24)
        if d > 12 { d = 24 - d } // 23:00 and 01:00 are two hours apart
        return clockSd * clockSd * exp(-d * d / (2 * clockWidth * clockWidth))
    }

    static func driftK(_ x: Date, _ y: Date) -> Double {
        let days: Double = abs(x.timeIntervalSince(y)) / 86400
        return driftSd * driftSd * exp(-days / driftDays)
    }

    public final class Fit {
        let o: [Obs]
        let clocks: [Double]     // the clock hour of each check-in
        let a: [Double]          // the weight each one gets
        public let slope: Double // your points per 1.0 on the curve
        public var count: Int { return o.count }

        init(_ obs: [Obs]) {
            let n: Int = obs.count
            let hours: [Double] = obs.map { Personal.hour($0.at) }
            let varLevel: Double = levelSd * levelSd
            let varScale: Double = scaleSd * scaleSd
            var y = [Double](repeating: 0, count: n)
            var k = [[Double]](repeating: [Double](repeating: 0, count: n), count: n)
            for i in 0..<n {
                let mi: Double = obs[i].model - mid
                y[i] = obs[i].score - level - scale * mi
                for j in 0...i {
                    let mj: Double = obs[j].model - mid
                    var v: Double = varLevel + varScale * mi * mj
                    v += wakeK(obs[i].sinceWake - obs[j].sinceWake)
                    v += clockK(hours[i] - hours[j])
                    v += driftK(obs[i].at, obs[j].at)
                    if i == j { v += noise * noise }
                    k[i][j] = v
                }
            }
            let w: [Double] = Personal.solve(&k, y)
            var s = 0.0
            for i in 0..<n { s += w[i] * (obs[i].model - mid) }
            o = obs
            clocks = hours
            a = w
            slope = max(scaleMin, min(scaleMax, scale + varScale * s))
        }

        /// How far you differ from the model at this moment of a day (points).
        func differ(_ sinceWake: Double, _ clock: Double) -> Double {
            var s = 0.0
            for i in 0..<o.count { s += a[i] * (wakeK(sinceWake - o[i].sinceWake) + clockK(clock - clocks[i])) }
            return s
        }

        /// The average of that over a day, taken from half an hour to 15 and a half hours after waking.
        func dayMean(_ wake: Date) -> Double {
            let h: Double = Personal.hour(wake)
            var s = 0.0
            for i in 1...31 {
                let t: Double = Double(i) * 0.5
                s += differ(t, h + t)
            }
            return s / 31
        }

        /// What to add to the model's curve on a day that starts at `wake`, by hours since waking (0-1 units). It averages
        /// nothing over the day: it changes the shape. How high you rate yourself in general is in rating.
        public func correction(_ wake: Date) -> (Double) -> Double {
            let mean: Double = dayMean(wake)
            let h: Double = Personal.hour(wake)
            let most: Double = Tuning.maxShift
            return { (t: Double) -> Double in
                let off: Double = (self.differ(t, h + t) - mean) / self.slope
                return max(-most, min(most, off))
            }
        }

        /// The rating (1-10) you would give at `now` when the corrected curve stands at `curve`, on a day that started at `wake`.
        public func rating(_ curve: Double, _ wake: Date, _ now: Date) -> Double {
            return base(wake, now) + slope * (curve - mid)
        }

        /// The part of the rating that does not hang on the curve.
        func base(_ wake: Date, _ now: Date) -> Double {
            var s: Double = level + dayMean(wake)
            let varLevel: Double = levelSd * levelSd
            for i in 0..<o.count { s += a[i] * (varLevel + driftK(now, o[i].at)) }
            return s
        }
    }

    /// Solves k x = y for a symmetric positive matrix of which the lower half is filled in (Cholesky; k is overwritten).
    static func solve(_ k: inout [[Double]], _ y: [Double]) -> [Double] {
        let n: Int = y.count
        var x: [Double] = y
        for j in 0..<n {
            let rowJ: [Double] = k[j]
            var d: Double = rowJ[j]
            for m in 0..<j { d -= rowJ[m] * rowJ[m] }
            d = sqrt(max(d, 1e-9))
            k[j][j] = d
            if j + 1 < n {
                for i in (j + 1)..<n {
                    var s: Double = k[i][j]
                    for m in 0..<j { s -= k[i][m] * rowJ[m] }
                    k[i][j] = s / d
                }
            }
        }
        for i in 0..<n {
            for m in 0..<i { x[i] -= k[i][m] * x[m] }
            x[i] /= k[i][i]
        }
        for i in stride(from: n - 1, through: 0, by: -1) {
            if i + 1 < n {
                for m in (i + 1)..<n { x[i] -= k[m][i] * x[m] }
            }
            x[i] /= k[i][i]
        }
        return x
    }

    /// The check-ins as the model sees them now: the curve is worked out again for each day from the sleep log, so a night
    /// corrected later, a changed sleep need or a newer version of the model counts for old check-ins too.
    public static func observe(_ all: [Feedback.Entry], _ nights: [Night], _ need: Double, _ now: Date) -> [Obs] {
        var days: [Date: EnergyDay?] = [:]
        return observe(all, nights, need, now, &days)
    }

    /// `days`: curves already worked out, kept by the caller.
    static func observe(_ all: [Feedback.Entry], _ nights: [Night], _ need: Double, _ now: Date, _ days: inout [Date: EnergyDay?]) -> [Obs] {
        var list: [Obs] = []
        let window = Double(Tuning.windowDays)
        let used: [Feedback.Entry] = all.filter { x in x.score > 0 && x.at <= now && now.timeIntervalSince(x.at) / 86400 <= window }
        for x in stableSorted(used, { p, q in p.at < q.at }) {
            let day: Date = SleepLog.today(x.at)
            var curve: EnergyDay? = nil
            if let had = days[day] {
                curve = had
            } else {
                curve = EnergyModel.build(nights, need: need, day: day)
                days.updateValue(curve, forKey: day)
            }
            if let e = curve, x.at >= e.wake {
                list.append(Obs(at: x.at, score: Double(x.score), model: e.rawAt(x.at), sinceWake: x.at.timeIntervalSince(e.wake) / 3600))
            } else if x.predicted > 0 {
                list.append(Obs(at: x.at, score: Double(x.score), model: x.predicted, sinceWake: x.sinceWake))
            }
        }
        return list.count > useMax ? Array(list[(list.count - useMax)...]) : list
    }

    public static let typedDays: Double = 1      // a percentage you typed in counts fully at once and fades over about this many days...
    public static let typedShrink: Double = 0.1  // ...(by then the check-ins say it better); this keeps one slip of the finger from counting for all

    /// The energy percentage: the rating you would give now (1-10) as 0-1. A percentage you typed in lately moves it further.
    public static func percent(_ fit: Fit, _ curve: Double, _ wake: Date, _ now: Date, _ typed: [Calibration.Entry]) -> Double {
        let from: Double = fit.base(wake, now)
        func says(_ c: Double) -> Double { return max(0, min(1, (from + fit.slope * (c - mid) - 1) / 9)) }
        var w = 0.0
        var off = 0.0
        for x in typed where x.at <= now {
            let ago: Double = now.timeIntervalSince(x.at) / 86400
            let k: Double = exp(-ago / typedDays)
            w += k
            off += k * (x.felt - says(x.model))
        }
        return max(0, min(1, says(curve) + off / (max(1, w) + typedShrink)))
    }

    /// The number on the energy card, 0-1. Until there are enough check-ins (or with tuning off) it is the curve's level,
    /// matched to the percentages you typed (`typed`). It uses the fit the curve was last worked out with.
    public static func now(_ e: EnergyDay, _ now: Date, _ typed: [Calibration.Entry]) -> Double {
        guard Tuning.on, let fit = Tuning.fit else { return Calibration.map(e.allAt(now), typed, now) }
        return percent(fit, e.allAt(now), e.wake, now, typed)
    }

    public static func learn(_ obs: [Obs]) -> Fit? { return obs.isEmpty ? nil : Fit(obs) }
}
