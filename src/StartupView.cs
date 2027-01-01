using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MemDoctor
{
    // 시작 프로그램 화면: 켜고 끄는 표. 지금 쓰는 메모리는 실행 중인 프로그램 목록과 맞춰 적는다.
    class StartupView : UiFill
    {
        static readonly string[] Prefixes = { "", "레지스트리", "시작프로그램 폴더", "작업 스케줄러" };
        // 명령을 대신 실행해 주는 프로그램이라 이름만으로는 어느 항목이 켜 둔 것인지 알 수 없다.
        static readonly HashSet<string> hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "rundll32.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "wscript.exe", "cscript.exe", "mshta.exe", "conhost.exe", "svchost.exe", "msiexec.exe", "schtasks.exe" };
        readonly StartupManager manager = new StartupManager();
        readonly UiTable<StartupItem> table; readonly UiChips chips; readonly ComboBox source; readonly UiText status; readonly ContextMenuStrip menu = new ContextMenuStrip();
        List<StartupItem> all = new List<StartupItem>(); Dictionary<string, long> byPath = new Dictionary<string, long>(), byName = new Dictionary<string, long>(); bool loaded, busy; string failure;
        public event Action Changed;
        public bool IsBusy { get { return busy; } }
        public int? Count { get { return loaded ? (int?)all.Count : null; } }
        public string Title { get { return loaded ? "컴퓨터를 켜면 " + all.Count(i => i.Enabled) + "개가 함께 실행됩니다" : failure ?? "시작 프로그램을 읽는 중입니다"; } }
        const string Note = "“파일 없음”은 지워진 프로그램이 남긴 흔적입니다. 꺼도 문제가 없습니다.";

        public StartupView() : this(new UiChips("모두", "파일 없음"), new UiComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = UiScale.Pixels(190), Margin = new Padding(0, UiScale.Pixels(6), 0, 0), AccessibleName = "등록된 곳" }, CreateTable(), UiText.Muted(Note, 13)) { }
        StartupView(UiChips chips, ComboBox source, UiTable<StartupItem> table, UiText status) : base(new UiActions(chips, source), table, status, 14)
        {
            this.chips = chips; this.source = source; this.table = table; this.status = status;
            source.Items.AddRange(new object[] { "모든 등록 위치", "레지스트리", "시작프로그램 폴더", "작업 스케줄러" }); source.SelectedIndex = 0; source.SelectedIndexChanged += (s, e) => ShowRows(); chips.Changed += i => ShowRows();
            table.Specs[0].Paint = (g, r, i) => { g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; UiToggle.Draw(g, new Rectangle(r.X, r.Y + (r.Height - UiScale.Pixels(24)) / 2, UiScale.Pixels(40), UiScale.Pixels(24)), i.Enabled, !busy && Allowed(i)); };
            table.Specs[3].Text = MemoryText; table.Specs[3].Bold = i => i.FileMissing || Memory(i) > 0; table.Specs[3].Ink = i => i.FileMissing ? (Color?)Palette.Current.WarnText : Memory(i) > 0 ? null : (Color?)Palette.Muted;
            table.Tip = Tip; table.CellClicked += (i, column) => { if (column == 0) Toggle(i); }; table.SpacePressed += () => Toggle(table.Selected);
            AddMenu("파일 위치 열기", i => { if (!string.IsNullOrEmpty(i.ExePath)) Process.Start("explorer.exe", "/select,\"" + i.ExePath + "\""); });
            AddMenu("레지스트리 위치 복사", i => Clipboard.SetText(i.Location));
            AddMenu("인터넷에서 검색", i => Process.Start(new ProcessStartInfo("https://www.google.com/search?q=" + Uri.EscapeDataString(i.Name)) { UseShellExecute = true }));
            AddMenu("작업 스케줄러 열기", i => Process.Start(new ProcessStartInfo("mmc.exe", "taskschd.msc") { UseShellExecute = true }));
            table.ContextMenuStrip = menu; table.MouseDown += (s, e) => { if (e.Button != MouseButtons.Right) return; var item = table.GetItemAt(e.X, e.Y); if (item != null) { table.SelectedItems.Clear(); item.Selected = true; } };
            menu.Opening += (s, e) => { var i = table.Selected; e.Cancel = i == null; if (i == null) return; bool task = i.Id.StartsWith("task|", StringComparison.Ordinal); menu.Items[1].Text = task ? "작업 경로 복사" : i.Source.StartsWith(Prefixes[2], StringComparison.Ordinal) ? "파일 경로 복사" : "레지스트리 위치 복사"; menu.Items[3].Visible = task; UiTheme.StyleMenu(menu); };
        }
        static UiTable<StartupItem> CreateTable()
        {
            return new UiTable<StartupItem>(i => i.Id, 45,
                new UiColumn<StartupItem> { Title = "자동 실행", Width = 100, Text = i => i.Enabled ? "켜짐" : "꺼짐" },
                new UiColumn<StartupItem> { Title = "프로그램", Width = 260, Grow = 3, Text = i => i.Name, Sub = i => i.Publisher.Length > 0 ? i.Publisher : "제조사 모름", Bold = i => true },
                new UiColumn<StartupItem> { Title = "등록된 곳", Width = 170, Grow = 1, Text = Place },
                new UiColumn<StartupItem> { Title = "지금 쓰는 메모리", Width = 130, Right = true }) { AccessibleName = "시작 프로그램", Empty = "해당하는 항목이 없습니다" };
        }
        static string Place(StartupItem i)
        {
            if (i.Id.StartsWith("task|", StringComparison.Ordinal)) return i.Source.Contains("부팅") ? "작업 스케줄러, 부팅" : "작업 스케줄러";
            string who = i.Source.Contains("모든 사용자") ? "모든 사용자" : "현재 사용자"; return i.Source.StartsWith(Prefixes[2], StringComparison.Ordinal) ? "시작프로그램 폴더" + (i.NeedsAdmin ? ", 모든 사용자" : "") : who + (i.Source.Contains("32비트") ? ", 32비트" : "");
        }
        static bool Allowed(StartupItem i) { return !i.NeedsAdmin || AppElevation.IsAdmin; }
        string Tip(StartupItem i, int column) { return column == 0 && !Allowed(i) ? "모든 사용자에게 적용되는 항목이라 관리자 권한이 필요합니다" : column == 0 ? (i.Enabled ? "누르면 다음 로그인부터 실행되지 않습니다" : "누르면 다음 로그인부터 실행됩니다") : i.Name + "\n" + i.Command + "\n" + i.Source + "\n" + i.Location + (i.DisabledAt.HasValue ? "\n" + i.DisabledAt.Value.ToString("yyyy-MM-dd HH:mm") + "에 껐습니다" : ""); }

        // 경로가 같은 프로그램을 먼저 찾고, 없으면 명령에 적힌 실행 파일 이름으로 찾는다. 0은 꺼져 있음, 음수는 알 수 없음.
        long Memory(StartupItem i)
        {
            long value; if (!string.IsNullOrEmpty(i.ExePath) && byPath.TryGetValue(i.ExePath, out value) && !hosts.Contains(Path.GetFileName(i.ExePath))) return value;
            var names = System.Text.RegularExpressions.Regex.Matches(i.Command, @"[^\\/""\s=]+\.exe", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Cast<System.Text.RegularExpressions.Match>().Select(m => m.Value).Where(n => !hosts.Contains(n)).ToList();
            return names.Count == 0 ? -1 : names.Select(n => byName.TryGetValue(n, out value) ? value : 0).Max();
        }
        string MemoryText(StartupItem i) { if (i.FileMissing) return "파일 없음"; long value = Memory(i); return byName.Count == 0 || value < 0 ? "-" : value == 0 ? "꺼져 있음" : Fmt.Size(value); }
        public void Apply(List<Row> groups)
        {
            byPath = groups.Where(r => !string.IsNullOrEmpty(r.IconPath)).GroupBy(r => r.IconPath, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Sum(r => r.Commit), StringComparer.OrdinalIgnoreCase);
            byName = groups.GroupBy(r => r.Exe, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Sum(r => r.Commit), StringComparer.OrdinalIgnoreCase); if (loaded) ShowRows();
        }
        void ShowRows()
        {
            string prefix = Prefixes[Math.Max(0, source.SelectedIndex)]; var rows = all.Where(i => i.Source.StartsWith(prefix, StringComparison.Ordinal)).ToList(); chips.SetTexts("모두 " + rows.Count, "파일 없음 " + rows.Count(i => i.FileMissing));
            table.SetRows(chips.SelectedIndex == 1 ? rows.Where(i => i.FileMissing) : rows);
        }

        void AddMenu(string title, Action<StartupItem> action) { menu.Items.Add(title, null, (s, e) => { if (table.Selected == null) return; try { action(table.Selected); } catch (Exception ex) { status.Text = ex.Message; } }); }
        public void EnsureLoaded() { if (!loaded && !busy) RefreshItems(); }
        void SetBusy(bool value) { busy = value; table.Invalidate(); if (Changed != null) Changed(); }
        public async void RefreshItems()
        {
            if (busy) return; failure = null; table.Empty = "시작 프로그램을 읽는 중입니다"; SetBusy(true);
            try
            {
                var entries = await Task.Run(() => manager.List()); if (IsDisposed || Disposing) return;
                all = entries.OrderByDescending(i => i.Enabled).ThenByDescending(i => Memory(i)).ToList(); loaded = true; table.Empty = "해당하는 항목이 없습니다"; status.Text = AppElevation.IsAdmin ? Note : Note + " 흐린 스위치는 관리자 권한이 있어야 바꿀 수 있습니다."; ShowRows();
            }
            catch (Exception ex) { if (!IsDisposed) { failure = "시작 프로그램을 읽지 못했습니다"; table.Empty = failure; status.Text = "조회 실패: " + ex.Message; } }
            finally { if (!IsDisposed) SetBusy(false); }
        }
        async void Toggle(StartupItem item)
        {
            if (item == null || busy) return; if (!Allowed(item)) { status.Text = item.Name + ": 관리자 권한이 필요합니다. 위의 단추로 다시 실행한 뒤 바꾸세요."; return; }
            bool before = item.Enabled, next = !before; item.Enabled = next; SetBusy(true);
            try
            {
                var result = await Task.Run(() => { string error; bool ok = manager.SetEnabled(item.Id, next, out error); return Tuple.Create(ok, error); });
                if (IsDisposed || Disposing) return;
                if (!result.Item1) { item.Enabled = before; status.Text = "변경 실패: " + result.Item2; }
                else status.Text = item.Name + ": " + (next ? "다음 로그인부터 실행됩니다." : "다음 로그인부터 실행되지 않습니다.");
            }
            catch (Exception ex) { item.Enabled = before; if (!IsDisposed) status.Text = "변경 실패: " + ex.Message; }
            finally { if (!IsDisposed) SetBusy(false); else busy = false; }
        }
        protected override void Dispose(bool disposing) { base.Dispose(disposing); if (disposing) menu.Dispose(); }
    }
}
