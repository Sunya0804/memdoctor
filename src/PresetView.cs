using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace MemDoctor
{
    // 게임 전 정리 화면: 끌 프로그램을 고르면 바로 저장하고, 확인 창을 거쳐 한 번에 종료한다.
    class PresetView : UiStack
    {
        class Item { public string Exe, Name, Note; public long Commit; public bool Running, On; }
        readonly UiTable<Item> running, stopped; readonly UiHead stoppedHead = new UiHead("지금은 꺼져 있는 항목"); readonly PresetEffect effect = new PresetEffect(); readonly UiButton run, add; readonly UiText problem = new UiText("", 13) { Ink = () => Palette.Current.WarnText, Visible = false, Margin = new Padding(0, UiScale.Pixels(8), 0, 0) };
        readonly TextBox custom = new TextBox { Width = UiScale.Pixels(230), AccessibleName = "실행 파일 이름", Margin = new Padding(0, UiScale.Pixels(6), UiScale.Pixels(8), 0) }; readonly UiActions entry;
        readonly HashSet<string> extras = new HashSet<string>(); List<Row> groups = new List<Row>(); List<string> selected = new List<string>(); long max;
        public event Action<List<string>> Saved; public event Action RunRequested;
        public string Title { get; private set; } = "게임 전에 끌 프로그램을 고르세요";

        public PresetView()
        {
            running = Table(70, "지금 실행 중인 추천 항목이 없습니다", new UiColumn<Item> { Width = 240, Text = i => Fmt.Size(i.Commit), Bold = i => true, Bar = i => max > 0 ? (double)i.Commit / max : 0 }); running.AccessibleName = "종료할 프로그램";
            stopped = Table(42, "", new UiColumn<Item> { Width = 110, Right = true, Text = i => "실행 중 아님", Ink = i => Palette.Muted }); stopped.AccessibleName = "지금은 꺼져 있는 항목"; stopped.Specs[1].Sub = null; stopped.Specs[1].Bold = null; stopped.Tip = (i, column) => i.Exe + (i.Note == i.Exe ? "" : "\n" + i.Note);
            var addNow = UiActions.Button("추가", AddCustom); entry = new UiActions(custom, addNow) { Visible = false, Margin = new Padding(0, UiScale.Pixels(20), 0, 0) };
            custom.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; AddCustom(); } else if (e.KeyCode == Keys.Escape) { e.Handled = e.SuppressKeyPress = true; ShowEntry(false); add.Focus(); } };
            add = UiActions.Button("다른 프로그램 추가", () => ShowEntry(true)); add.Margin = new Padding(0, UiScale.Pixels(20), 0, 0);
            run = UiActions.Button("종료", () => { if (RunRequested != null) RunRequested(); }, true); run.AutoSize = false; run.Height = UiScale.Pixels(44); run.Font = UiFonts.Get(15, true); run.Margin = new Padding(0, UiScale.Pixels(18), 0, UiScale.Pixels(14));
            var card = Card(new UiHead("정리하면 이렇게 됩니다"), effect, run, UiText.Muted("종료하기 전에 한 번 더 확인합니다. 저장하지 않은 작업은 사라집니다.", 13)); card.Margin = new Padding(0, 0, 0, UiScale.Pixels(28));
            var launchers = UiText.Muted("Steam 같은 게임 런처는 끄면 게임도 꺼질 수 있어 추천하지 않습니다.", 13); launchers.Margin = new Padding(0, UiScale.Pixels(20), 0, 0);
            Controls.Add(new UiColumns(new UiStack(new UiHead("종료할 프로그램", "실행 중인 항목"), running, add, entry, problem), new UiStack(card, stoppedHead, stopped, launchers)));
        }
        UiTable<Item> Table(int height, string empty, UiColumn<Item> last)
        {
            var table = new UiTable<Item>(i => i.Exe, height, new UiColumn<Item> { Width = 42, Text = i => i.On ? "선택함" : "선택 안 함", Paint = (g, r, i) => { int size = UiScale.Pixels(18); UiChecks.Draw(g, new Rectangle(r.X, r.Y + (r.Height - size) / 2, size, size), i.On, true, false); } },
                new UiColumn<Item> { Width = 180, Grow = 1, SubBelow = true, Text = i => i.Name, Sub = i => i.Note, Bold = i => true }, last) { HeaderStyle = ColumnHeaderStyle.None, Empty = empty };
            table.CellClicked += (i, column) => Toggle(i); table.SpacePressed += () => Toggle(table.Selected); return table;
        }
        void Toggle(Item item) { if (item == null) return; if (!selected.Remove(item.Exe)) selected.Add(item.Exe); Save(); }
        void Save() { if (Saved != null) Saved(selected); }
        void ShowEntry(bool show) { entry.Visible = show; add.Visible = !show; problem.Visible = false; UiFlow.Reflow(entry); if (show) custom.Focus(); }
        void Problem(string text) { problem.Text = text; problem.Visible = text.Length > 0; UiFlow.Reflow(problem); }
        void AddCustom()
        {
            string name = custom.Text.Trim().ToLowerInvariant(); if (name.Length == 0) { Problem("종료할 프로그램의 실행 파일 이름을 적으세요. 예: chrome.exe"); return; }
            if (name.IndexOfAny(new[] { '\\', '/', '|', '"', ':', '*', '?' }) >= 0) { Problem("경로 대신 실행 파일 이름만 입력하세요."); return; }
            if (!name.EndsWith(".exe")) name += ".exe"; if (groups.Any(g => g.Protected && string.Equals(g.Exe, name, StringComparison.OrdinalIgnoreCase))) { Problem(name + ": Windows에 꼭 필요한 프로그램이라 종료할 수 없습니다."); return; }
            Problem(""); custom.Clear(); if (!selected.Contains(name)) selected.Add(name); Save();
        }

        public void Apply(Snapshot snap, List<Row> rows, List<string> preset, bool busy)
        {
            groups = rows; selected = preset; foreach (string exe in preset) if (!KillPresets.Suggestions.Any(s => s.Key == exe)) extras.Add(exe);
            var live = rows.Where(r => !r.Protected).GroupBy(r => r.Exe.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.ToList()); var items = new List<Item>();
            foreach (var pair in KillPresets.Suggestions.Concat(extras.Select(e => new KeyValuePair<string, string>(e, null))))
            {
                List<Row> hits; live.TryGetValue(pair.Key, out hits); var item = new Item { Exe = pair.Key, On = preset.Contains(pair.Key), Running = hits != null, Commit = hits == null ? 0 : hits.Sum(r => r.Commit) };
                int at = pair.Value == null ? -1 : pair.Value.IndexOf(" (", StringComparison.Ordinal); item.Name = pair.Value == null ? hits == null ? pair.Key : hits[0].Display : at < 0 ? pair.Value : pair.Value.Substring(0, at);
                item.Note = pair.Value == null ? pair.Key + ", 직접 추가함" : at < 0 ? pair.Key : pair.Value.Substring(at + 2).TrimEnd(')'); items.Add(item);
            }
            var on = items.Where(i => i.Running).OrderByDescending(i => i.Commit).ToList(); var off = items.Where(i => !i.Running).OrderByDescending(i => i.On).ToList(); max = on.Select(i => i.Commit).DefaultIfEmpty(0).Max();
            running.SetRows(on); stopped.SetRows(off); if (stopped.Visible != off.Count > 0) { stopped.Visible = stoppedHead.Visible = off.Count > 0; UiFlow.Reflow(stopped); }
            var chosen = on.Where(i => i.On).ToList(); long freed = chosen.Sum(i => i.Commit), left = Math.Max(0, snap.CommitLimit - snap.CommitTotal);
            effect.Set(left, left + freed); run.Enabled = chosen.Count > 0 && !busy; run.Text = chosen.Count == 0 ? "종료할 프로그램을 고르세요" : chosen.Count + "개 종료";
            Title = chosen.Count > 0 ? "게임 전에 " + Fmt.GB(freed) + "를 비웁니다" : preset.Count > 0 ? "골라 둔 프로그램이 모두 꺼져 있습니다" : "게임 전에 끌 프로그램을 고르세요";
        }
    }

    // 지금 남은 양에서 정리한 뒤 남는 양으로
    class PresetEffect : UiPaint, IFlow
    {
        string before = "-", after = "-";
        public PresetEffect() { AccessibleRole = AccessibleRole.StaticText; }
        public int HeightFor(int width) { return S(66); }
        public void Set(long now, long then) { before = Fmt.GB(now); after = Fmt.GB(then); AccessibleName = "지금 남은 양 " + before + ", 정리한 뒤 " + after; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Font small = UiFonts.Get(13), left = UiFonts.Get(22, true), right = UiFonts.Get(34, true); int bottom = Height, l = UiType.Width(before, left) + S(2), r = UiType.Width(after, right) + S(2);
            UiType.One(e.Graphics, "지금 남은 양", small, new Rectangle(0, bottom - S(54), Width / 2, S(20)), Palette.Muted); UiType.One(e.Graphics, before, left, new Rectangle(0, bottom - S(34), l, S(34)), Palette.Text);
            UiType.One(e.Graphics, "정리한 뒤", small, new Rectangle(Width / 2, 0, Width - Width / 2, S(20)), Palette.Muted, TextFormatFlags.Right); UiType.One(e.Graphics, after, right, new Rectangle(Width - r, bottom - S(46), r, S(46)), Palette.Text);
            int x1 = l + S(14), x2 = Width - r - S(14); if (x2 > x1) using (var p = new Pen(Palette.Border, UiScale.Factor * 2)) e.Graphics.DrawLine(p, x1, bottom - S(17), x2, bottom - S(17));
        }
    }
}
