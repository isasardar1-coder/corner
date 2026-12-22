// Corner - shifts and fixed blocks (blocks.json, beside tasks.json).
// A fixed block (clinic, surgery, rounds) is time Plan my day never fills. A shift is a fixed block that is also
// work you stay awake for: it moves bedtime when it runs late, keeps "today" going through a night, and lets the
// rhythm in the energy curve follow a run of night shifts part of the way.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using IO = System.IO;

namespace Corner
{
    [DataContract]
    public class FixedBlock
    {
        [DataMember] public string Id;
        [DataMember] public string Title;
        [DataMember] public string Start;   // "HH:mm"
        [DataMember] public string End;     // "HH:mm"; at or before Start means it ends the next day (the same time = 24 hours)
        [DataMember] public string Days;    // "daily", "weekdays", "weekends", "mon,wed,fri", or one date "yyyy-MM-dd"
        [DataMember(EmitDefaultValue = false)] public bool Shift; // work you stay awake for: also shapes the energy curve

        public TimeSpan From { get { return FixedBlocks.Clock(Start); } }
        public TimeSpan To { get { return FixedBlocks.Clock(End); } }
        public bool Once { get { return FixedBlocks.IsDate(Days); } }
    }

    [DataContract]
    public class BlockData
    {
        [DataMember] public List<FixedBlock> Blocks;
    }

    /// One block on one day, with real start and end times.
    public class BlockSpan
    {
        public FixedBlock Block;
        public DateTime From, To;
        public bool Shift { get { return Block.Shift; } }
        public string Title { get { return Block.Title; } }
        /// A shift that runs through the small hours (it covers NightHour).
        public bool Night { get { return Shift && FixedBlocks.CoversNight(From, To); } }
    }

    public static class FixedBlocks
    {
        // --- everything tunable
        public const int AfterShiftMin = 45;          // minutes from the end of a shift to sleep, when the shift runs past bedtime
        public const double MaxShiftDay = 30;         // longest waking day allowed when a shift keeps you up (a 24-hour call and the morning before it)
        public const double NightHour = 3;            // a shift that covers this clock hour is a night shift
        public const double NightAdaptPerNight = 0.5; // hours the rhythm may follow you later for each night shift in a row before today
        public const double NightAdaptMax = 3.5;      // the most the rhythm may move, hours, however long the run (the usual limit is EnergyModel.ShiftMax)
        public const double RecoveryMinDay = 6;       // after a night shift, a day off may be this short (a late wake and an early night)
        public const int ShiftDayGraceMin = 120;      // "today" stays the day a shift started until this long after it ends
        public const int KeepPastDays = 16;           // one-off blocks this many days old are dropped (kept long enough for the 14 nights the model looks back on)

        public static BlockData Data;
        static string File { get { return IO.Path.Combine(Store.Dir, "blocks.json"); } }

        public static List<FixedBlock> All
        {
            get { if (Data == null) Load(); return Data.Blocks; }
        }

        public static void Load()
        {
            BlockData d = null;
            try
            {
                if (IO.File.Exists(File))
                    using (var fs = IO.File.OpenRead(File)) d = (BlockData)new DataContractJsonSerializer(typeof(BlockData)).ReadObject(fs);
            }
            catch (Exception ex) { Store.Log(ex); }
            if (d == null) d = new BlockData();
            if (d.Blocks == null) d.Blocks = new List<FixedBlock>();
            d.Blocks.RemoveAll(b => b == null || string.IsNullOrEmpty(b.Id) || !Valid(b));
            var oldest = DateTime.Today.AddDays(-KeepPastDays);
            d.Blocks.RemoveAll(b => b.Once && Date(b.Days) < oldest);
            Data = d;
        }

        public static void Save()
        {
            if (Data == null) return;
            try
            {
                string tmp = File + ".tmp";
                using (var fs = IO.File.Create(tmp)) new DataContractJsonSerializer(typeof(BlockData)).WriteObject(fs, Data);
                if (IO.File.Exists(File)) Store.ReplaceSafely(tmp, File); else IO.File.Move(tmp, File);
            }
            catch (Exception ex) { Store.Log(ex); }
        }

        // ------------------------------------------------------------ when a block happens

        internal static TimeSpan Clock(string s)
        {
            TimeSpan t;
            return TimeSpan.TryParseExact(s ?? "", @"hh\:mm", CultureInfo.InvariantCulture, out t) ? t : TimeSpan.Zero;
        }
        internal static bool IsDate(string s) { return Date(s) != DateTime.MinValue; }
        internal static DateTime Date(string s)
        {
            DateTime d;
            return DateTime.TryParseExact(s ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : DateTime.MinValue;
        }
        static bool Valid(FixedBlock b)
        {
            TimeSpan t;
            return !string.IsNullOrEmpty(b.Title) && TimeSpan.TryParseExact(b.Start ?? "", @"hh\:mm", CultureInfo.InvariantCulture, out t)
                && TimeSpan.TryParseExact(b.End ?? "", @"hh\:mm", CultureInfo.InvariantCulture, out t) && !string.IsNullOrEmpty(b.Days);
        }

        static readonly string[] DayNames = { "sun", "mon", "tue", "wed", "thu", "fri", "sat" };

        /// Whether the block starts on this calendar day.
        public static bool StartsOn(FixedBlock b, DateTime day)
        {
            day = day.Date;
            string d = (b.Days ?? "").ToLowerInvariant();
            if (IsDate(d)) return Date(d) == day;
            if (d == "daily") return true;
            bool weekend = day.DayOfWeek == DayOfWeek.Saturday || day.DayOfWeek == DayOfWeek.Sunday;
            if (d == "weekdays") return !weekend;
            if (d == "weekends") return weekend;
            return d.Split(',').Select(x => x.Trim()).Contains(DayNames[(int)day.DayOfWeek]);
        }

        /// The block's span when it starts on `day`.
        public static BlockSpan On(FixedBlock b, DateTime day)
        {
            var from = day.Date + b.From; var to = day.Date + b.To;
            if (to <= from) to = to.AddDays(1);
            return new BlockSpan { Block = b, From = from, To = to };
        }

        /// Every block that overlaps the time from `a` to `b`, in order. `blocks` defaults to the saved ones.
        public static List<BlockSpan> Between(DateTime a, DateTime b, IList<FixedBlock> blocks = null)
        {
            var list = new List<BlockSpan>();
            var src = blocks ?? All;
            if (src.Count == 0 || b <= a) return list;
            for (var day = a.Date.AddDays(-1); day <= b.Date; day = day.AddDays(1))
                foreach (var x in src)
                {
                    if (!StartsOn(x, day)) continue;
                    var s = On(x, day);
                    if (s.From < b && s.To > a) list.Add(s);
                }
            return list.OrderBy(x => x.From).ToList();
        }

        internal static bool CoversNight(DateTime from, DateTime to)
        {
            var t = from.Date.AddHours(NightHour);
            if (t < from) t = t.AddDays(1);
            return t < to;
        }

        /// The day "today" stays on while a shift that started on an earlier day is still running (or ended only a
        /// little while ago): a night shift does not turn into tomorrow at 04:00. Null when no shift holds the day.
        public static DateTime? ShiftDay(DateTime now, DateTime plainDay)
        {
            if (Data == null) Load();
            if (Data.Blocks.Count == 0 || !Data.Blocks.Any(x => x.Shift)) return null;
            foreach (var s in Between(now.AddDays(-2), now.AddMinutes(1)))
            {
                if (!s.Shift || s.From > now || now >= s.To.AddMinutes(ShiftDayGraceMin)) continue;
                var started = s.From.AddHours(-SleepLog.DayStartsAt).Date;
                if (started < plainDay) return started;
            }
            return null;
        }

        /// The night shift that ended in the 14 hours before `wake` (you slept after it), or null.
        public static BlockSpan NightBefore(DateTime wake, IList<FixedBlock> blocks = null)
        {
            return Between(wake.AddHours(-14), wake, blocks).LastOrDefault(s => s.Night && s.To <= wake && s.To > wake.AddHours(-14));
        }

        /// How many night shifts in a row ended just before this wake-up, each on the morning before the last.
        public static int NightsInARow(DateTime wake, IList<FixedBlock> blocks = null)
        {
            int n = 0;
            var at = wake;
            for (int i = 0; i < 14; i++)
            {
                var s = NightBefore(at, blocks);
                if (s == null) break;
                n++;
                at = s.From.AddHours(-2); // the wake-up before that shift, roughly
            }
            return n;
        }

        // ------------------------------------------------------------ typing a block

        static readonly RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        const string ClockPart = @"\d{1,2}(?:[:.]?\d{2})?\s*(?:am|pm|a|p)?";
        static readonly Regex RangeRx = new Regex(@"(?:^|\s)(?:from\s+)?(" + ClockPart + @")\s*(?:-|–|—|to|until|till)\s*(" + ClockPart + @")(?=\s|$|,)", Opt);
        static readonly Regex DateRx = new Regex(@"(?:^|\s)(?:on\s+)?(\d{4}-\d{1,2}-\d{1,2}|today|tonight|tomorrow|tmrw)(?=\s|$|,)", Opt);
        static readonly Regex DayRx = new Regex(@"(?:^|\s|,)(?:every\s+|on\s+)?(daily|every\s*day|weekdays|weekends|mon(?:day)?s?|tue(?:s|sday)?s?|wed(?:nesday)?s?|thu(?:r|rs|rsday)?s?|fri(?:day)?s?|sat(?:urday)?s?|sun(?:day)?s?)(?=\s|$|,)", Opt);
        static readonly Regex ShiftRx = new Regex(@"(?:^|\s)!shift(?=\s|$)", Opt);
        static readonly Regex BlockRx = new Regex(@"(?:^|\s)!(?:block|fixed)(?=\s|$)", Opt);
        static readonly Regex ShiftWordRx = new Regex(@"\b(shift|on[- ]?call|nights?)\b", Opt);

        /// One clock time from a range. Without am/pm the hour is taken as typed on a 24-hour clock.
        static bool ParseClock(string s, out TimeSpan t, out bool marked)
        {
            s = (s ?? "").Trim().ToLowerInvariant().Replace(".", ":");
            marked = s.EndsWith("am") || s.EndsWith("pm") || s.EndsWith("a") || s.EndsWith("p");
            return SleepLog.TryParseClock(s, true, out t);
        }

        /// Fills a block from one typed line, e.g. "Clinic mon,wed 9:00-13:00" or "Night shift tomorrow 20:00-08:00".
        /// `today` is the day "today" and "tomorrow" count from. False (and nothing changed) when no time range is found.
        public static bool Apply(FixedBlock b, string text, DateTime today)
        {
            string s = " " + (text ?? "").Trim() + " ";
            var m = RangeRx.Match(s);
            if (!m.Success) return false;
            TimeSpan from, to; bool fromMarked, toMarked;
            if (!ParseClock(m.Groups[1].Value, out from, out fromMarked) || !ParseClock(m.Groups[2].Value, out to, out toMarked)) return false;
            // "9-5", "8-1": an end with no am/pm that would make a day block run past midnight is read as the afternoon
            if (!toMarked && !fromMarked && to < from && from.TotalHours <= 12 && to.TotalHours < 12 && to.TotalHours + 12 > from.TotalHours)
                to = to.Add(TimeSpan.FromHours(12));
            s = s.Remove(m.Index, m.Length).Insert(m.Index, " ");

            bool? shift = null;
            if (ShiftRx.IsMatch(s)) { shift = true; s = ShiftRx.Replace(s, " "); }
            if (BlockRx.IsMatch(s)) { shift = false; s = BlockRx.Replace(s, " "); }

            string days = null;
            var dm = DateRx.Match(s);
            if (dm.Success)
            {
                string w = dm.Groups[1].Value.ToLowerInvariant();
                DateTime d;
                if (w == "today" || w == "tonight") d = today.Date;
                else if (w == "tomorrow" || w == "tmrw") d = today.Date.AddDays(1);
                else if (!DateTime.TryParseExact(w, new[] { "yyyy-M-d", "yyyy-MM-dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) d = today.Date;
                days = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                s = s.Remove(dm.Index, dm.Length).Insert(dm.Index, " ");
            }
            else
            {
                var picked = new List<string>();
                var dms = DayRx.Matches(s).Cast<Match>().ToList();
                foreach (var x in dms)
                {
                    string w = Regex.Replace(x.Groups[1].Value.ToLowerInvariant(), @"\s+", "");
                    if (w == "daily" || w == "everyday") { days = "daily"; continue; }
                    if (w == "weekdays" || w == "weekends") { days = w; continue; }
                    picked.Add(w.Substring(0, 3));
                }
                if (days == null && picked.Count > 0) days = string.Join(",", DayNames.Where(picked.Contains));
                for (int i = dms.Count - 1; i >= 0; i--) s = s.Remove(dms[i].Index, dms[i].Length).Insert(dms[i].Index, " ");
                s = Regex.Replace(s, @"(\s|^)(and|,)(?=\s|$)", " ", Opt);
            }

            string title = Regex.Replace(s, @"\s+", " ").Trim().Trim(',').Trim();
            if (title.Length == 0) title = shift == true ? "Shift" : "Fixed block";
            b.Title = title;
            b.Start = from.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
            b.End = to.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
            b.Days = days ?? b.Days ?? "daily";
            b.Shift = shift ?? ShiftWordRx.IsMatch(title);
            return true;
        }

        /// The typed line Apply would turn back into this block.
        public static string Format(FixedBlock b)
        {
            string days = b.Once ? b.Days : b.Days == "daily" ? "daily" : (b.Days ?? "");
            bool guessed = ShiftWordRx.IsMatch(b.Title ?? "");
            return b.Title + " " + days + " " + b.Start + "-" + b.End + (b.Shift && !guessed ? " !shift" : !b.Shift && guessed ? " !block" : "");
        }

        /// One line under the title, e.g. "Mon, Wed · 09:00–13:00" or "Tue 22 Dec · 20:00–08:00 next day · shift".
        public static string Summary(FixedBlock b)
        {
            var inv = CultureInfo.InvariantCulture;
            string days;
            if (b.Once) days = Date(b.Days).ToString("ddd d MMM", inv);
            else if (b.Days == "daily") days = "Every day";
            else if (b.Days == "weekdays") days = "Weekdays";
            else if (b.Days == "weekends") days = "Weekends";
            else days = string.Join(", ", b.Days.Split(',').Select(x => x.Length > 0 ? char.ToUpperInvariant(x[0]) + x.Substring(1) : x));
            var span = On(b, DateTime.Today);
            double hours = (span.To - span.From).TotalHours;
            string time = EnergyDay.Clock(span.From) + "–" + EnergyDay.Clock(span.To) + (span.To.Date > span.From.Date ? (hours >= 23.99 ? " (24 h)" : " next day") : "");
            return days + " · " + time + (b.Shift ? " · shift" : "");
        }
    }

    // ---------------------------------------------------------------- Shell: the Settings card

    partial class Shell
    {
        string editBlock;      // the id of the block being edited on the Settings page
        string newBlockText;   // what is typed in the add box, kept across redraws
        string blockError;     // a line under the add box when the last try had no time range in it

        /// "Shifts and fixed times" on the Settings page: one row per block, click one to edit it as a typed line.
        void DrawBlocksSettings()
        {
            var all = FixedBlocks.All;
            var today = SleepLog.Today(Now());
            setCol.Children.Add(SetCaps("Shifts and fixed times"));
            var card = SetCard(setCol);
            var intro = new TextBlock
            {
                Text = "Plan my day keeps these free. A shift also moves your bedtime and energy curve, so night shifts and 24-hour calls are planned around the hours you are really awake.",
                FontSize = Z(10.5), Foreground = T.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, Sp(10, 9), 0, 6)
            };
            card.Children.Add(intro);

            foreach (var b in all.OrderBy(x => x.Once ? 1 : 0).ThenBy(x => x.Once ? FixedBlocks.Date(x.Days) : DateTime.MinValue).ThenBy(x => x.From).ToList())
            {
                var row = new Grid { Margin = new Thickness(0, 3, 0, 5), Background = Brushes.Transparent };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                // a filled mark for a shift, a hollow one for a fixed block
                row.Children.Add(new Border
                {
                    Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = b.Shift ? (Brush)T.Strong : Brushes.Transparent,
                    BorderBrush = T.Strong, BorderThickness = new Thickness(1.5), HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, Z(5), 0, 0), ToolTip = b.Shift ? "Shift" : "Fixed block"
                });
                if (editBlock == b.Id)
                {
                    var tb = Box(12); tb.TextWrapping = TextWrapping.Wrap; tb.Text = FixedBlocks.Format(b);
                    var host = new Border { CornerRadius = new CornerRadius(12), Background = T.Raised, BorderBrush = T.Strong, BorderThickness = new Thickness(1.5), Padding = new Thickness(9, 4, 9, 5), Child = tb };
                    Grid.SetColumn(host, 1); Grid.SetColumnSpan(host, 2); row.Children.Add(host);
                    var bb = b;
                    tb.KeyDown += (s, e) =>
                    {
                        if (e.Key == Key.Escape) { e.Handled = true; editBlock = null; DrawSettings(); }
                        else if (e.Key == Key.Enter)
                        {
                            e.Handled = true;
                            if (FixedBlocks.Apply(bb, tb.Text, today)) { FixedBlocks.Save(); editBlock = null; BlocksChanged(); }
                            else tb.Foreground = T.Danger;
                        }
                    };
                    Dispatcher.BeginInvoke(new Action(() => { Activate(); tb.Focus(); tb.CaretIndex = tb.Text.Length; }));
                }
                else
                {
                    var sp = new StackPanel { Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = "Click to change" };
                    sp.Children.Add(new TextBlock { Text = b.Title, FontSize = Z(12), Foreground = T.Text, TextWrapping = TextWrapping.Wrap });
                    sp.Children.Add(new TextBlock { Text = FixedBlocks.Summary(b), FontSize = Z(10.5), Foreground = T.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
                    string id = b.Id;
                    sp.MouseLeftButtonDown += (s, e) => { e.Handled = true; editBlock = id; DrawSettings(); };
                    Grid.SetColumn(sp, 1); row.Children.Add(sp);
                    var del = new Grid { Width = 18, Height = 18, Background = Brushes.Transparent, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Top, ToolTip = "Remove" };
                    var cross = Glyph("M1.5,1.5 L8.5,8.5 M8.5,1.5 L1.5,8.5", T.Faint, 1.3, 10, 10);
                    cross.HorizontalAlignment = HorizontalAlignment.Right;
                    del.Children.Add(cross);
                    del.MouseEnter += (s, e) => cross.Stroke = T.Danger;
                    del.MouseLeave += (s, e) => cross.Stroke = T.Faint;
                    var gone = b;
                    del.MouseLeftButtonDown += (s, e) => { e.Handled = true; all.Remove(gone); FixedBlocks.Save(); BlocksChanged(); };
                    Grid.SetColumn(del, 2); row.Children.Add(del);
                }
                card.Children.Add(row);
            }

            var add = Box(12);
            var hint = new TextBlock { Text = all.Count == 0 ? "Night shift tomorrow 20:00-08:00" : "Clinic mon,wed 9:00-13:00", FontSize = Z(12), Foreground = T.Faint, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 1) };
            var ag = new Grid(); ag.Children.Add(hint); ag.Children.Add(add);
            card.Children.Add(new PillBorder { Background = T.Raised, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 4, 0, 4), Child = ag, Cursor = Cursors.IBeam });
            card.Children.Add(new TextBlock
            {
                Text = blockError ?? "A name, the days (daily, weekdays, mon,wed, today, tomorrow or a date like 2026-12-24) and the hours. An end before the start runs into the next day; the same time twice is 24 hours. \"Shift\" or \"on call\" in the name, or !shift, makes it a shift.",
                FontSize = Z(10), Foreground = blockError != null ? (Brush)T.Danger : T.Faint, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, Sp(10, 9))
            });
            add.Text = newBlockText ?? "";
            Action sync = () => { hint.Visibility = add.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; };
            sync();
            add.TextChanged += (s, e) => { newBlockText = add.Text; sync(); };
            add.KeyDown += (s, e) =>
            {
                if (e.Key != Key.Enter || add.Text.Trim().Length == 0) return;
                e.Handled = true;
                var b = new FixedBlock { Id = "b" + Guid.NewGuid().ToString("N").Substring(0, 8) };
                if (!FixedBlocks.Apply(b, add.Text, today))
                {
                    blockError = "No hours found. Add them like 9:00-13:00 or 20:00-08:00.";
                    DrawSettings(); return;
                }
                blockError = null; newBlockText = null;
                all.Add(b); FixedBlocks.Save(); BlocksChanged();
                Dispatcher.BeginInvoke(new Action(() => { var box = FindAddBox(); if (box != null) box.Focus(); }));
            };
        }

        /// After a block was added, changed or removed: a shown plan no longer holds, and the curve may move.
        void BlocksChanged()
        {
            proposal = null;
            RefreshEnergy(false);
            DrawSettings();
        }

        /// The add box of the blocks card, for keeping the keyboard there after adding one.
        TextBox FindAddBox()
        {
            TextBox found = null;
            Action<DependencyObject> walk = null;
            walk = o =>
            {
                if (o == null || found != null) return;
                var tb = o as TextBox;
                if (tb != null && tb.Text.Length == 0 && tb.IsVisible && tb.Parent is Grid && ((Grid)tb.Parent).Parent is PillBorder) found = tb;
                int n = VisualTreeHelper.GetChildrenCount(o);
                for (int i = 0; i < n; i++) walk(VisualTreeHelper.GetChild(o, i));
            };
            walk(settingsView);
            return found;
        }

        /// Today's blocks on the chart: a pale band over the curve and a slim track under it, named when there is room.
        void DrawBlocksOnChart(Canvas c, Func<DateTime, double> X, double H, double W, Action<TextBlock, double, double> pin)
        {
            if (energy == null) return;
            foreach (var s in FixedBlocks.Between(energy.Wake, energy.NextWake))
            {
                double x0 = X(s.From), x1 = X(s.To), w = Math.Max(2, x1 - x0);
                var tip = s.Title + "  " + EnergyDay.Clock(s.From) + "–" + EnergyDay.Clock(s.To);
                var band = new Rectangle { Width = w, Height = H, RadiusX = 4, RadiusY = 4, Fill = T.Text, Opacity = 0.07, ToolTip = tip };
                Canvas.SetLeft(band, x0); c.Children.Add(band);
                var track = new Rectangle { Width = w, Height = 4, RadiusX = 2, RadiusY = 2, Fill = T.Strong, Opacity = s.Shift ? 0.85 : 0.5, ToolTip = tip };
                Canvas.SetLeft(track, x0); Canvas.SetTop(track, H + 4); c.Children.Add(track);
                if (w >= 44)
                {
                    var lbl = new TextBlock { Text = s.Title, FontSize = Z(9), Foreground = T.Text, Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = Math.Max(20, w - 10), IsHitTestVisible = false };
                    pin(lbl, x0, x1); Canvas.SetTop(lbl, 14); c.Children.Add(lbl);
                }
            }
        }
    }
}
