// Port of the model part of windows/src/Shifts.cs: shifts and fixed blocks (blocks.json, beside tasks.json).
// A fixed block (clinic, surgery, rounds) is time Plan my day never fills. A shift is a fixed block that is also
// work you stay awake for: it moves bedtime when it runs late, keeps "today" going through a night, and lets the
// rhythm in the energy curve follow a run of night shifts part of the way. The Settings card and the bands on the
// chart are the app's side (CornerApp/ShiftsView.swift).
import Foundation

public final class FixedBlock: Codable {
    public var id: String
    public var title: String
    public var start: String   // "HH:mm"
    public var end: String     // "HH:mm"; at or before start means it ends the next day (the same time = 24 hours)
    public var days: String    // "daily", "weekdays", "weekends", "mon,wed,fri", or one date "yyyy-MM-dd"
    public var shift: Bool     // work you stay awake for: also shapes the energy curve (left out of the file when false)

    public init(id: String = "", title: String = "", start: String = "", end: String = "", days: String = "", shift: Bool = false) {
        self.id = id; self.title = title; self.start = start; self.end = end; self.days = days; self.shift = shift
    }

    enum CodingKeys: String, CodingKey { case Id, Title, Start, End, Days, Shift }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        id = try c.decodeIfPresent(String.self, forKey: .Id) ?? ""
        title = try c.decodeIfPresent(String.self, forKey: .Title) ?? ""
        start = try c.decodeIfPresent(String.self, forKey: .Start) ?? ""
        end = try c.decodeIfPresent(String.self, forKey: .End) ?? ""
        days = try c.decodeIfPresent(String.self, forKey: .Days) ?? ""
        shift = try c.decodeIfPresent(Bool.self, forKey: .Shift) ?? false
    }

    public func encode(to encoder: Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(days, forKey: .Days)
        try c.encode(end, forKey: .End)
        try c.encode(id, forKey: .Id)
        if shift { try c.encode(shift, forKey: .Shift) }
        try c.encode(start, forKey: .Start)
        try c.encode(title, forKey: .Title)
    }

    /// Start and end as seconds since midnight.
    public var from: TimeInterval { return CornerTime.parseHourMinute(start) ?? 0 }
    public var to: TimeInterval { return CornerTime.parseHourMinute(end) ?? 0 }
    public var once: Bool { return CornerTime.parseDay(days) != nil }

    var valid: Bool {
        return !id.isEmpty && !title.isEmpty && !days.isEmpty && CornerTime.parseHourMinute(start) != nil && CornerTime.parseHourMinute(end) != nil
    }
}

public final class BlockData: Codable {
    public var blocks: [FixedBlock]

    public init(blocks: [FixedBlock] = []) { self.blocks = blocks }

    enum CodingKeys: String, CodingKey { case Blocks }

    public init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        let list = try c.decodeIfPresent([FixedBlock?].self, forKey: .Blocks) ?? []
        blocks = list.compactMap { $0 }
    }

    public func encode(to encoder: Encoder) throws {
        var c = encoder.container(keyedBy: CodingKeys.self)
        try c.encode(blocks, forKey: .Blocks)
    }
}

/// One block on one day, with real start and end times.
public struct BlockSpan {
    public let block: FixedBlock
    public let from: Date
    public let to: Date
    public var shift: Bool { return block.shift }
    public var title: String { return block.title }
    /// A shift that runs through the small hours (it covers nightHour).
    public var night: Bool { return block.shift && FixedBlocks.coversNight(from, to) }
}

public enum FixedBlocks {
    // --- everything tunable
    public static let afterShiftMin = 45                 // minutes from the end of a shift to sleep, when the shift runs past bedtime
    public static let maxShiftDay: Double = 30           // longest waking day allowed when a shift keeps you up (a 24-hour call and the morning before it)
    public static let nightHour: Double = 3              // a shift that covers this clock hour is a night shift
    public static let nightAdaptPerNight: Double = 0.5   // hours the rhythm may follow you later for each night shift in a row before today
    public static let nightAdaptMax: Double = 3.5        // the most the rhythm may move, hours, however long the run (the usual limit is EnergyModel.shiftMax)
    public static let recoveryMinDay: Double = 6         // after a night shift, a day off may be this short (a late wake and an early night)
    public static let shiftDayGraceMin = 120             // "today" stays the day a shift started until this long after it ends
    public static let keepPastDays = 16                  // one-off blocks this many days old are dropped (kept long enough for the 14 nights the model looks back on)

    public static var data: BlockData? = nil
    static var file: String { return Store.path("blocks.json") }

    public static var all: [FixedBlock] {
        if data == nil { load() }
        return data?.blocks ?? []
    }

    public static func load() {
        var d = BlockData()
        if FileManager.default.fileExists(atPath: file) {
            do {
                let bytes = try Data(contentsOf: URL(fileURLWithPath: file))
                d = try JSONDecoder().decode(BlockData.self, from: bytes)
            } catch {
                Store.log(error)
            }
        }
        let oldest: Date = Date().dateOnly.addingDays(-keepPastDays)
        d.blocks.removeAll { b in
            if !b.valid { return true }
            if let on = CornerTime.parseDay(b.days) { return on < oldest }
            return false
        }
        data = d
    }

    public static func save() {
        guard let d = data else { return }
        do {
            try Store.writeAtomically(try Store.encodeJSON(d), file)
        } catch {
            Store.log(error)
        }
    }

    public static func add(_ b: FixedBlock) {
        if data == nil { load() }
        data?.blocks.append(b)
        save()
    }

    public static func remove(_ id: String) {
        if data == nil { load() }
        data?.blocks.removeAll { $0.id == id }
        save()
    }

    // ------------------------------------------------------------ when a block happens

    static let dayNames = ["sun", "mon", "tue", "wed", "thu", "fri", "sat"]

    /// Whether the block starts on this calendar day.
    public static func startsOn(_ b: FixedBlock, _ dayIn: Date) -> Bool {
        let day: Date = dayIn.dateOnly
        let d: String = b.days.lowercased()
        if let on = CornerTime.parseDay(d) { return on == day }
        if d == "daily" { return true }
        let dow: Int = day.dayOfWeek
        let weekend: Bool = dow == 6 || dow == 0
        if d == "weekdays" { return !weekend }
        if d == "weekends" { return weekend }
        return d.components(separatedBy: ",").map { $0.trimmed }.contains(dayNames[dow])
    }

    /// The block's span when it starts on `day`.
    public static func on(_ b: FixedBlock, _ day: Date) -> BlockSpan {
        let from: Date = day.dateOnly.atTimeOfDay(b.from)
        var to: Date = day.dateOnly.atTimeOfDay(b.to)
        if to <= from { to = to.addingDays(1) }
        return BlockSpan(block: b, from: from, to: to)
    }

    /// Every block that overlaps the time from `a` to `b`, in order. `blocks` defaults to the saved ones.
    public static func between(_ a: Date, _ b: Date, _ blocks: [FixedBlock]? = nil) -> [BlockSpan] {
        var list: [BlockSpan] = []
        let src: [FixedBlock] = blocks ?? all
        if src.isEmpty || b <= a { return list }
        var day: Date = a.dateOnly.addingDays(-1)
        let last: Date = b.dateOnly
        while day <= last {
            for x in src where startsOn(x, day) {
                let s: BlockSpan = on(x, day)
                if s.from < b && s.to > a { list.append(s) }
            }
            day = day.addingDays(1)
        }
        return stableSorted(list) { $0.from < $1.from }
    }

    static func coversNight(_ from: Date, _ to: Date) -> Bool {
        var t: Date = from.dateOnly.addingHours(nightHour)
        if t < from { t = t.addingDays(1) }
        return t < to
    }

    /// The day "today" stays on while a shift that started on an earlier day is still running (or ended only a
    /// little while ago): a night shift does not turn into tomorrow at 04:00. Nil when no shift holds the day.
    public static func shiftDay(_ now: Date, _ plainDay: Date) -> Date? {
        let shifts: [FixedBlock] = all.filter { $0.shift }
        if shifts.isEmpty { return nil }
        for s in between(now.addingDays(-2), now.addingMinutes(1), shifts) {
            if s.from > now || now >= s.to.addingMinutes(shiftDayGraceMin) { continue }
            let started: Date = s.from.addingHours(-SleepLog.dayStartsAt).dateOnly
            if started < plainDay { return started }
        }
        return nil
    }

    /// The night shift that ended in the 14 hours before `wake` (you slept after it), or nil.
    public static func nightBefore(_ wake: Date, _ blocks: [FixedBlock]? = nil) -> BlockSpan? {
        let since: Date = wake.addingHours(-14)
        return between(since, wake, blocks).last { s in s.night && s.to <= wake && s.to > since }
    }

    /// How many night shifts in a row ended just before this wake-up, each on the morning before the last.
    public static func nightsInARow(_ wake: Date, _ blocks: [FixedBlock]? = nil) -> Int {
        var n = 0
        var at: Date = wake
        for _ in 0..<14 {
            guard let s = nightBefore(at, blocks) else { break }
            n += 1
            at = s.from.addingHours(-2) // the wake-up before that shift, roughly
        }
        return n
    }

    // ------------------------------------------------------------ typing a block

    static let clockPart = #"\d{1,2}(?:[:.]?\d{2})?\s*(?:am|pm|a|p)?"#
    static let rangeRx = Rx(#"(?:^|\s)(?:from\s+)?("# + clockPart + #")\s*(?:-|–|—|to|until|till)\s*("# + clockPart + #")(?=\s|$|,)"#, ignoreCase: true)
    static let dateRx = Rx(#"(?:^|\s)(?:on\s+)?(\d{4}-\d{1,2}-\d{1,2}|today|tonight|tomorrow|tmrw)(?=\s|$|,)"#, ignoreCase: true)
    static let dayRx = Rx(#"(?:^|\s|,)(?:every\s+|on\s+)?(daily|every\s*day|weekdays|weekends|mon(?:day)?s?|tue(?:s|sday)?s?|wed(?:nesday)?s?|thu(?:r|rs|rsday)?s?|fri(?:day)?s?|sat(?:urday)?s?|sun(?:day)?s?)(?=\s|$|,)"#, ignoreCase: true)
    static let shiftRx = Rx(#"(?:^|\s)!shift(?=\s|$)"#, ignoreCase: true)
    static let blockRx = Rx(#"(?:^|\s)!(?:block|fixed)(?=\s|$)"#, ignoreCase: true)
    static let shiftWordRx = Rx(#"\b(shift|on[- ]?call|nights?)\b"#, ignoreCase: true)
    static let joinRx = Rx(#"(\s|^)(and|,)(?=\s|$)"#, ignoreCase: true)
    static let spaceRx = Rx(#"\s+"#)

    /// One clock time from a range. Without am/pm the hour is taken as typed on a 24-hour clock.
    static func parseClock(_ text: String) -> (t: TimeInterval, marked: Bool)? {
        let s: String = text.trimmed.lowercased().replacingOccurrences(of: ".", with: ":")
        let marked: Bool = s.hasSuffix("am") || s.hasSuffix("pm") || s.hasSuffix("a") || s.hasSuffix("p")
        guard let t = SleepLog.tryParseClock(s, waking: true) else { return nil }
        return (t, marked)
    }

    static func clockText(_ t: TimeInterval) -> String {
        let m: Int = Int(NetFormat.round(t / 60)) % 1440
        return CornerTime.pad(m / 60, 2) + ":" + CornerTime.pad(m % 60, 2)
    }

    /// Fills a block from one typed line, e.g. "Clinic mon,wed 9:00-13:00" or "Night shift tomorrow 20:00-08:00".
    /// `today` is the day "today" and "tomorrow" count from. False (and nothing changed) when no time range is found.
    @discardableResult
    public static func apply(_ b: FixedBlock, _ text: String?, _ today: Date) -> Bool {
        var s: String = " " + (text ?? "").trimmed + " "
        guard let m = rangeRx.match(s) else { return false }
        guard let f = parseClock(m.group(1)), let t = parseClock(m.group(2)) else { return false }
        let from: TimeInterval = f.t
        var to: TimeInterval = t.t
        // "9-5", "8-1": an end with no am/pm that would make a day block run past midnight is read as the afternoon
        let half: TimeInterval = 12 * 3600
        if !t.marked && !f.marked && to < from && from <= half && to < half && to + half > from { to += half }
        s = m.ns.replacingCharacters(in: m.range, with: " ")

        var shift: Bool? = nil
        if shiftRx.match(s) != nil { shift = true; s = shiftRx.replaceAll(s, " ") }
        if blockRx.match(s) != nil { shift = false; s = blockRx.replaceAll(s, " ") }

        var days: String? = nil
        if let dm = dateRx.match(s) {
            let w: String = dm.group(1).lowercased()
            var d: Date = today.dateOnly
            if w == "tomorrow" || w == "tmrw" {
                d = d.addingDays(1)
            } else if w != "today" && w != "tonight" {
                let p: [Int] = w.components(separatedBy: "-").map { Int($0) ?? 0 }
                if p.count == 3, let typed = CornerTime.make(p[0], p[1], p[2]) { d = typed }
            }
            days = CornerTime.formatDay(d)
            s = dm.ns.replacingCharacters(in: dm.range, with: " ")
        } else {
            var picked = Set<String>()
            let found: [RxMatch] = dayRx.matches(s)
            for x in found {
                let w: String = spaceRx.replaceAll(x.group(1).lowercased(), "")
                if w == "daily" || w == "everyday" { days = "daily"; continue }
                if w == "weekdays" || w == "weekends" { days = w; continue }
                picked.insert(String(w.prefix(3)))
            }
            if days == nil && !picked.isEmpty { days = dayNames.filter { picked.contains($0) }.joined(separator: ",") }
            for x in found.reversed() { s = NSString(string: s).replacingCharacters(in: x.range, with: " ") }
            s = joinRx.replaceAll(s, " ")
        }

        let comma = CharacterSet(charactersIn: ",")
        var title: String = spaceRx.replaceAll(s, " ").trimmed.trimmingCharacters(in: comma).trimmed
        if title.isEmpty { title = shift == true ? "Shift" : "Fixed block" }
        b.title = title
        b.start = clockText(from)
        b.end = clockText(to)
        if let d = days { b.days = d } else if b.days.isEmpty { b.days = "daily" }
        b.shift = shift ?? (shiftWordRx.match(title) != nil)
        return true
    }

    /// The typed line apply would turn back into this block.
    public static func format(_ b: FixedBlock) -> String {
        let guessed: Bool = shiftWordRx.match(b.title) != nil
        var tag: String = ""
        if b.shift && !guessed { tag = " !shift" } else if !b.shift && guessed { tag = " !block" }
        return b.title + " " + b.days + " " + b.start + "-" + b.end + tag
    }

    /// One line under the title, e.g. "Mon, Wed · 09:00–13:00" or "Tue 22 Dec · 20:00–08:00 next day · shift".
    public static func summary(_ b: FixedBlock) -> String {
        var days: String
        if let d = CornerTime.parseDay(b.days) {
            days = String(CornerTime.weekdayNames[d.dayOfWeek].prefix(3)) + " " + String(d.day) + " " + CornerTime.monthNames[d.month - 1]
        } else if b.days == "daily" {
            days = "Every day"
        } else if b.days == "weekdays" {
            days = "Weekdays"
        } else if b.days == "weekends" {
            days = "Weekends"
        } else {
            let parts: [String] = b.days.components(separatedBy: ",").map { p in p.prefix(1).uppercased() + String(p.dropFirst()) }
            days = parts.joined(separator: ", ")
        }
        let span: BlockSpan = on(b, Date())
        var time: String = EnergyDay.clock(span.from) + "–" + EnergyDay.clock(span.to)
        if span.to.dateOnly > span.from.dateOnly { time += b.from == b.to ? " (24 h)" : " next day" }
        return days + " · " + time + (b.shift ? " · shift" : "")
    }
}
