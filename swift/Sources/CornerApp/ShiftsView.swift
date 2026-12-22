// Corner for macOS - shifts and fixed times on screen: the Settings card, their rows in a proposed plan, and the bands on
// the chart. Port of the Shell part of windows/src/Shifts.cs; the rules are in CornerCore/Shifts.swift.
import SwiftUI
import CornerCore

extension AppModel {
    /// After a block was added, changed or removed: a shown plan no longer holds, and the curve may move.
    func blocksChanged() {
        proposal = nil
        refreshEnergy(opening: false)
        shell?.contentChanged()
    }
}

/// "Shifts and fixed times" on the Settings page: one row per block, click one to edit it as a typed line.
struct BlocksSettings: View {
    @EnvironmentObject var model: AppModel
    @Environment(\.m) var m
    @State private var editing: String? = nil // the id of the block being edited
    @State private var editText = ""
    @State private var editBad = false
    @State private var newText = ""
    @State private var noHours = false        // the last line typed had no time range in it
    @FocusState private var editFocus: Bool

    static let intro = "Plan my day keeps these free. A shift also moves your bedtime and energy curve, so night shifts and 24-hour calls are planned around the hours you are really awake."
    static let how = "A name, the days (daily, weekdays, mon,wed, today, tomorrow or a date like 2026-12-24) and the hours. An end before the start runs into the next day; the same time twice is 24 hours. \"Shift\" or \"on call\" in the name, or !shift, makes it a shift."

    var body: some View {
        let list: [FixedBlock] = BlocksSettings.ordered()
        return Group {
            SetCaps(text: "Shifts and fixed times")
            SetCard(lines: [card(list).any()])
        }
    }

    /// The repeating ones by their hours, then the one-offs by date.
    static func ordered() -> [FixedBlock] {
        return FixedBlocks.all.sorted { (a: FixedBlock, b: FixedBlock) -> Bool in
            if a.once != b.once { return b.once }
            if a.once && a.days != b.days { return a.days < b.days }
            return a.from < b.from
        }
    }

    func card(_ list: [FixedBlock]) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            Text(BlocksSettings.intro).font(m.font(10.5)).foregroundColor(T.muted).fixedSize(horizontal: false, vertical: true)
                .padding(.top, m.sp(10, 9)).padding(.bottom, 6)
            ForEach(list, id: \.id) { b in row(b) }
            HintField(hint: list.isEmpty ? "Night shift tomorrow 20:00-08:00" : "Clinic mon,wed 9:00-13:00", text: $newText, size: 12, onSubmit: add)
                .padding(.horizontal, 12).padding(.vertical, 5)
                .plate(.raised)
                .padding(.vertical, 4)
            Text(noHours ? "No hours found. Add them like 9:00-13:00 or 20:00-08:00." : BlocksSettings.how)
                .font(m.font(10)).foregroundColor(noHours ? T.danger : T.faint).fixedSize(horizontal: false, vertical: true)
                .padding(.horizontal, 2).padding(.bottom, m.sp(10, 9))
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    func row(_ b: FixedBlock) -> some View {
        HStack(alignment: .top, spacing: 0) {
            // a filled mark for a shift, a hollow one for a fixed block
            Circle().strokeBorder(T.strong, lineWidth: 1.5)
                .background(Circle().fill(b.shift ? T.strong : Color.clear))
                .frame(width: 8, height: 8)
                .padding(.top, m.z(5))
                .frame(width: 16, alignment: .leading)
                .help(b.shift ? "Shift" : "Fixed block")
            if editing == b.id {
                HintField(hint: "", text: Binding(get: { editText }, set: { editText = $0; editBad = false }), size: 12,
                          color: editBad ? T.danger : nil, focus: $editFocus, onSubmit: { save(b) }, onEscape: { editing = nil })
                    .padding(.horizontal, 9).padding(.top, 4).padding(.bottom, 5)
                    .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(T.raised))
                    .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).strokeBorder(T.strong, lineWidth: 1.5))
            } else {
                VStack(alignment: .leading, spacing: 1) {
                    Text(b.title).font(m.font(12)).foregroundColor(T.text).fixedSize(horizontal: false, vertical: true)
                    Text(FixedBlocks.summary(b)).font(m.font(10.5)).foregroundColor(T.muted).fixedSize(horizontal: false, vertical: true)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .contentShape(Rectangle())
                .onTapGesture { edit(b) }
                .help("Click to change")
                IconHit(d: Icons.cross, color: T.faint, hotColor: T.danger, box: 18, th: 1.3) {
                    FixedBlocks.remove(b.id)
                    model.blocksChanged()
                }
                .help("Remove")
            }
        }
        .padding(.top, 3).padding(.bottom, 5)
    }

    func edit(_ b: FixedBlock) {
        editText = FixedBlocks.format(b)
        editBad = false
        editing = b.id
        model.shell?.window.makeKey()
        DispatchQueue.main.async { editFocus = true }
    }

    func save(_ b: FixedBlock) {
        if !FixedBlocks.apply(b, editText, SleepLog.today(AppModel.now())) { editBad = true; return }
        FixedBlocks.save()
        editing = nil
        model.blocksChanged()
    }

    func add() {
        if newText.trimmed.isEmpty { return }
        let b = FixedBlock(id: "b" + String(AppModel.newId().prefix(8)))
        if !FixedBlocks.apply(b, newText, SleepLog.today(AppModel.now())) { noHours = true; model.changed(); return }
        noHours = false
        newText = ""
        FixedBlocks.add(b)
        model.blocksChanged()
    }
}

/// A shift or fixed block among the proposed tasks: a hollow tick, and nothing to apply.
struct FixedRowView: View {
    @Environment(\.m) var m
    let b: BlockSpan
    let timeW: CGFloat

    var body: some View {
        HStack(spacing: 0) {
            RoundedRectangle(cornerRadius: 2).strokeBorder(T.muted, lineWidth: 1).frame(width: 4, height: 14)
                .frame(width: 12, alignment: .leading)
            Text(EnergyDay.clock(b.from)).font(m.font(11.5, true)).foregroundColor(T.muted).frame(width: timeW, alignment: .leading)
            Text(b.title).font(m.font(12)).foregroundColor(T.muted).lineLimit(1).truncationMode(.tail)
            Spacer(minLength: 0)
            Text((b.shift ? "shift" : "fixed") + " · until " + EnergyDay.clock(b.to)).font(m.font(10.5)).foregroundColor(T.muted)
                .padding(.leading, 8).lineLimit(1).fixedSize()
        }
        .padding(.top, 3).padding(.bottom, 4)
    }
}

extension Chart {
    /// Today's blocks on the chart: a pale band over the curve and a slim track under it, named when there is room.
    func drawBlocks(_ ctx: GraphicsContext, X: (Date) -> CGFloat, H: CGFloat, off: CGFloat) {
        for s in FixedBlocks.between(e.wake, e.nextWake) {
            let x0: CGFloat = X(s.from)
            let x1: CGFloat = X(s.to)
            let w: CGFloat = max(2, x1 - x0)
            let band = CGRect(x: x0, y: 0, width: w, height: H)
            ctx.fill(Path(roundedRect: band, cornerRadius: 4), with: .color(T.text.opacity(0.07)))
            let track = CGRect(x: x0, y: H + 4, width: w, height: 4)
            ctx.fill(Path(roundedRect: track, cornerRadius: 2), with: .color(T.strong.opacity(s.shift ? 0.85 : 0.5)))
            if w < 44 { continue }
            let size: CGFloat = m.z(9)
            let name: String = Chart.fit(s.title, size, w - 10)
            let x: CGFloat = max(x0 + 6, min(x1 - Fonts.width(name, size) - 5, off + 6))
            ctx.draw(Text(name).font(Fonts.ui(size)).foregroundColor(T.text.opacity(0.75)), at: CGPoint(x: x, y: 14), anchor: .topLeading)
        }
    }

    /// The text, cut short with an ellipsis when it is wider than `w`.
    static func fit(_ text: String, _ size: CGFloat, _ w: CGFloat) -> String {
        if Fonts.width(text, size) <= w { return text }
        var s: String = text
        while s.count > 1 && Fonts.width(s + "…", size) > w { s = String(s.dropLast()) }
        return s.trimmed + "…"
    }
}
