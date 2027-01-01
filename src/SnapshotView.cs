using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MemDoctor
{
    // 스냅샷 비교 화면: 저장한 시점을 고르면 지금(또는 다른 시점)과 무엇이 달라졌는지 보인다.
    class SnapshotView : UiStack
    {
        class Choice { public SavedSnapshot Snapshot; public override string ToString() { return Snapshot == null ? "지금 상태" : Snapshot.Name + ", " + When(Snapshot.Time); } }
        class Change { public string Key, Name, Tip = ""; public long Before, After; public bool Unknown; public long Delta { get { return After - Before; } } }
        const int TopApps = 5, FewRows = 8;
        readonly SnapshotStore store; readonly Func<SavedSnapshot> current; readonly List<SavedSnapshot> examples = new List<SavedSnapshot>(); List<SavedSnapshot> list = new List<SavedSnapshot>(); SavedSnapshot chosen;
        readonly UiFigures figures = new UiFigures(140) { Margin = new Padding(0, 0, 0, UiScale.Pixels(20)) }; readonly SnapshotLegend legend = new SnapshotLegend(); readonly UiTable<Change> changes; readonly UiTable<AppDelta> apps; readonly UiTable<PoolDelta> pools;
        readonly UiText note = UiText.Muted("", 13), poolNote = UiText.Muted("", 13), problem = new UiText("") { Ink = () => Palette.Current.WarnText, Visible = false, Margin = new Padding(0, 0, 0, UiScale.Pixels(16)) };
        readonly UiHead listHead = new UiHead("비교할 시점"); readonly UiStack cards = new UiStack(), result, details, guide; readonly UiText targetHead = Caption("비교 대상"); readonly UiButton remove, more; readonly ComboBox target; readonly TextBox name; readonly ContextMenuStrip menu = new ContextMenuStrip();
        bool loaded, busy, syncing, showAll; int generation; long scale; SnapshotDiff diff;
        public event Action Changed;
        public bool IsBusy { get { return busy; } }
        public bool IsComparing { get; private set; }
        public string Title { get; private set; } = "저장한 상태를 읽는 중입니다";
        public string Subtitle { get; private set; } = "";

        public SnapshotView(bool memoryOnly, Func<SavedSnapshot> getCurrent, Func<string, string> poolDescription)
        {
            current = getCurrent; store = memoryOnly ? null : new SnapshotStore(SnapshotStore.DefaultFolder);
            Func<long, Color?> ink = d => d > 0 ? (Color?)Palette.Current.WarnText : null;
            changes = new UiTable<Change>(c => c.Key, 67,
                new UiColumn<Change> { Width = 150, Text = c => c.Name, Bold = c => true },
                new UiColumn<Change> { Width = 220, Grow = 1, Text = c => "이전 " + Fmt.GB(c.Before) + ", 이후 " + Fmt.GB(c.After), Paint = DrawChange },
                new UiColumn<Change> { Width = 104, Right = true, Text = c => Fmt.Signed(c.Delta), Bold = c => true, Ink = c => c.Unknown ? ink(c.Delta) : null }) { HeaderStyle = ColumnHeaderStyle.None, Empty = "달라진 것이 없습니다", AccessibleName = "무엇이 달라졌나요", Tip = (c, i) => c.Tip.Length > 0 ? c.Tip : null };
            apps = new UiTable<AppDelta>(d => d.Key, 41,
                new UiColumn<AppDelta> { Title = "프로그램", Width = 170, Grow = 1, Text = d => d.Display, Sub = d => d.Status == DiffStatus.Added ? "새로 켜짐" : d.Status == DiffStatus.Removed ? "꺼짐" : "", Bold = d => true },
                new UiColumn<AppDelta> { Title = "이전 할당", Width = 92, Right = true, From = 560, Text = d => Fmt.Size(d.CommitBefore) },
                new UiColumn<AppDelta> { Title = "이후 할당", Width = 92, Right = true, From = 560, Text = d => Fmt.Size(d.CommitAfter) },
                new UiColumn<AppDelta> { Title = "변화", Width = 98, Right = true, Text = d => Fmt.Signed(d.CommitDelta), Bold = d => true },
                new UiColumn<AppDelta> { Title = "핸들 변화", Width = 92, Right = true, Text = d => Count(d.HandlesDelta) },
                new UiColumn<AppDelta> { Title = "프로세스 수", Width = 110, Right = true, Text = d => d.CountBefore == d.CountAfter ? d.CountAfter.ToString() : d.CountBefore + " → " + d.CountAfter }) { Empty = "1 MB 이상 달라진 프로그램이 없습니다", AccessibleName = "프로그램별 변화" };
            pools = new UiTable<PoolDelta>(p => p.Tag, 41,
                new UiColumn<PoolDelta> { Title = "태그", Width = 80, Text = p => p.Tag, Bold = p => true },
                new UiColumn<PoolDelta> { Title = "쓰는 곳", Width = 160, Grow = 1, Text = p => { string d = poolDescription(p.Tag); return string.IsNullOrEmpty(d) ? "알려진 설명이 없습니다" : d; }, Ink = p => Palette.Muted },
                new UiColumn<PoolDelta> { Title = "이전", Width = 92, Right = true, Text = p => Fmt.Size(p.Before) },
                new UiColumn<PoolDelta> { Title = "이후", Width = 92, Right = true, Text = p => Fmt.Size(p.After) },
                new UiColumn<PoolDelta> { Title = "변화", Width = 98, Right = true, Text = p => Fmt.Signed(p.Delta), Bold = p => true }) { Empty = "1 MB 이상 달라진 태그가 없습니다", AccessibleName = "커널 풀 변화" };
            int gap = UiScale.Pixels(12), section = UiScale.Pixels(32); note.Margin = new Padding(0, gap, 0, 0); poolNote.Margin = new Padding(0, gap, 0, 0);
            result = new UiStack(figures, legend, changes, note);
            more = UiActions.Button("모두 보기", () => { showAll = !showAll; ShowDetails(); }); more.Margin = new Padding(0, gap, 0, 0);
            details = new UiStack(new UiHead("프로그램별 자세히") { Margin = new Padding(0, section, 0, 0) }, apps, more, new UiHead("커널 풀") { Margin = new Padding(0, section, 0, 0) }, pools, poolNote);

            guide = UiStack.Card(new UiHead("이렇게 쓰세요"), UiText.Muted("1. 게임이나 작업을 시작하기 전에 지금 상태를 저장합니다.\n2. 끝난 뒤 이 화면을 다시 엽니다.\n3. 어떤 프로그램이 얼마나 늘었는지, 돌아오지 않은 메모리가 있는지 확인합니다."));
            remove = UiActions.Button("삭제", AskDelete); remove.Margin = new Padding(0, UiScale.Pixels(8), 0, 0);
            target = new UiComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "비교 대상" }; target.SelectedIndexChanged += (s, e) => { if (!syncing) CompareSelected(); };
            name = new TextBox { AccessibleName = "저장할 이름", MaxLength = 60, AutoSize = false, Height = UiScale.Pixels(28) }; name.KeyDown += async (s, e) => { if (e.KeyCode != Keys.Enter) return; e.Handled = e.SuppressKeyPress = true; await SaveCurrent(); };
            var stored = UiText.Muted("이름을 비워 두면 저장한 시각을 이름으로 씁니다. 저장한 상태는 이 PC에만 남습니다. 프로그램별 할당, 핸들, 커널 풀 크기를 담습니다.", 13); stored.Margin = new Padding(0, gap, 0, 0);
            var side = new UiStack(listHead, cards, remove, targetHead, target, Caption("새로 저장할 이름"), name, stored);
            menu.Items.Add("삭제…", null, (s, e) => AskDelete()); menu.Opening += (s, e) => { var card = menu.SourceControl as SnapshotCard; e.Cancel = busy || card == null; if (card != null) card.Checked = true; UiTheme.StyleMenu(menu); };
            Controls.AddRange(new Control[] { problem, new UiColumns(new UiStack(guide, result), side), details }); result.Visible = details.Visible = remove.Visible = target.Visible = targetHead.Visible = guide.Visible = false;
        }
        static UiText Caption(string text) { return new UiText(text, 13, true) { Margin = new Padding(0, UiScale.Pixels(24), 0, UiScale.Pixels(6)) }; }
        static string Count(long v) { return v.ToString("+#,0;-#,0;0"); }
        internal static string When(DateTime t) { return t.Date == DateTime.Today ? "오늘 " + t.ToString("HH:mm") : t.Date == DateTime.Today.AddDays(-1) ? "어제 " + t.ToString("HH:mm") : t.ToString(t.Year == DateTime.Today.Year ? "M월 d일 HH:mm" : "yyyy년 M월 d일 HH:mm"); }
        void DrawChange(Graphics g, Rectangle r, Change c)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias; int number = UiScale.Pixels(68), bar = UiScale.Pixels(10), step = UiScale.Pixels(23), top = r.Y + r.Height / 2 - step;
            for (int i = 0; i < 2; i++)
            {
                long value = i == 0 ? c.Before : c.After; int y = top + i * step;
                UiBars.Draw(g, new RectangleF(r.X, y + (step - bar) / 2f, r.Width - number, bar), scale > 0 ? (double)value / scale : 0, i == 0 ? SnapshotLegend.Past : c.Unknown ? Palette.Current.Segments[6] : Palette.Current.Line);
                UiType.One(g, Fmt.GB(value), UiFonts.Get(13), new Rectangle(r.Right - number, y, number, step), Palette.Muted, TextFormatFlags.Right);
            }
        }

        public void EnsureLoaded() { if (!loaded && !busy) Reload(null); }
        public void RefreshCurrent() { if (loaded && !busy && !IsComparing && target.SelectedItem != null && ((Choice)target.SelectedItem).Snapshot == null) CompareSelected(); }
        void Say(string title, string subtitle) { Title = title; Subtitle = subtitle; if (Changed != null) Changed(); }
        void Problem(string text) { if (problem.Text == text) return; problem.Text = text; problem.Visible = text.Length > 0; UiFlow.Reflow(problem); }
        // 목록에는 이름과 시각만 있어 크기와 비교에 쓸 내용은 파일을 마저 읽는다. 읽지 못한 파일도 지울 수 있게 목록에 남긴다.
        Task<List<SavedSnapshot>> ReadList() { return store == null ? Task.FromResult(examples.OrderByDescending(s => s.Time).ToList()) : Task.Run(() => store.List().Select(s => { string error; return SnapshotStore.Load(s.FilePath, out error) ?? s; }).ToList()); }
        async void Reload(SavedSnapshot select)
        {
            busy = true; try { var next = await ReadList(); if (IsDisposed) return; loaded = true; busy = false; ApplyList(next, select); }
            catch (Exception ex) { if (!IsDisposed) { Say("저장한 상태를 읽지 못했습니다", ""); Problem("목록 읽기 오류: " + ex.Message); } }
            finally { busy = false; }
        }
        static bool Same(SavedSnapshot a, SavedSnapshot b) { return a != null && b != null && (a.FilePath != null ? a.FilePath == b.FilePath : a.Time == b.Time && a.Name == b.Name); }
        void ApplyList(List<SavedSnapshot> next, SavedSnapshot select)
        {
            var old = target.SelectedItem as Choice; list = next; chosen = list.FirstOrDefault(s => Same(s, select ?? chosen)) ?? list.FirstOrDefault(); syncing = true;
            try
            {
                foreach (var c in cards.Controls.Cast<Control>().ToArray()) c.Dispose();
                foreach (var s in list) { var item = s; var card = new SnapshotCard(s) { Checked = s == chosen, ContextMenuStrip = menu }; card.CheckedChanged += (o, e) => { if (card.Checked && !syncing) { chosen = item; CompareSelected(); } }; cards.Controls.Add(card); }
                target.Items.Clear(); target.Items.Add(new Choice()); foreach (var s in list) target.Items.Add(new Choice { Snapshot = s });
                target.SelectedIndex = old == null || old.Snapshot == null ? 0 : list.FindIndex(s => Same(s, old.Snapshot)) + 1;
            }
            finally { syncing = false; }
            listHead.Note = list.Count == 0 ? "저장한 상태 없음" : "저장한 상태 " + list.Count + "개"; UiFlow.Reflow(cards); CompareSelected();
        }
        public async Task SaveCurrent()
        {
            if (busy) return; var snap = current(); if (snap == null) { Problem("메모리 정보를 읽는 중입니다. 잠시 뒤에 다시 저장하세요."); return; }
            snap.Name = string.IsNullOrWhiteSpace(name.Text) ? snap.Time.ToString("yyyy-MM-dd HH:mm") : name.Text.Trim(); busy = true; if (Changed != null) Changed();
            try
            {
                if (store == null) examples.Add(snap); else await Task.Run(() => store.Save(snap)); if (IsDisposed) return;
                var next = await ReadList(); if (IsDisposed) return; loaded = true; name.Clear(); Problem(""); busy = false; ApplyList(next, snap);
            }
            catch (Exception ex) { if (!IsDisposed) Problem("저장 오류: " + ex.Message); }
            finally { busy = false; if (!IsDisposed && Changed != null) Changed(); }
        }
        async void AskDelete()
        {
            var snap = chosen; if (busy || snap == null || MessageBox.Show(FindForm(), "“" + snap.Name + "” 상태를 지웁니다. 되돌릴 수 없습니다.\n계속할까요?", "저장한 상태 삭제", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            await DeleteSaved(snap);
        }
        async Task DeleteSaved(SavedSnapshot snap)
        {
            if (busy) return; busy = true;
            try
            {
                if (store == null) examples.RemoveAll(s => Same(s, snap)); else { string error = await Task.Run(() => { string why; return store.Delete(snap.FilePath, out why) ? null : why; }); if (error != null) throw new InvalidOperationException(error); }
                var next = await ReadList(); if (IsDisposed) return; Problem(""); busy = false; ApplyList(next, null);
            }
            catch (Exception ex) { if (!IsDisposed) Problem("삭제 오류: " + ex.Message); }
            finally { busy = false; }
        }

        void ShowResult(bool show) { result.Visible = details.Visible = show; UiFlow.Reflow(result); } // 숨은 화면에서는 Visible이 늘 false라 비교하지 않는다
        async void CompareSelected()
        {
            int version = ++generation; var first = chosen; var choice = target.SelectedItem as Choice; bool any = first != null; if (remove.Visible != any || guide.Visible == any) { remove.Visible = target.Visible = targetHead.Visible = any; guide.Visible = !any; UiFlow.Reflow(remove); UiFlow.Reflow(guide); }
            if (first == null) { IsComparing = false; diff = null; ShowResult(false); Say("아직 저장한 상태가 없습니다", "지금 상태를 저장해 두면 게임이나 작업이 끝난 뒤 무엇이 늘었는지 볼 수 있습니다."); return; }
            string label = "“" + (first.Name.Length > 18 ? first.Name.Substring(0, 17) + "…" : first.Name) + "” 삭제"; if (remove.Text != label) { remove.Text = label; UiFlow.Reflow(remove); }
            IsComparing = true;
            try
            {
                var second = choice == null || choice.Snapshot == null ? current() : choice.Snapshot;
                if (second == null) { Say("메모리 정보를 읽는 중입니다", ""); return; }
                if (first.CommitTotal == 0 || second.CommitTotal == 0) throw new InvalidOperationException("저장한 파일을 읽을 수 없습니다. 다른 시점을 고르세요.");
                var next = await Task.Run(() => SnapshotDiff.Compare(first, second)); if (IsDisposed || version != generation) return; Problem(""); ApplyDiff(next);
            }
            catch (Exception ex) { if (!IsDisposed && version == generation) { ShowResult(false); Say("비교하지 못했습니다", ""); Problem("비교 오류: " + ex.Message); } }
            finally { if (version == generation) IsComparing = false; }
        }
        static UiFigures.Figure Figure(string label, long before, long after, bool bytes, bool warn = false)
        {
            long d = after - before; if (!bytes && (before < 0 || after < 0)) return new UiFigures.Figure { Label = label, Value = "-", Note = "검사 기록 없음" };
            return new UiFigures.Figure { Label = label, Value = bytes ? Fmt.Signed(d) : Count(d) + "개", Note = "이전 " + (bytes ? Fmt.GB(before) : before.ToString("N0") + "개"), Ink = warn && d >= 1L << 30 ? (Func<Color>)(() => Palette.Current.WarnText) : null };
        }
        void ApplyDiff(SnapshotDiff next)
        {
            diff = next; SavedSnapshot b = diff.Before, a = diff.After; string later = a.Name.Length == 0 ? "지금" : "“" + a.Name + "”", elapsed = SnapshotDiff.FormatElapsed(diff.Elapsed); long commit = a.CommitTotal - b.CommitTotal, unknown = a.UnknownCommit - b.UnknownCommit;
            figures.Set(Figure("할당", b.CommitTotal, a.CommitTotal, true), Figure("출처 불명", b.UnknownCommit, a.UnknownCommit, true, true), Figure("RAM 사용", b.PhysUsed, a.PhysUsed, true), Figure("논페이지드 풀", b.KernelNonpaged, a.KernelNonpaged, true),
                Figure("페이지드 풀", b.KernelPaged, a.KernelPaged, true), Figure("좀비 프로세스", b.Zombies, a.Zombies, false), Figure("프로세스 수", b.ProcessCount, a.ProcessCount, false));
            legend.Set("무엇이 달라졌나요", b.Name, a.Name.Length == 0 ? "지금" : a.Name);
            // 막대에는 많이 달라진 프로그램만 두고, 나머지는 합쳐서 전체와 어긋나지 않게 한다.
            var top = diff.Apps.Where(d => Math.Abs(d.CommitDelta) >= 1 << 20).Take(TopApps).ToList(); var rows = top.Select(d => new Change { Key = d.Key, Name = d.Display, Before = d.CommitBefore, After = d.CommitAfter, Tip = d.Display + "\n" + d.Exe + ", 핸들 " + Count(d.HandlesDelta) + ", GDI " + Count(d.GdiAfter - d.GdiBefore) }).ToList();
            rows.Add(new Change { Key = "?unknown", Name = "출처 불명", Before = b.UnknownCommit, After = a.UnknownCommit, Unknown = true, Tip = "어느 프로그램에도 속하지 않는 메모리입니다" });
            rows.Add(new Change { Key = "?rest", Name = "그 외 프로그램", Before = b.Apps.Sum(x => x.Commit) - top.Sum(d => d.CommitBefore), After = a.Apps.Sum(x => x.Commit) - top.Sum(d => d.CommitAfter) });
            scale = rows.Max(r => Math.Max(r.Before, r.After)); changes.SetRows(rows.OrderByDescending(r => r.Delta));
            int added = diff.Apps.Count(d => d.Status == DiffStatus.Added), gone = diff.Apps.Count(d => d.Status == DiffStatus.Removed); note.Text = "새로 켜진 프로그램 " + added + "개, 꺼진 프로그램 " + gone + "개. " + elapsed + " 동안의 변화입니다.";
            ShowDetails(); ShowResult(true);
            string than = "“" + b.Name + "”보다 " + (a.Name.Length == 0 ? "" : later + "의 "); Say(Math.Abs(commit) < 50L << 20 ? than + "할당이 거의 그대로입니다" : than + "할당이 " + Fmt.GB(Math.Abs(commit)) + (commit > 0 ? " 늘었습니다" : " 줄었습니다"),
                commit > 0 && unknown >= 50L << 20 ? (unknown < commit ? "그중 " + Fmt.GB(unknown) + "는 출처 불명입니다. 프로그램을 끝내도 돌아오지 않을 수 있습니다." : "출처 불명 메모리가 " + Fmt.GB(unknown) + " 늘었습니다. 프로그램을 끝내도 돌아오지 않을 수 있습니다.") : elapsed + " 동안 달라진 양입니다.");
        }
        void ShowDetails()
        {
            if (diff == null) return; bool many = Math.Max(diff.Apps.Count, diff.Pools.Count) > FewRows; more.Visible = many; more.Text = showAll ? "줄여 보기" : "목록 모두 보기";
            apps.SetRows(showAll ? diff.Apps : diff.Apps.Take(FewRows)); pools.SetRows(showAll ? diff.Pools : diff.Pools.Take(FewRows)); bool missing = diff.Before.Pools.Count == 0 || diff.After.Pools.Count == 0; pools.Visible = !missing;
            UiFlow.Reflow(more); poolNote.Text = missing ? "두 시점 모두 관리자 권한으로 저장해야 커널 풀을 비교할 수 있습니다." : "1 MB 이상 달라진 태그만 많이 달라진 순서로 최대 50개까지 보입니다.";
        }
        protected override void Dispose(bool disposing) { base.Dispose(disposing); if (disposing) menu.Dispose(); }
    }

    // 제목 오른쪽에 두 막대가 어느 시점인지 색으로 적는다.
    class SnapshotLegend : UiHead
    {
        string before = "", after = ""; public static Color Past { get { return Palette.Blend(Palette.Surface, Palette.Muted, .45f); } }
        public SnapshotLegend() : base("") { }
        public void Set(string title, string first, string second) { Text = title; before = first; after = second; AccessibleDescription = "위 막대 " + first + ", 아래 막대 " + second; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; var font = UiFonts.Get(13); int x = Width, box = S(12), h = S(26), room = Math.Max(S(40), (Width - UiType.Width(Text, Font) - S(80)) / 2);
            foreach (var item in new[] { Tuple.Create(after, Palette.Current.Line), Tuple.Create(before, Past) })
            { int w = Math.Min(room, UiType.Width(item.Item1, font) + S(2)); x -= w; UiType.One(g, item.Item1, font, new Rectangle(x, S(1), w, h), Palette.Muted); x -= box + S(8); UiDrawing.Round(g, new RectangleF(x, (h - box) / 2 + S(1), box, box), S(3), item.Item2); x -= S(14); }
        }
    }

    // 저장한 시점 하나. 라디오 단추라서 방향키로도 고른다.
    class SnapshotCard : RadioButton, IFlow
    {
        readonly SavedSnapshot snap; bool hover;
        public SnapshotCard(SavedSnapshot snap)
        {
            this.snap = snap; Text = snap.Name; AutoSize = false; SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); Cursor = Cursors.Hand; Margin = new Padding(0, 0, 0, S(8));
            AccessibleName = snap.Name + ", " + SnapshotView.When(snap.Time) + ", 할당 " + Size;
        }
        static int S(int v) { return UiScale.Pixels(v); }
        new string Size { get { return snap.CommitTotal == 0 ? "읽지 못함" : Fmt.GB(snap.CommitTotal); } }
        public int HeightFor(int width) { return S(70); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Parent == null ? Palette.Surface : Parent.BackColor); g.SmoothingMode = SmoothingMode.AntiAlias; float line = UiScale.Factor * (Checked ? 2 : 1);
            UiDrawing.Round(g, new RectangleF(line / 2, line / 2, Width - line - 1, Height - line - 1), S(8), hover ? Palette.Hover : Palette.Surface, Checked ? Palette.Text : Palette.Border, line);
            var bold = UiFonts.Get(14, true); int w = UiType.Width(Size, bold) + S(2), x = S(16), room = Width - x * 2 - w - S(12);
            UiType.One(g, Text, UiFonts.Get(15, true), new Rectangle(x, S(13), room, S(23)), Palette.Text); UiType.One(g, SnapshotView.When(snap.Time), UiFonts.Get(13), new Rectangle(x, S(36), room, S(20)), Palette.Muted); UiType.One(g, Size, bold, new Rectangle(Width - x - w, 0, w, Height), Palette.Text);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -S(4), -S(4)));
        }
    }
}
