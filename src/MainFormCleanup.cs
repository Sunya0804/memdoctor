using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MemDoctor
{
    // 메모리 정리 화면: 할 일을 고르고, 확인 창을 거쳐 실행하고, 결과를 기록에 남긴다.
    partial class MainForm
    {
        const string RunText = "선택한 정리 실행";
        CleanupOption optPagefile, optTemp, optFileCache, optTrim, optModified, optStandby; UiButton btnRun; UiFacts cleanupFacts; UiHead logHead; RichTextBox log;

        Control BuildCleanupTab()
        {
            optPagefile = new CleanupOption("페이지 파일을 Windows 자동 관리로 바꾸기", "다시 시작 필요", "현재 설정을 확인하는 중입니다.");
            optTemp = new CleanupOption("임시 파일 정리", "디스크 공간", TempEstimateDescription(null));
            optFileCache = new CleanupOption("시스템 파일 캐시 비우기", "RAM, 잠깐", "Windows가 파일을 읽으며 쌓아 둔 캐시를 비웁니다. 할당은 줄지 않고 효과는 잠깐입니다.");
            optTrim = new CleanupOption("모든 프로세스의 작업 집합 비우기", "RAM, 잠깐", "각 프로그램이 RAM에 올려 둔 내용을 일단 내보내 RAM을 확보합니다. 할당은 줄지 않고, 프로그램이 다시 쓰는 순간 되돌아오면서 잠깐 느려질 수 있습니다.");
            optModified = new CleanupOption("수정된 페이지를 디스크에 기록", "디스크 기록", "디스크 기록을 기다리는 내용을 지금 기록해서 대기 목록으로 옮깁니다.");
            optStandby = new CleanupOption("대기 목록 비우기", "비교용", "대기 목록은 이미 '사용 가능'으로 세는 캐시라 실제 여유는 거의 늘지 않고, 파일을 다시 읽느라 오히려 느려질 수 있습니다. 측정하거나 비교할 때만 쓰세요.");
            btnRun = UiActions.Button(RunText, RunCleanup, true); btnRun.AutoSize = false; btnRun.Height = S(44); btnRun.Font = UiFonts.Get(15, true); btnRun.Margin = new Padding(0, S(18), 0, S(14));
            cleanupFacts = new UiFacts(); var card = UiStack.Card(new UiHead("지금 남은 양"), cleanupFacts, btnRun, UiText.Muted("'메모리 부족' 경고를 실제로 줄이는 것은 프로그램 종료와 페이지 파일 늘리기입니다. 나머지는 RAM이나 디스크만 비웁니다.", 13));
            var close = UiActions.Button("종료할 프로그램 고르기", () => Navigate(NavSections.Processes)); close.Margin = new Padding(0, S(12), 0, 0);
            logHead = new UiHead("") { Visible = false, Margin = new Padding(0, S(28), 0, 0) };
            log = new RichTextBox { ReadOnly = true, Visible = false, Height = S(190), BackColor = Palette.Surface, BorderStyle = BorderStyle.None, Font = UiFonts.Get(13), AccessibleName = "실행 기록" };
            return new UiColumns(new UiStack(new UiHead("할 일"), optPagefile, optTemp, optFileCache, optTrim, optModified, optStandby), new UiStack(card, close, logHead, log));
        }
        void UpdateCleanup()
        {
            cleanupFacts.Set("RAM", Fmt.GB(snap.PhysAvail), "할당 한도까지", Fmt.GB(Math.Max(0, snap.CommitLimit - snap.CommitTotal)), "페이지 파일", pagefile == null ? "확인하는 중" : pagefile.Error != null ? "읽지 못함" : (pagefile.Auto ? "자동 관리, " : "고정, ") + Fmt.Size(pagefile.AllocatedMB * 1048576));
        }

        void Log(string text, Color? color = null)
        {
            if (closing || IsDisposed) return;
            if (InvokeRequired) { UI(() => Log(text, color)); return; }
            if (logHead.Text.Length == 0) { logHead.Text = "실행 기록"; logHead.Visible = log.Visible = true; UiFlow.Reflow(log); }
            log.SelectionStart = log.TextLength;
            log.SelectionColor = color ?? Palette.Text;
            log.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + text + "\n");
            log.ScrollToCaret();
        }

        async void RunCleanup()
        {
            if (closing || !btnRun.Enabled) return;
            bool pf = optPagefile.Checked && optPagefile.Enabled, temp = optTemp.Checked, cache = optFileCache.Checked,
                trim = optTrim.Checked, modified = optModified.Checked, standby = optStandby.Checked;
            if (!(pf || temp || cache || trim || modified || standby)) { Log("선택된 항목이 없습니다.", Palette.Muted); return; }
            if (!isAdmin) { Log("관리자 권한이 없어 대부분의 정리가 실패할 수 있습니다.", Palette.Current.WarnText); }
            if (pf && MessageBox.Show(this, "페이지 파일을 Windows 자동 관리로 바꿉니다.\n다시 시작한 뒤 적용되며, C: 드라이브 공간을 더 사용할 수 있습니다.\n계속할까요?",
                    "페이지 파일 설정", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) pf = false;

            btnRun.Enabled = false; btnRun.Text = "정리하는 중…";
            try
            {
                var measurements = await Task.Run(() =>
                {
                    var before = TakeSnapshot(false);
                    Action<string> report = m => Log(m, m.StartsWith("[실패]") ? Palette.Current.BadText : (Color?)null);
                    if (pf) report(Cleaner.SetAutoPagefile());
                    if (temp)
                    {
                        var r = Cleaner.CleanTemp(false);
                        string locked = FileLocks.Names(r.LockedBy);
                        report("[완료] 임시 파일 " + r.Files + "개, " + Fmt.Size(r.Bytes) + " 삭제" + (r.Failed > 0 ? " (사용 중이라 건너뜀 " + r.Failed + "개" + (locked.Length > 0 ? ": " + locked : "") + ")" : ""));
                    }
                    if (cache) report(Cleaner.FlushFileCache());
                    if (trim) report(Cleaner.MemoryCommand(2, "모든 프로세스 작업 집합 비우기"));
                    if (modified) report(Cleaner.MemoryCommand(3, "수정된 페이지 디스크에 기록"));
                    if (standby) report(Cleaner.MemoryCommand(4, "대기 목록 비우기"));
                    return new[] { before, TakeSnapshot(false) };
                });
                if (closing || IsDisposed) return;
                var before = measurements[0];
                var after = measurements[1];
                Log("결과: 사용 가능 메모리 " + Fmt.GB(before.PhysAvail) + " → " + Fmt.GB(after.PhysAvail) + " (" + Fmt.Signed(after.PhysAvail - before.PhysAvail) + "), 할당 " +
                    Fmt.GB(before.CommitTotal) + " → " + Fmt.GB(after.CommitTotal) + " (" + Fmt.Signed(after.CommitTotal - before.CommitTotal) + ")", Palette.Ok);
                foreach (var cb in new[] { optPagefile, optTemp, optFileCache, optTrim, optModified, optStandby }) cb.Checked = false;
                await RefreshAfterAction();
                if (closing || IsDisposed) return;
                RefreshPagefileAsync();
                RefreshTempEstimateAsync();
            }
            catch (Exception ex)
            {
                if (!closing && !IsDisposed) Log("[실패] " + ex.GetBaseException().Message, Palette.Current.BadText);
            }
            finally
            {
                if (!closing && !IsDisposed) { btnRun.Text = RunText; btnRun.Enabled = true; }
            }
        }
    }

    // 정리할 일 하나. 줄 전체가 체크 상자다.
    class CleanupOption : UiCheckBox, IFlow
    {
        string note; readonly string badge; bool hover;
        public CleanupOption(string title, string badge, string note) { Text = title; this.badge = badge; this.note = note; AutoSize = false; Font = UiFonts.Get(15, true); Margin = Padding.Empty; Cursor = Cursors.Hand; AccessibleDescription = note; SetStyle(ControlStyles.ResizeRedraw, true); }
        public string Note { set { if (note == value) return; note = value; AccessibleDescription = value; UiFlow.Reflow(this); Invalidate(); } }
        static int S(int v) { return UiScale.Pixels(v); }
        static int TextWidth(int width) { return Math.Max(1, width - S(54)); }
        public int HeightFor(int width) { return S(14 + 24 + 14) + UiType.Height(note, UiFonts.Get(13), TextWidth(width)); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(hover && Enabled ? Palette.Hover : Parent == null ? Palette.Surface : Parent.BackColor); g.SmoothingMode = SmoothingMode.AntiAlias; var small = UiFonts.Get(13); int x = S(42), w = UiType.Width(badge, small) + S(2);
            using (var p = new Pen(Palette.Current.RowLine, UiScale.Factor)) g.DrawLine(p, 0, 0, Width, 0); UiChecks.Draw(g, new Rectangle(S(12), S(17), S(18), S(18)), Checked, Enabled, false);
            UiType.One(g, Text, Font, new Rectangle(x, S(14), Width - x - w - S(24), S(24)), Enabled ? Palette.Text : Palette.Muted); UiType.One(g, badge, small, new Rectangle(Width - w - S(12), S(14), w, S(24)), Palette.Muted, TextFormatFlags.Right);
            UiType.Draw(g, note, small, new Rectangle(x, S(38), TextWidth(Width), Height - S(38)), Palette.Muted); if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -S(3), -S(3)));
        }
    }
}
