// Corner for macOS - the energy and the length of a task as buttons: under the title in the add box, and under a task
// being edited. Port of Picks and the add box (windows/src/AddTask.cs); what a task was given the last time is LastTime
// (CornerCore/AddTask.swift).
import AppKit
import SwiftUI
import CornerCore

/// What is chosen for a task: its energy and its length. A tag typed in the title ("!high", "45m") presses the button
/// for it; pressing a button takes such a tag out of the title again. Pressing the chosen button clears it (a pale one,
/// from the last time, is made yours instead).
final class Picks: ObservableObject {
    static let lengths: [Int] = [5, 15, 30, 45, 60, 90]
    static let levels: [String] = ["low", "medium", "high"]

    @Published var typedEnergy: String? = nil // from the title, as it is typed
    @Published var typedMinutes: Int = 0
    @Published var last: LastTime.Was? = nil  // the same task the last time
    @Published private var own: String? = nil // what was pressed
    @Published private var ownMin: Int = 0
    @Published private var energySet = false
    @Published private var minutesSet = false
    @Published var line: Int = 0              // which line the keyboard is on: 0 the title, 1 Energy, 2 Time
    @Published var otherOn = false            // the box for any other length is being typed in
    var digits = ""                           // a length being typed while the keyboard is on the Time line
    var inside = false                        // the pointer is on the box these belong to
    var untype: ((Bool) -> Void)? = nil       // take the typed tag out of the title: true the energy, false the length

    var energy: String? {
        if let t = typedEnergy { return t }
        return energySet ? own : last?.energy
    }
    var minutes: Int {
        if typedMinutes > 0 { return typedMinutes }
        return minutesSet ? ownMin : (last?.minutes ?? 0)
    }
    // shown because it was so the last time, not because you chose it: drawn paler
    var energyFromLast: Bool { return typedEnergy == nil && !energySet && last?.energy != nil }
    var minutesFromLast: Bool { return typedMinutes == 0 && !minutesSet && (last?.minutes ?? 0) > 0 }
    var fromLast: Bool { return energyFromLast || minutesFromLast }

    func set(_ level: String?, _ mins: Int) {
        clear()
        own = level
        ownMin = mins
        energySet = true
        minutesSet = true
    }

    func clear() {
        own = nil
        ownMin = 0
        energySet = false
        minutesSet = false
        typedEnergy = nil
        typedMinutes = 0
        last = nil
        line = 0
        digits = ""
    }

    func pick(energy level: String?) {
        own = level
        energySet = true
        if typedEnergy != nil { typedEnergy = nil; untype?(true) }
    }

    func pick(minutes mins: Int) {
        ownMin = mins
        minutesSet = true
        if typedMinutes > 0 { typedMinutes = 0; untype?(false) }
    }

    /// The button for a level was pressed.
    func press(energy level: String) { pick(energy: energy == level && !energyFromLast ? nil : level) }
    func press(minutes mins: Int) { digits = ""; pick(minutes: minutes == mins && !minutesFromLast ? 0 : mins) }

    /// A key while the title or a line of buttons has the keyboard: Tab goes from the title to a line and on, left and
    /// right choose (or L, M, H, or a number of minutes). False when it is not for the buttons.
    func key(_ e: NSEvent) -> Bool {
        if !e.modifierFlags.intersection([.command, .option, .control]).isEmpty { return false }
        if e.keyCode == 48 { // Tab
            digits = ""
            line = e.modifierFlags.contains(.shift) ? (line + 2) % 3 : (line + 1) % 3
            return true
        }
        if line == 0 { return false }
        let typed: String = (e.charactersIgnoringModifiers ?? "").lowercased()
        let right: Bool = e.keyCode == 124
        let left: Bool = e.keyCode == 123
        if line == 1 {
            let at: Int = energy.flatMap { Picks.levels.firstIndex(of: $0) } ?? -1
            if right { pick(energy: Picks.levels[min(2, at + 1)]); return true }
            if left { pick(energy: at <= 0 ? nil : Picks.levels[at - 1]); return true }
            if typed == "l" { pick(energy: "low"); return true }
            if typed == "m" { pick(energy: "medium"); return true }
            if typed == "h" { pick(energy: "high"); return true }
        } else {
            if right { digits = ""; pick(minutes: Picks.lengths.first { $0 > minutes } ?? minutes); return true }
            if left { digits = ""; pick(minutes: Picks.lengths.last { $0 < minutes } ?? 0); return true }
            if e.keyCode == 51 { // Backspace
                digits = String(digits.dropLast())
                pick(minutes: Int(digits) ?? 0)
                return true
            }
            if typed.count == 1, let d = Int(typed) {
                if digits.isEmpty && d == 0 { return true }
                digits = String((digits + typed).prefix(3))
                pick(minutes: min(600, Int(digits) ?? 0))
                return true
            }
        }
        return false
    }
}

/// Listens for keys while the box is on screen, and for the mouse button going up anywhere in Corner.
final class PickKeys {
    var keys: Any? = nil
    var mouse: Any? = nil

    func start(key: @escaping (NSEvent) -> Bool, up: @escaping () -> Void) {
        stop()
        keys = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { e in key(e) ? nil : e }
        mouse = NSEvent.addLocalMonitorForEvents(matching: .leftMouseUp) { e in
            DispatchQueue.main.async { up() } // (after what was clicked has had its click)
            return e
        }
    }

    func stop() {
        if let k = keys { NSEvent.removeMonitor(k); keys = nil }
        if let k = mouse { NSEvent.removeMonitor(k); mouse = nil }
    }
}

/// Two lines of buttons: Energy (Low, Medium, High) and Time (the usual lengths, and a box for any other number of minutes).
struct PicksView: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.m) var m
    @ObservedObject var p: Picks
    let enter: () -> Void
    let leave: () -> Void

    var body: some View {
        VStack(alignment: .leading, spacing: m.sp(6, 5)) {
            PickLine(name: "Energy", on: p.line == 1) { energyButtons }
            PickLine(name: "Time", on: p.line == 2) { timeButtons }
        }
    }

    /// How wide the names at the left are.
    static func nameW(_ m: M) -> CGFloat {
        let size: CGFloat = m.z(11)
        let widest: CGFloat = max(Fonts.width("Energy", size), Fonts.width("When", size))
        return widest.rounded(.up) + m.sp(12, 9)
    }

    var energyButtons: some View {
        HStack(spacing: 0) {
            ForEach(0..<3, id: \.self) { i in
                let level: String = Picks.levels[i]
                PickSeg(on: p.energy == level, pale: p.energyFromLast, action: { p.press(energy: level) }) { ink in
                    HStack(spacing: m.sp(6, 5)) {
                        PickBars(level: i, ink: ink)
                        Text(["Low", "Medium", "High"][i]).font(m.font(11)).foregroundColor(ink).lineLimit(1).fixedSize()
                    }
                }
            }
        }
    }

    var timeButtons: some View {
        GeometryReader { g in
            let unit: CGFloat = g.size.width / (CGFloat(Picks.lengths.count) + 1.35)
            HStack(spacing: 0) {
                ForEach(Picks.lengths, id: \.self) { mins in
                    PickSeg(on: p.minutes == mins, pale: p.minutesFromLast, action: { p.press(minutes: mins) }) { ink in
                        Text(TaskTags.len(mins)).font(m.font(11)).foregroundColor(ink).lineLimit(1).fixedSize()
                    }
                    .frame(width: unit)
                }
                PickOther(p: p, enter: enter, leave: leave).frame(width: unit * 1.35)
            }
        }
    }
}

/// A name and its line of buttons.
struct PickLine<Content: View>: View {
    @Environment(\.m) var m
    let name: String
    let on: Bool // the keyboard is on it
    @ViewBuilder let content: () -> Content

    var body: some View {
        HStack(spacing: 0) {
            Text(name).font(m.font(11)).foregroundColor(T.muted).lineLimit(1).frame(width: PicksView.nameW(m), alignment: .leading)
            content()
                .frame(height: m.sp(24, 21))
                .frame(maxWidth: .infinity)
                .padding(3)
                .plate(.raised)
                .overlay(Capsule().strokeBorder(on ? T.strong : Color.clear, lineWidth: 1.5))
        }
    }
}

/// One button of a line: chosen or not (`pale`: chosen, but only because it was so the last time).
struct PickSeg<Content: View>: View {
    @Environment(\.m) var m
    let on: Bool
    let pale: Bool
    let action: () -> Void
    @ViewBuilder let content: (Color) -> Content
    @State private var hot = false

    var body: some View {
        let ink: Color = on ? (pale ? T.text : T.onMain) : T.muted
        let ground: Tone = on ? (pale ? .soft : .main) : (hot ? .ctl : .clear)
        content(ink)
            .frame(maxWidth: .infinity)
            .frame(height: m.sp(24, 21))
            .plate(ground)
            .contentShape(Capsule())
            .onHover { hot = $0 }
            .onTapGesture { action() }
    }
}

/// The three bars in an energy button: as many as its level in full, the rest faint.
struct PickBars: View {
    let level: Int
    let ink: Color
    var body: some View {
        HStack(alignment: .bottom, spacing: 2) {
            ForEach(0..<3, id: \.self) { b in
                RoundedRectangle(cornerRadius: 1).fill(ink)
                    .opacity(b <= level ? 1 : 0.3)
                    .frame(width: 3, height: [4.0, 7.0, 11.0][b])
            }
        }
        .frame(width: 13, height: 11, alignment: .bottom)
    }
}

/// Any other length: it reads "Other", or the length it holds ("25m"); while you type in it, the bare number.
struct PickOther: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.m) var m
    @ObservedObject var p: Picks
    let enter: () -> Void
    let leave: () -> Void
    @State private var text = ""
    @FocusState private var typing: Bool

    var body: some View {
        let own: Bool = p.minutes > 0 && !Picks.lengths.contains(p.minutes)
        let pale: Bool = typing ? !own : p.minutesFromLast
        PickSeg(on: own || typing, pale: pale, action: start) { ink in
            ZStack {
                Text(own ? TaskTags.len(p.minutes) : "Other").font(m.font(11)).foregroundColor(ink).lineLimit(1).fixedSize()
                    .opacity(typing ? 0 : 1)
                TextField("", text: Binding(get: { text }, set: { typed($0) }))
                    .textFieldStyle(.plain)
                    .font(m.font(11))
                    .foregroundColor(ink)
                    .multilineTextAlignment(.center)
                    .focused($typing)
                    .onSubmit(enter)
                    .onExitCommand(perform: leave)
                    .frame(width: 30)
                    .opacity(typing ? 1 : 0.01)
                    .allowsHitTesting(typing)
            }
        }
        .onChange(of: typing) { v in p.otherOn = v }
        .help("Any other length, in minutes")
    }

    func start() {
        let own: Bool = p.minutes > 0 && !Picks.lengths.contains(p.minutes)
        text = own ? String(p.minutes) : ""
        p.line = 0
        model.shell?.window.makeKey()
        typing = true
    }

    func typed(_ v: String) {
        let clean: String = String(v.filter { $0.isASCII && $0.isNumber }.prefix(3))
        if clean == text { return }
        text = clean
        p.pick(minutes: min(600, Int(clean) ?? 0))
    }
}

// ---------------------------------------------------------------- the add box

/// The box you type a task into, with its energy and time as buttons under the title. In Full Mode it is one line until
/// it is clicked or typed in; the corner panel shows the box only while adding, so there it is always open.
struct AddPill: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.m) var m
    @ObservedObject var p: Picks
    @FocusState private var focused: Bool
    @State private var keys = PickKeys()

    var body: some View {
        let open: Bool = model.addShowsPicks
        let radius: CGFloat = open ? m.radius : m.sp(20, 16)
        VStack(alignment: .leading, spacing: 0) {
            titleLine(open)
            if open {
                VStack(alignment: .leading, spacing: 0) {
                    PicksView(p: p, enter: add, leave: { focused = true })
                    if !model.inputWhen.isEmpty { whenLine }
                }
                .padding(.leading, m.padX - 2).padding(.trailing, m.sp(8, 6))
                .padding(.top, m.sp(2, 1)).padding(.bottom, m.sp(10, 8))
            }
        }
        .overlay(boxShape(radius).strokeBorder(focused && p.line == 0 ? T.strong : Color.clear, lineWidth: 1.5))
        .plate(.field, radius: radius, rim: radius)
        .contentShape(Rectangle())
        .onHover { p.inside = $0 }
        .onTapGesture { model.openAdd(); focused = true }
        .onAppear {
            if model.addOpen && !model.full && !model.demoRun { focused = true }
            keys.start(key: key, up: up)
        }
        .onDisappear { keys.stop() }
        .onChange(of: model.focusInput) { _ in focused = true }
        .onChange(of: focused) { f in if f { model.openAdd() } }
    }

    func titleLine(_ open: Bool) -> some View {
        let empty: Bool = model.input.trimmed.isEmpty
        return HStack(spacing: 0) {
            Glyph(d: Icons.plus, color: T.muted, th: 1.5, w: 14, h: 14)
                .padding(.leading, m.padX - 2)
                .padding(.trailing, m.sp(9, 7))
            HintField(hint: AppModel.priorityMode ? "Add a task" : "Add a task  ·  try “gym tomorrow 7am”",
                      text: Binding(get: { model.input }, set: { model.input = $0 }),
                      size: 13.5, focus: $focused, onSubmit: add, onEscape: escape)
            if open {
                if p.fromLast {
                    Text("same as last time").font(m.font(10.5)).foregroundColor(T.muted).lineLimit(1).fixedSize().padding(.leading, 6)
                }
                Text("Add").font(m.font(11, true)).foregroundColor(T.onMain)
                    .padding(.horizontal, m.sp(12, 10)).padding(.top, m.sp(4, 2)).padding(.bottom, m.sp(5, 3))
                    .plate(.main)
                    .opacity(empty ? 0.5 : 1)
                    .contentShape(Capsule())
                    .onTapGesture { add() }
                    .help("Add it (Enter)")
                    .padding(.leading, 6).padding(.trailing, m.sp(7, 5))
            }
        }
        .frame(height: m.sp(40, 32))
    }

    /// The date the typed line will get ("Nov 30 14:00"), as a small pale-lime chip under the buttons.
    var whenLine: some View {
        HStack(spacing: 0) {
            Text("When").font(m.font(11)).foregroundColor(T.muted).lineLimit(1).frame(width: PicksView.nameW(m), alignment: .leading)
            Text(model.inputWhen).font(m.font(11)).foregroundColor(T.text).lineLimit(1).fixedSize()
                .padding(.horizontal, 7).padding(.top, 2).padding(.bottom, 3)
                .plate(.soft)
            Spacer(minLength: 0)
        }
        .padding(.top, m.sp(7, 6))
    }

    func add() { model.addTask(); focused = true }
    func escape() { if !model.escapeAdd() { model.hidePanel() } }

    func key(_ e: NSEvent) -> Bool {
        guard focused, model.addShowsPicks, e.window === model.shell?.window else { return false }
        if p.line > 0 {
            if e.keyCode == 36 || e.keyCode == 76 { add(); return true }  // Enter
            if e.keyCode == 53 { p.line = 0; return true }                // Esc: back to the title
        }
        if p.key(e) { return true }
        if p.line > 0 { p.line = 0 } // any other key is typed into the title
        return false
    }

    /// The mouse button went up: back to the title for the keyboard, and an empty box in Full Mode closes when the click was elsewhere.
    func up() {
        if p.line > 0 { p.line = 0 }
        if model.full && model.addPicking && !p.inside && model.input.trimmed.isEmpty { model.closeAdd() }
    }
}
