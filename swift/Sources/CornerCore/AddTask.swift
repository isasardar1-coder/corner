// Port of LastTime (windows/src/AddTask.cs): what the same task was given the last time, so a task you add again comes
// with its energy and length filled in. The buttons are the app's side (CornerApp/AddView.swift).
import Foundation

public enum LastTime {
    public struct Was {
        public let energy: String?
        public let kind: String?
        public let minutes: Int
    }

    static var keys: [String: String] = [:] // titles already turned into keys: this runs with every key typed

    static func key(_ title: String) -> String {
        if let k = keys[title] { return k }
        if keys.count > 20000 { keys.removeAll() }
        let k: String = Habits.key(title)
        keys[title] = k
        return k
    }

    /// Looks for the same title (Habits.key: without case, spare spaces or "(1/2)") among the tasks in the list, then in
    /// the logs, latest first, then among the routines. Nil when it is new, or never had either.
    public static func find(_ title: String?, _ tasks: [TaskItem], _ log: [WorkRow], _ routines: [Routine]) -> Was? {
        let want: String = Habits.key(title)
        if want.count < 2 { return nil }
        for t in tasks where t.minutes > 0 || TaskTags.level(t.energy) != nil {
            if key(t.title) == want { return Was(energy: TaskTags.level(t.energy), kind: t.kind, minutes: t.minutes) }
        }
        var last: WorkRow? = nil
        for r in log {
            if let l = last, r.start <= l.start { continue }
            if key(r.title) != want { continue }
            if r.planned > 0 || TaskTags.level(r.effort) != nil { last = r }
        }
        if let r = last { return Was(energy: TaskTags.level(r.effort), kind: r.kind == "physical" ? r.kind : nil, minutes: r.planned) }
        for r in routines where key(r.title) == want {
            return Was(energy: TaskTags.level(r.energy), kind: r.kind, minutes: r.minutes)
        }
        return nil
    }
}
