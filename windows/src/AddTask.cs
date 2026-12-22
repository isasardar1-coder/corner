// Corner - the energy and the length of a task as buttons: under the title in the add box, and under a task being edited.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Corner
{
    /// What the same task was given the last time, so a task you add again comes with its energy and length filled in.
    public static class LastTime
    {
        public class Was { public string Energy, Kind; public int Minutes; }

        /// Looks for the same title (Habits.Key: without case, spare spaces or "(1/2)") among the tasks in the list, then in
        /// the logs, latest first, then among the routines. Null when it is new, or never had either.
        public static Was Find(string title, IEnumerable<TaskItem> tasks, IEnumerable<WorkRow> log, IEnumerable<Routine> routines)
        {
            string key = Habits.Key(title);
            if (key.Length < 2) return null;
            string first = key.Split(' ')[0]; // (a quick look before the exact one: this runs with every key typed)
            foreach (var t in tasks ?? new TaskItem[0])
                if (Habits.Key(t.Title) == key && (TaskTags.Level(t.Energy) != null || t.Minutes > 0)) return new Was { Energy = TaskTags.Level(t.Energy), Kind = t.Kind, Minutes = t.Minutes };
            WorkRow last = null;
            foreach (var r in log ?? new WorkRow[0])
                if ((last == null || r.Start > last.Start) && (TaskTags.Level(r.Effort) != null || r.Planned > 0) && (r.Title ?? "").IndexOf(first, StringComparison.OrdinalIgnoreCase) >= 0 && Habits.Key(r.Title) == key) last = r;
            if (last != null) return new Was { Energy = TaskTags.Level(last.Effort), Kind = last.Kind == "physical" ? last.Kind : null, Minutes = last.Planned };
            foreach (var r in routines ?? new Routine[0])
                if (Habits.Key(r.Title) == key) return new Was { Energy = TaskTags.Level(r.Energy), Kind = r.Kind, Minutes = r.Minutes };
            return null;
        }
    }

    partial class Shell
    {
        /// Two lines of buttons: Energy (Low, Medium, High) and Time (the usual lengths, and a box for any other number of
        /// minutes). A tag typed in the title ("!high", "45m") presses the button for it; pressing a button takes such a tag
        /// out of the title again. Pressing the chosen button clears it (a pale one, from the last time, is made yours instead). By keyboard: Tab from the title to a line, left and
        /// right to choose (or L, M, H, or a number of minutes), Enter to finish.
        class Picks : StackPanel
        {
            public static readonly int[] Lengths = { 5, 15, 30, 45, 60, 90 };
            static readonly string[] Levels = { "low", "medium", "high" }, Names = { "Low", "Medium", "High" };

            public string TypedEnergy; public int TypedMinutes; // from the title, as it is typed
            public LastTime.Was Last;                           // the same task the last time
            public Action<bool> Untype;                         // take the typed tag out of the title: true the energy, false the length
            public Action Enter, Leave;                         // Enter and Esc pressed while a line of buttons has the keyboard
            string energy; int minutes; bool energySet, minutesSet; // what was pressed

            public string Energy { get { return TypedEnergy ?? (energySet ? energy : Last != null ? Last.Energy : null); } }
            public int Minutes { get { return TypedMinutes > 0 ? TypedMinutes : minutesSet ? minutes : Last != null ? Last.Minutes : 0; } }
            // shown because it was so the last time, not because you chose it: drawn paler
            bool EnergyFromLast { get { return Last != null && TypedEnergy == null && !energySet && Last.Energy != null; } }
            bool MinutesFromLast { get { return Last != null && TypedMinutes == 0 && !minutesSet && Last.Minutes > 0; } }
            public bool FromLast { get { return EnergyFromLast || MinutesFromLast; } }

            readonly List<Action> paints = new List<Action>();
            TextBox other; Border otherSeg; bool filling;

            public void Set(string level, int mins) { energy = level; minutes = mins; energySet = minutesSet = true; Paint(); }
            public void Clear() { energy = null; minutes = 0; energySet = minutesSet = false; TypedEnergy = null; TypedMinutes = 0; Last = null; if (other != null) { filling = true; other.Text = ""; filling = false; } Paint(); }
            public void Paint() { foreach (var p in paints) p(); if (Painted != null) Painted(); }
            public Action Painted;

            void PickEnergy(string level) { energy = level; energySet = true; if (TypedEnergy != null) { TypedEnergy = null; if (Untype != null) Untype(true); } Paint(); }
            void PickMinutes(int mins) { minutes = mins; minutesSet = true; if (TypedMinutes > 0) { TypedMinutes = 0; if (Untype != null) Untype(false); } Paint(); }

            /// Made again for each mode, since the sizes differ (Restyle).
            public void Build()
            {
                Children.Clear(); paints.Clear();
                double name = Math.Ceiling(Math.Max(TextW("Energy", Z(11), FontWeights.Normal), TextW("When", Z(11), FontWeights.Normal))) + Sp(12, 9);

                var g1 = new Grid();
                for (int i = 0; i < Levels.Length; i++)
                {
                    int n = i; string lv = Levels[i];
                    var bars = new Canvas { Width = 13, Height = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, Sp(6, 5), 0) };
                    double[] h = { 4, 7, 11 }; var bar = new Rectangle[3];
                    for (int b = 0; b < 3; b++) { bar[b] = new Rectangle { Width = 3, Height = h[b], RadiusX = 1, RadiusY = 1 }; Canvas.SetLeft(bar[b], b * 5); Canvas.SetTop(bar[b], 11 - h[b]); bars.Children.Add(bar[b]); }
                    var word = new TextBlock { Text = Names[i], FontSize = Z(11), VerticalAlignment = VerticalAlignment.Center };
                    var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center }; sp.Children.Add(bars); sp.Children.Add(word);
                    var seg = Seg(sp, g1, i, 1, () => PickEnergy(Energy == lv && !EnergyFromLast ? null : lv));
                    paints.Add(() =>
                    {
                        Brush ink = PaintSeg(seg, Energy == lv, EnergyFromLast); word.Foreground = ink;
                        for (int b = 0; b < 3; b++) { bar[b].Fill = ink; bar[b].Opacity = b <= n ? 1 : 0.3; }
                    });
                }
                Children.Add(Line("Energy", name, g1, k =>
                {
                    int at = Array.IndexOf(Levels, Energy);
                    if (k == Key.Right) PickEnergy(Levels[Math.Min(2, at + 1)]);
                    else if (k == Key.Left) PickEnergy(at <= 0 ? null : Levels[at - 1]);
                    else if (k == Key.L) PickEnergy("low"); else if (k == Key.M) PickEnergy("medium"); else if (k == Key.H) PickEnergy("high");
                    else return false;
                    return true;
                }));

                var g2 = new Grid();
                for (int i = 0; i < Lengths.Length; i++)
                {
                    int len = Lengths[i];
                    var word = new TextBlock { Text = TaskTags.Len(len), FontSize = Z(11), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    var seg = Seg(word, g2, i, 1, () => PickMinutes(Minutes == len && !MinutesFromLast ? 0 : len));
                    paints.Add(() => word.Foreground = PaintSeg(seg, Minutes == len, MinutesFromLast));
                }
                // any other length: a number typed at the end of the line
                other = Box(11); other.MaxLength = 3; other.TextAlignment = TextAlignment.Center; other.MinWidth = 20; other.ToolTip = "Any other length, in minutes";
                var hint = new TextBlock { Text = "Other", FontSize = Z(11), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
                var og = new Grid(); og.Children.Add(hint); og.Children.Add(other);
                otherSeg = Seg(og, g2, Lengths.Length, 1.35, () => { other.Focus(); other.SelectAll(); }); otherSeg.Cursor = Cursors.IBeam;
                other.TextChanged += (s, e) =>
                {
                    if (filling) return;
                    string clean = new string(other.Text.Where(char.IsDigit).ToArray());
                    if (clean != other.Text) { filling = true; other.Text = clean; other.CaretIndex = clean.Length; filling = false; }
                    int m; int.TryParse(clean, out m); PickMinutes(Math.Min(m, 600));
                };
                other.KeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; if (Enter != null) Enter(); } else if (e.Key == Key.Escape) { e.Handled = true; if (Leave != null) Leave(); } };
                other.GotKeyboardFocus += (s, e) => Paint(); other.LostKeyboardFocus += (s, e) => Paint();
                paints.Add(() =>
                {
                    bool own = Minutes > 0 && !Lengths.Contains(Minutes), typing = other.IsKeyboardFocused;
                    if (!typing) { filling = true; other.Text = own ? Minutes.ToString() : ""; filling = false; }
                    // it reads "Other", or the length it holds ("25m"); while you type in it, the bare number
                    hint.Text = own ? TaskTags.Len(Minutes) : "Other"; hint.Visibility = typing ? Visibility.Hidden : Visibility.Visible; other.Opacity = typing ? 1 : 0;
                    hint.Foreground = PaintSeg(otherSeg, own || typing, typing ? !own : MinutesFromLast); other.Foreground = other.CaretBrush = own && !MinutesFromLast ? T.OnMain : T.Text;
                });
                var time = Line("Time", name, g2, k =>
                {
                    int digit = k >= Key.D0 && k <= Key.D9 ? k - Key.D0 : k >= Key.NumPad0 && k <= Key.NumPad9 ? k - Key.NumPad0 : -1;
                    if (digit > 0) { other.Focus(); other.Text = digit.ToString(); other.CaretIndex = 1; }
                    else if (k == Key.Right) { int m = Lengths.FirstOrDefault(x => x > Minutes); PickMinutes(m > 0 ? m : Minutes); }
                    else if (k == Key.Left) PickMinutes(Lengths.LastOrDefault(x => x < Minutes));
                    else return false;
                    return true;
                });
                time.Margin = new Thickness(0, Sp(6, 5), 0, 0); Children.Add(time);
                NameW = name; Paint();
            }
            public double NameW; // how wide the names at the left are

            /// One button of a line.
            static Border Seg(UIElement content, Grid line, int col, double share, Action click)
            {
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(share, GridUnitType.Star) });
                var seg = new PillBorder { Height = Sp(24, 21), Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = content };
                seg.MouseEnter += (s, e) => { if (seg.Tag == null) seg.Background = T.Ctl; };
                seg.MouseLeave += (s, e) => { if (seg.Tag == null) seg.Background = Brushes.Transparent; };
                seg.MouseLeftButtonDown += (s, e) => { e.Handled = true; click(); };
                Grid.SetColumn(seg, col); line.Children.Add(seg);
                return seg;
            }

            /// Draws a button chosen or not (`pale`: chosen, but only because it was so the last time) and returns the colour of its text.
            static Brush PaintSeg(Border seg, bool on, bool pale)
            {
                seg.Tag = on ? "on" : null;
                seg.Background = on ? (pale ? (Brush)T.Soft : T.Main) : seg.IsMouseOver ? (Brush)T.Ctl : Brushes.Transparent;
                return on && !pale ? T.OnMain : on ? T.Text : T.Muted;
            }

            /// A name and its line of buttons. `key`: what a key does while the line has the keyboard; false when nothing.
            FrameworkElement Line(string name, double nameW, Grid segs, Func<Key, bool> key)
            {
                var g = new DockPanel();
                g.Children.Add(new TextBlock { Text = name, Width = nameW, FontSize = Z(11), Foreground = T.Muted, VerticalAlignment = VerticalAlignment.Center });
                var track = new PillBorder { Background = T.Raised, Padding = new Thickness(1.5), BorderThickness = new Thickness(1.5), BorderBrush = Brushes.Transparent, Child = segs, Focusable = true, FocusVisualStyle = null };
                track.GotKeyboardFocus += (s, e) => track.BorderBrush = track.IsKeyboardFocused ? (Brush)T.Strong : Brushes.Transparent;
                track.LostKeyboardFocus += (s, e) => track.BorderBrush = Brushes.Transparent;
                track.MouseLeftButtonDown += (s, e) => e.Handled = true; // between two buttons: not a click on the panel behind
                track.KeyDown += (s, e) =>
                {
                    if (!track.IsKeyboardFocused) return; // (typing in the box at its end)
                    if (e.Key == Key.Enter) { e.Handled = true; if (Enter != null) Enter(); }
                    else if (e.Key == Key.Escape) { e.Handled = true; if (Leave != null) Leave(); }
                    else if (key(e.Key)) e.Handled = true;
                };
                g.Children.Add(track);
                return g;
            }
        }

        /// The add box is a pill while it is one line, and a card with the buttons in it when it is open.
        class AddBorder : RimBorder { protected override bool Glossy { get { return ActualHeight < 46; } } }

        Grid addLine;            // the line you type in
        Picks addPicks;          // the buttons under it
        StackPanel addMore;      // the buttons, with the date you typed under them
        FrameworkElement addWhen; TextBlock addLast; Border addGo;
        bool addPicking;         // Full Mode: the box is open (the corner panel shows the box only while adding, so there it always is)

        void BuildAddPicks(StackPanel into)
        {
            addPicks = new Picks { Enter = AddTask, Leave = () => input.Focus() };
            addPicks.Untype = energyTag => { int at = input.CaretIndex; input.Text = TaskTags.Drop(input.Text, energyTag); input.CaretIndex = Math.Min(at, input.Text.Length); };
            addPicks.Painted = () => { if (addLast != null) addLast.Visibility = addPicks.FromLast ? Visibility.Visible : Visibility.Collapsed; };
            addMore = new StackPanel(); addMore.Children.Add(addPicks);
            var when = new DockPanel { Visibility = Visibility.Collapsed }; addWhen = when;
            when.Children.Add(new TextBlock { Text = "When", Foreground = T.Muted, VerticalAlignment = VerticalAlignment.Center });
            inputChip.HorizontalAlignment = HorizontalAlignment.Left; when.Children.Add(inputChip);
            addMore.Children.Add(when);
            into.Children.Add(addMore);
        }

        /// From Restyle: the add box in the sizes of the mode being shown.
        void StyleAdd()
        {
            addLine.Height = Sp(37, 29);
            addMore.Margin = new Thickness(PadX - 2, Sp(2, 1), Sp(8, 6), Sp(10, 8));
            addPicks.Build();
            var name = (TextBlock)((DockPanel)addWhen).Children[0]; name.Width = addPicks.NameW; name.FontSize = Z(11);
            addWhen.Margin = new Thickness(0, Sp(7, 6), 0, 0); inputChip.Margin = new Thickness(0);
            addLast.FontSize = Z(10.5);
            ((TextBlock)addGo.Child).FontSize = Z(11); addGo.Padding = new Thickness(Sp(12, 10), Sp(4, 2), Sp(12, 10), Sp(5, 3)); addGo.Margin = new Thickness(6, 0, Sp(6, 4), 0);
            OpenAdd(addPicking || !AddEmpty, false); // (something left in it, also from the corner panel: open)
        }

        /// Nothing typed and nothing chosen.
        bool AddEmpty { get { return input.Text.Trim().Length == 0 && addPicks.Energy == null && addPicks.Minutes == 0; } }

        /// Esc: first what is in the box goes, then the box itself. False when there was nothing to do.
        bool EscAdd()
        {
            if (input.Text.Length > 0 || !AddEmpty) { addPicks.Clear(); input.Clear(); UpdateInputPreview(); return true; }
            if (full && addPicking) { OpenAdd(false); return true; }
            if (!full && addOpen) { addOpen = false; FocusLayout(); return true; }
            return false;
        }

        /// Opens the add box, or closes it to one line (Full Mode only; in the corner panel it is always open).
        void OpenAdd(bool open, bool move = true)
        {
            bool was = addMore.Visibility == Visibility.Visible; addPicking = open;
            bool now = open || !full;
            addMore.Visibility = addGo.Visibility = now ? Visibility.Visible : Visibility.Collapsed;
            addPill.CornerRadius = new CornerRadius(now ? Radius : Sp(40, 32) / 2);
            if (now && !was && move && shown) { addPill.UpdateLayout(); SlideIn(addMore); }
        }

        /// What the title says so far: a tag or a date typed in it, and whether this task was done before.
        void UpdateInputPreview()
        {
            string en, kind, title; int mins; DateTime due; bool ht;
            string text = TaskTags.Extract(input.Text, out en, out mins, out kind);
            addPicks.TypedEnergy = en; addPicks.TypedMinutes = mins;
            var parts = new List<string>();
            if (When.Parse(text, out title, out due, out ht)) parts.Add(When.Label(due, ht)); else title = text;
            if (kind == "physical") parts.Add("physical");
            inputPreview.Text = string.Join(" · ", parts);
            addWhen.Visibility = inputChip.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            addPicks.Last = title.Trim().Length < 2 ? null : LastTime.Find(title, data == null ? null : data.Tasks, Habits.Log, Routines.Data == null ? null : Routines.Data.Routines);
            addGo.Opacity = input.Text.Trim().Length > 0 ? 1 : 0.5;
            addPicks.Paint();
            if (input.Text.Length > 0 && full && !addPicking) OpenAdd(true);
        }
    }
}
