using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MemDoctor
{
    // 저장 공간 정리 화면. 드라이브 화면의 "안전하게 비우기"도 여기의 대상과 선택을 함께 쓴다.
    class StorageCleanupView : StorageWorkView
    {
        readonly UiText status = UiText.Muted("이 화면을 처음 열면 비울 수 있는 용량을 계산합니다.", 13), summary = new UiText("", 18, true); readonly UiButton recalculate;
        readonly TextBox record = new TextBox { ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical, WordWrap = true, AccessibleName = "정리 기록" };
        readonly HashSet<string> selected = new HashSet<string>(StringComparer.Ordinal); List<CleanupTarget> targets = new List<CleanupTarget>(); bool loaded, busy, failed; string outcome = "";
        internal bool IsBusy { get { return busy; } }
        internal bool Loaded { get { return loaded; } }
        internal bool Failed { get { return failed && !loaded; } }
        internal long AvailableBytes { get { return targets.Where(t => t.Available).Sum(t => t.Bytes); } }
        internal IEnumerable<CleanupTarget> Targets { get { return targets; } }
        internal event Action Changed;
        List<CleanupTarget> Picked { get { return targets.Where(t => t.Available && selected.Contains(t.Id)).ToList(); } }
        public StorageCleanupView()
        {
            recalculate = Button("다시 계산", RefreshEstimate); var card = UiStack.Card(summary, Gap(NewCleanButton(), 14), Gap(UiText.Muted("사용 중인 파일은 건너뜁니다. 그래서 실제로 비워지는 양은 조금 적을 수 있습니다.", 13), 12), Gap(recalculate, 14));
            Controls.Add(new UiColumns(new UiStack(new UiHead("비울 항목", "직접 고른 것만 지웁니다"), new CleanupList(this, true), Gap(status, 12)), new UiStack(card, Gap(new UiDisclosure("정리 기록", record), 20)), 0.64f, 760, 40)); Announce();
        }
        internal bool IsPicked(string id) { return selected.Contains(id); }
        internal void Pick(string id, bool on) { if (!busy && (on ? selected.Add(id) : selected.Remove(id))) Announce(); }
        // 두 화면에 하나씩 놓는 실행 단추. 고른 것이 없으면 꺼 둔다.
        internal UiButton NewCleanButton()
        {
            var b = new UiButton { Primary = true, Font = UiFonts.Get(15, true), Height = S(44) }; b.Click += (s, e) => CleanSelected();
            Action sync = () => { var picked = Picked; b.Enabled = !busy && picked.Count > 0; b.Text = busy ? "잠시 기다려 주세요" : picked.Count == 0 ? "비울 항목을 고르세요" : Fmt.Size(picked.Sum(t => t.Bytes)) + " 비우기"; }; Changed += sync; sync(); return b;
        }
        // 드라이브 화면에서도 결과와 실패를 알 수 있게 같은 안내와 다시 계산 단추를 둔다.
        internal UiStack NewStatus()
        {
            var note = UiText.Muted("", 13); var retry = Button("다시 계산", RefreshEstimate); retry.Margin = new Padding(0, S(8), 0, 0); var box = new UiStack(note, retry);
            Action sync = () => { note.Text = status.Text; retry.Visible = failed && !busy; UiFlow.Reflow(box); }; Changed += sync; sync(); return box;
        }
        // 대상·선택·진행 상태가 바뀐 것을 두 화면에 알린다.
        void Announce()
        {
            recalculate.Enabled = !busy; var picked = Picked; summary.Text = picked.Count == 0 ? "고른 항목이 없습니다" : picked.Count + "개, " + Fmt.Size(picked.Sum(t => t.Bytes)); var page = Parent as UiPage;
            if (page != null) { page.Header.Title = !loaded ? "저장 공간 정리" : AvailableBytes > 0 ? Fmt.Size(AvailableBytes) + "를 비울 수 있습니다" : "지금은 비울 것이 없습니다"; page.Header.Subtitle = "캐시와 임시 파일은 지워도 프로그램이 필요할 때 다시 만듭니다."; }
            if (Changed != null) Changed();
        }
        internal void EnsureLoaded() { if (!loaded && !busy && !Closed) RefreshEstimate(); }
        internal void RefreshEstimate()
        {
            if (Closed || busy) return; var ready = Handle; // 정리 화면을 아직 열지 않았어도 결과를 받을 수 있게 창 핸들을 먼저 만든다
            busy = true; failed = false; status.Text = "비울 수 있는 용량을 계산하는 중…"; Announce();
            Task.Run(() => StorageCleaner.Estimate(Token)).ContinueWith(task =>
            {
                var error = task.Exception; Post(() =>
                {
                    busy = false;
                    if (task.Status != TaskStatus.RanToCompletion) { failed = true; status.Text = outcome + "용량을 계산하지 못했습니다: " + Failure(task); Announce(); return; }
                    ApplyTargets(task.Result);
                });
            });
        }
        internal void ApplyTargets(List<CleanupTarget> values)
        {
            loaded = true; targets = values; selected.IntersectWith(targets.Where(x => x.Available).Select(x => x.Id)); status.Text = outcome + "크기는 " + DateTime.Now.ToString("HH:mm") + "에 계산한 추정값입니다."; Announce();
        }
        void CleanSelected()
        {
            if (Closed || busy || selected.Count == 0) return;
            var chosen = Picked; if (chosen.Count == 0) return;
            bool recycle = chosen.Any(t => t.Id == "recycle-bin");
            string message = string.Join("\n", chosen.Select(t => "• " + t.Name.Replace("·", ", ") + ", " + Fmt.Size(t.Bytes))) + "\n\n고른 항목을 비울까요?" + (recycle ? "\n휴지통을 비우면 되돌릴 수 없습니다." : "");
            if (MessageBox.Show(FindForm(), message, recycle ? "휴지통 비우기 (되돌릴 수 없음)" : "저장 공간 비우기", MessageBoxButtons.YesNo, recycle ? MessageBoxIcon.Warning : MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            busy = true; status.Text = "고른 항목을 비우는 중…"; Announce(); var ids = chosen.Select(t => t.Id).ToArray();
            Task.Run(() => StorageCleaner.Clean(ids, Token)).ContinueWith(task =>
            {
                var error = task.Exception; Post(() =>
                {
                    busy = false; var results = task.Status == TaskStatus.RanToCompletion ? task.Result : null;
                    string locked = results == null ? "" : FileLocks.Names(results.SelectMany(r => r.LockedBy));
                    outcome = "마지막 결과: " + (results != null ? string.Join("\n", results.Select(r => r.Message)) : "실패했습니다. " + Failure(task)) + "\n"
                        + (locked.Length > 0 ? locked + "에서 쓰고 있는 파일은 남겨 두었습니다. 닫고 다시 비우면 지울 수 있습니다.\n" : "");
                    if (results != null)
                    {
                        foreach (var item in results)
                        {
                            string names = FileLocks.Names(item.LockedBy);
                            record.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + item.Message + (names.Length > 0 ? " (쓰고 있는 프로그램: " + names + ")" : "") + Environment.NewLine);
                        }
                        selected.Clear();
                    }
                    else record.AppendText("[실패] " + Failure(task) + Environment.NewLine);
                    RefreshEstimate();
                });
            });
        }
    }

    // 정리 대상 목록. full이면 설명과 파일 수까지, 아니면 한 줄 안내만 적는다.
    class CleanupList : UiStack
    {
        readonly StorageCleanupView model; readonly bool full; readonly Dictionary<string, CleanupRow> rows = new Dictionary<string, CleanupRow>(); readonly UiText waiting = UiText.Muted("비울 수 있는 용량을 계산하고 있습니다…"); bool syncing;
        public CleanupList(StorageCleanupView model, bool full) { this.model = model; this.full = full; waiting.Margin = new Padding(0, UiScale.Pixels(8), 0, UiScale.Pixels(8)); Controls.Add(waiting); model.Changed += Sync; }
        void Sync()
        {
            syncing = true; bool changed = false;
            foreach (var t in model.Targets)
            {
                CleanupRow row; if (!rows.TryGetValue(t.Id, out row)) { string id = t.Id; row = new CleanupRow(full); row.CheckedChanged += (s, e) => { if (!syncing) model.Pick(id, ((CheckBox)s).Checked); }; rows.Add(id, row); Controls.Add(row); changed = true; }
                row.Set(t, model.IsPicked(t.Id), model.IsBusy);
            }
            syncing = false; bool wait = rows.Count == 0 && !model.Failed; if (waiting.Visible != wait) { waiting.Visible = wait; changed = true; } if (changed) UiFlow.Reflow(this);
        }
    }

    class CleanupRow : UiCheckBox, IFlow
    {
        // 드라이브 화면에 짧게 붙일 안내. 전체 설명은 정리 화면에 있다.
        static readonly Dictionary<string, string> Short = new Dictionary<string, string>
        {
            { "temp", "24시간이 지난 파일만" }, { "windows-temp", "24시간이 지난 파일만" }, { "windows-update", "설치에 쓰고 남은 파일" }, { "error-reports", "문제를 분석할 때만 필요합니다" },
            { "browser-cache", "로그인과 방문 기록은 남습니다" }, { "app-cache", "로그인과 설정은 남습니다" }, { "shader-cache", "게임을 다시 켤 때 만들어집니다" }, { "recycle-bin", "비우면 되돌릴 수 없습니다" }
        };
        readonly bool full; CleanupTarget target = new CleanupTarget(); string note = "";
        public CleanupRow(bool full) { this.full = full; AutoSize = false; Margin = Padding.Empty; Cursor = Cursors.Hand; SetStyle(ControlStyles.ResizeRedraw, true); }
        static int S(int v) { return UiScale.Pixels(v); }
        public void Set(CleanupTarget t, bool picked, bool busy)
        {
            string text; if (full) text = t.Description + (t.Note.Length > 0 ? "\n" + t.Note : ""); else if (t.Note.Length > 0) text = t.Note; else if (!Short.TryGetValue(t.Id, out text)) text = t.Description;
            bool reflow = text != note; target = t; note = text; Text = t.Name.Replace("·", ", "); Enabled = t.Available && !busy; Checked = picked && t.Available; AccessibleName = Text + ", " + Amount + ". " + note.Replace('\n', ' '); if (reflow) UiFlow.Reflow(this); Invalidate();
        }
        string Amount { get { return target.Bytes > 0 || target.Available ? Fmt.Size(target.Bytes) : "-"; } }
        int NoteWidth(int width) { return Math.Max(1, width - S(30) - (full ? S(110) : 0)); }
        public int HeightFor(int width) { return S(12 + 22 + 2 + 12) + UiType.Height(note, UiFonts.Get(13), NoteWidth(width), 1.5f); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var c = Palette.Current; g.Clear(Parent == null ? c.Surface : Parent.BackColor); using (var p = new Pen(c.RowLine, UiScale.Factor)) g.DrawLine(p, 0, 0, Width, 0); var bold = UiFonts.Get(14, true); var small = UiFonts.Get(13); Color ink = target.Available ? c.Text : c.Muted; int sw = UiType.Width(Amount, bold) + S(2);
            UiChecks.Draw(g, new Rectangle(0, S(14), S(18), S(18)), Checked, Enabled, false); UiType.One(g, Text, bold, new Rectangle(S(30), S(12), Width - S(42) - sw, S(22)), ink); UiType.One(g, Amount, bold, new Rectangle(Width - sw, S(12), sw, S(22)), ink, TextFormatFlags.Right);
            UiType.Draw(g, note, small, new Rectangle(S(30), S(36), NoteWidth(Width), Height), c.Muted, 1.5f); if (full && target.Files > 0) UiType.One(g, target.Files.ToString("N0") + "개", small, new Rectangle(Width - S(100), S(36), S(100), S(20)), c.Muted, TextFormatFlags.Right);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, new Rectangle(0, S(4), Width, Height - S(8)));
        }
    }
}
