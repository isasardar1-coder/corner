// Port of Corner.Core/src/Checks.cs: energy check-ins 1 to 10 (Feedback; checkins.csv beside tasks.json)
// and tuning the curve from them (Tuning).
import Foundation

// ---------------------------------------------------------------- check-in log (checkins.csv, beside tasks.json)

/// "How fresh do you feel?" answers, 1 (drained) to 10 (fresh), and when to ask.
public enum Feedback {
    public static let intensiveDays = 14              // days of frequent asking, counted from the first check-in
    public static let intensiveEvery: Double = 1.5    // hours between prompts during those days
    public static let intensiveMax = 8                // prompts per day during those days
    public static let normalEvery: Double = 3.0       // afterwards: hours between prompts
    public static let normalMax = 4                   // afterwards: prompts per day
    public static let firstAfterWake: Double = 0.25   // hours after waking before the first prompt
    public static let idleMax: Double = 120           // seconds without keyboard or mouse before you count as away
    public static let settledMin: Double = 5          // minutes back at the computer before a prompt may appear

    public final class Entry {
        public var at: Date
        public var score: Int          // 1-10; 0 = dismissed
        public var predicted: Double   // what the untuned model said for that moment (0-1)
        public var sinceWake: Double   // hours since the final wake-up

        public init(at: Date, score: Int, predicted: Double = 0, sinceWake: Double = 0) {
            self.at = at
            self.score = score
            self.predicted = predicted
            self.sinceWake = sinceWake
        }
    }

    static var file: String { return Store.path("checkins.csv") }
    static let head = "time,score,predicted,hours_since_wake,active_min_today,active_min_session"

    public static func read() -> [Entry] {
        var list: [Entry] = []
        guard let lines = Store.readLines(file) else { return list }
        for line in lines {
            let p = line.components(separatedBy: ",")
            guard p.count >= 2, let t = CornerTime.parse(p[0]) else { continue }
            var score = Int(p[1].trimmed) ?? 0
            if score < 1 || score > 10 { score = 0 }
            var pred = 0.0
            var since = 0.0
            if p.count > 2 { pred = Double(p[2].trimmed) ?? 0 }
            if p.count > 3 { since = Double(p[3].trimmed) ?? 0 }
            list.append(Entry(at: t, score: score, predicted: pred, sinceWake: since))
        }
        return list
    }

    /// True when it is time to ask again: often in the first two weeks, then a few times a day.
    public static func due(_ now: Date, _ e: EnergyDay?) -> Bool {
        guard let e = e else { return false }
        if now < e.wake.addingHours(firstAfterWake) || now > e.bed { return false }
        let all = read()
        let todayKey = SleepLog.today(now)
        let today = all.filter { SleepLog.today($0.at) == todayKey }
        var intensive = all.isEmpty
        if !all.isEmpty {
            var earliest = all[0].at
            for x in all where x.at < earliest { earliest = x.at }
            intensive = now.timeIntervalSince(earliest) / 86400 < Double(intensiveDays)
        }
        var latest = Date.distantPast
        for x in today where x.at > latest { latest = x.at }
        let maxCount = intensive ? intensiveMax : normalMax
        let every = intensive ? intensiveEvery : normalEvery
        return today.count < maxCount && now.timeIntervalSince(latest) / 3600 >= every
    }

    /// Appends one answer ("1".."10", or "0" when dismissed) to checkins.csv.
    public static func log(_ now: Date, _ answer: String, _ e: EnergyDay?, activeToday: Double = 0, activeSession: Double = 0) {
        var line = CornerTime.format(now) + "," + answer + ","
        if let e = e { line += NetFormat.fixed(e.rawAt(now), 3) }
        line += ","
        if let e = e { line += NetFormat.fixed(now.timeIntervalSince(e.wake) / 3600, 2) }
        line += "," + NetFormat.plain(NetFormat.round(activeToday)) + "," + NetFormat.plain(NetFormat.round(activeSession))
        let fresh = !FileManager.default.fileExists(atPath: file)
        Store.appendText(file, (fresh ? head + "\r\n" : "") + line + "\r\n")
    }
}

// ---------------------------------------------------------------- tuning the curve from the check-ins

/// The curve's tuning: the fit of your check-ins (Personal.swift), kept until something it was made from changes. The curve
/// takes the correction at each peak and at the dip only, and eases between them, so it stays smooth
/// (EnergyModel.reshape in Energy.swift). Nothing is changed until there are enough check-ins.
public enum Tuning {
    public static let minRatings = 5              // check-ins needed before the curve and the percentage follow them
    public static let windowDays = 60             // only check-ins from the last this-many days are used
    public static let maxShift: Double = 0.20     // the most the curve may be moved at any point (the curve spans roughly 0.3)

    public static var count = 0                   // check-ins available for tuning

    static var fit: Personal.Fit? = nil           // the fit in use, and what it was made from
    static var made: Int? = nil
    static var days: [Date: EnergyDay?] = [:]     // the model's curve for each day with check-ins, while the sleep log and the need stay the same
    static var daysOf: Int? = nil

    /// A mark that changes when any night does.
    static func mark(nights: [Night]) -> Int {
        var h = Hasher()
        for n in nights {
            h.combine(n.asleep); h.combine(n.woke); h.combine(n.assumed); h.combine(n.wokeBy)
            for p in n.periods ?? [] { h.combine(p.asleep); h.combine(p.woke) }
            h.combine(n.naps?.count ?? 0)
            for p in n.naps ?? [] { h.combine(p.asleep); h.combine(p.woke) }
        }
        return h.finalize()
    }

    /// The same for the check-ins.
    static func mark(checks: [Feedback.Entry]) -> Int {
        var h = Hasher()
        for x in checks { h.combine(x.at); h.combine(x.score) }
        return h.finalize()
    }

    /// The same for the shifts, which move bedtimes and the rhythm.
    static func mark(blocks: [FixedBlock]) -> Int {
        var h = Hasher()
        for b in blocks where b.shift { h.combine(b.days); h.combine(b.start); h.combine(b.end) }
        return h.finalize()
    }

    /// The fit of your check-ins as of now, or nil while there are too few.
    public static func current(_ now: Date) -> Personal.Fit? {
        let all: [Feedback.Entry] = Feedback.read()
        let nights: [Night] = SleepLog.data.nights
        let need: Double = Settings.get("SleepNeed", EnergyModel.defaultNeed)
        var hs = Hasher()
        hs.combine(mark(nights: nights))
        hs.combine(mark(blocks: FixedBlocks.all))
        hs.combine(need)
        let sleep: Int = hs.finalize()
        var hf = Hasher()
        hf.combine(sleep)
        hf.combine(mark(checks: all))
        hf.combine(SleepLog.today(now))
        let from: Int = hf.finalize()
        if sleep != daysOf { days = [:]; daysOf = sleep }
        if from != made {
            let obs: [Personal.Obs] = Personal.observe(all, nights, need, now, &days)
            count = obs.count
            fit = obs.count < minRatings ? nil : Personal.learn(obs)
            made = from
        }
        return fit
    }

    public static var on: Bool { return Settings.get("Tune", 1) > 0.5 } // "Tune" = 0 in settings.json switches it off

    /// The correction for a day that starts at a given wake-up, or nil.
    public static func active(_ now: Date) -> ((Date) -> (Double) -> Double)? {
        guard let f = current(now), on else { return nil }
        return { (wake: Date) -> (Double) -> Double in f.correction(wake) }
    }
}
