using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MemDoctor
{
    // 실행 중 화면: 프로그램별 묶음 표, 펼친 프로세스, 고른 프로그램 종료
    partial class MainForm
    {
        // 열 순서와 설정에 저장하는 정렬 번호. 번호는 예전 화면과 같게 두어 저장된 설정을 그대로 쓴다.
        static readonly int[] ProcSortIds = { -1, 0, 2, 3, 9, 6, 7, 8, 4, 5, 10, 1, 11 };
        const int FilterAll = 0, FilterGrowing = 1, FilterHandles = 2, FilterKillable = 3;
        UiTable<Row> procList; UiChips processFilters; UiCheckBox chkIndividual; TextBox txtFilter; RowSorter procSorter; UiBottomBar procBar;
        UiButton btnKill, btnSavePreset, btnTrend, btnFolder, btnKillOne;
        readonly HashSet<string> checkedKeys = new HashSet<string>(), expandedKeys = new HashSet<string>(), leakingApps = new HashSet<string>(), leakingHandles = new HashSet<string>();
        readonly Dictionary<string, double> appGrowth = new Dictionary<string, double>(), handleGrowth = new Dictionary<string, double>(), appRates = new Dictionary<string, double>(), handleRates = new Dictionary<string, double>();
        Dictionary<string, Row> lastRows = new Dictionary<string, Row>();
        Dictionary<int, string> cmdlines = new Dictionary<int, string>();
        DateTime lastCmdQuery = DateTime.MinValue;
        bool cmdQueryRunning, killing;
        long procMaxCommit;

        Control BuildProcessTab()
        {
            Func<Row, int, Color?> warn = (r, id) => ProcessResourceSeverity(r, id) > 0 ? (Color?)Palette.Current.WarnText : r.Protected ? (Color?)Palette.Muted : null; Func<Row, Color?> plain = r => r.Protected ? (Color?)Palette.Muted : null;
            procList = new UiTable<Row>(r => r.Key, 43,
                new UiColumn<Row> { Title = "", Width = 40, Text = r => checkedKeys.Contains(r.Key) ? "선택함" : "선택 안 함", Paint = DrawProcessCheck },
                new UiColumn<Row> { Title = "프로그램", Width = 170, Grow = 1, Text = r => ParentOf(r) == null ? r.Display : "      " + r.Exe, Sub = r => ParentOf(r) != null ? r.Info : string.Equals(r.Exe, r.Display, StringComparison.OrdinalIgnoreCase) ? "" : r.Exe, Bold = r => ParentOf(r) == null, Ink = plain },
                new UiColumn<Row> { Title = "프로세스", Width = 80, Right = true, From = 600, Text = r => (r.Pid != 0 ? r.Pid : r.Count).ToString(), Ink = plain },
                new UiColumn<Row> { Title = "할당 메모리", Width = 190, Text = r => Fmt.Size(r.Commit), Bold = r => ParentOf(r) == null, Bar = r => procMaxCommit > 0 ? (double)r.Commit / procMaxCommit : 0, Ink = plain },
                new UiColumn<Row> { Title = "시간당 변화", Width = 100, Right = true, Text = r => RateText(r, false), Bold = r => Leaking(r, false), Ink = r => Leaking(r, false) ? (Color?)Palette.Current.WarnText : plain(r) },
                new UiColumn<Row> { Title = "핸들", Width = 84, Right = true, Text = r => r.Handles.ToString("N0"), Bold = r => ProcessResourceSeverity(r, 6) > 0, Ink = r => warn(r, 6) },
                new UiColumn<Row> { Title = "GDI", Width = 78, Right = true, From = 760, Text = r => GuiText(r, true), Bold = r => ProcessResourceSeverity(r, 7) > 0, Ink = r => warn(r, 7) },
                new UiColumn<Row> { Title = "USER", Width = 78, Right = true, On = false, Text = r => GuiText(r, false), Bold = r => ProcessResourceSeverity(r, 8) > 0, Ink = r => warn(r, 8) },
                new UiColumn<Row> { Title = "RAM", Width = 90, Right = true, On = false, Text = r => Fmt.Size(r.PrivWS), Ink = plain },
                new UiColumn<Row> { Title = "작업 집합", Width = 90, Right = true, On = false, Text = r => Fmt.Size(r.WS), Ink = plain },
                new UiColumn<Row> { Title = "시간당 핸들", Width = 106, Right = true, On = false, Text = r => RateText(r, true), Bold = r => Leaking(r, true), Ink = r => Leaking(r, true) ? (Color?)Palette.Current.WarnText : plain(r) },
                new UiColumn<Row> { Title = "실행 파일", Width = 150, On = false, Text = r => r.Exe, Ink = plain },
                new UiColumn<Row> { Title = "경로", Width = 360, On = false, Text = r => r.Info, Ink = plain })
            { HeaderStyle = ColumnHeaderStyle.Clickable, Overflow = true, Empty = "찾는 프로그램이 없습니다", AccessibleName = "실행 중인 프로그램", Tip = ProcessTip };
            procSorter = new RowSorter(3, (tag, column) => ProcSortKey((Row)tag, ProcSortIds[column]), c => c >= 2 && c <= 10) { Parent = tag => ParentOf((Row)tag), IsMissing = (tag, column) => (column == 6 || column == 7) && GuiValue((Row)tag, column == 6) < 0 };
            procList.ListViewItemSorter = procSorter; procList.ColumnClick += (s, e) => { if (e.Column == 0) return; procSorter.Toggle(e.Column); procList.Sort(); procList.Invalidate(true); };
            procList.CellClicked += (r, column) => { if (column == 0) ToggleCheck(r); else ToggleExpand(r, !expandedKeys.Contains(r.Key)); }; procList.SpacePressed += () => ToggleCheck(procList.Selected);
            procList.KeyDown += (s, e) => { var r = procList.Selected; if (r == null || (e.KeyCode != Keys.Enter && e.KeyCode != Keys.Right && e.KeyCode != Keys.Left)) return; e.Handled = e.SuppressKeyPress = true; ToggleExpand(r, e.KeyCode == Keys.Right || (e.KeyCode == Keys.Enter && !expandedKeys.Contains(r.Key))); };
            procList.SelectedIndexChanged += (s, e) => UpdateProcessBar();

            var search = new UiSearchBox { Margin = new Padding(0, 0, S(8), S(4)), Width = S(280) }; txtFilter = search.Input; txtFilter.TextChanged += (s, e) => RenderSection();
            processFilters = new UiChips("모두", "늘어나는 중", "핸들 많음", "종료 가능"); processFilters.Changed += i => RenderSection();
            chkIndividual = new UiCheckBox { Text = "프로세스를 묶지 않고 보기" }; chkIndividual.CheckedChanged += (s, e) => { checkedKeys.Clear(); expandedKeys.Clear(); procList.Specs[2].Title = chkIndividual.Checked ? "PID" : "프로세스"; procList.Specs[12].Title = chkIndividual.Checked ? "부모, 명령줄" : "경로"; procList.Invalidate(true); RenderSection(); };
            UiButton view = null; view = UiActions.Button("보기 설정", () => ShowColumnMenu(view));
            var toolbar = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = Padding.Empty }; toolbar.Controls.AddRange(new Control[] { search, processFilters, view });

            btnSavePreset = UiActions.Button("게임 전 정리로 저장", SaveCheckedAsPreset); btnKill = UiActions.Button("선택한 프로그램 종료", async () => await KillRows(CheckedRows()), true); btnTrend = UiActions.Button("추세 보기", ShowProcessTrend); btnFolder = UiActions.Button("파일 위치", () => { var r = SelectedRow(); if (r != null) Explore(r.IconPath); }); btnKillOne = UiActions.Button("종료…", KillContextRow);
            procBar = new UiBottomBar(btnSavePreset, btnKill, btnTrend, btnFolder, btnKillOne); UpdateProcessBar();
            return new UiFill(toolbar, procList, procBar, 12);
        }
        Row SelectedRow() { return procList.Selected; }
        string GroupKey(Row row) { return row.Pid == 0 ? row.Key : "g:" + (string.IsNullOrEmpty(row.IconPath) ? row.Exe : row.IconPath).ToLowerInvariant(); }
        // 펼친 묶음에 속한 프로세스라면 그 묶음의 행
        Row ParentOf(Row row) { Row parent; return row.Pid != 0 && !chkIndividual.Checked && lastRows.TryGetValue(GroupKey(row), out parent) ? parent : null; }
        IComparable ProcSortKey(Row r, int id)
        {
            switch (id)
            {
                case 0: return r.Display;
                case 1: return r.Exe;
                case 2: return r.Pid != 0 ? r.Pid : r.Count;
                case 3: return r.Commit;
                case 4: return r.PrivWS;
                case 5: return r.WS;
                case 6: return r.Handles;
                case 7: return GuiValue(r, true);
                case 8: return GuiValue(r, false);
                case 9: return Rate(r, false) ?? double.MinValue;
                case 10: return Rate(r, true) ?? double.MinValue;
                default: return r.Info;
            }
        }

        void DrawProcessCheck(Graphics g, Rectangle r, Row row)
        {
            int size = S(18); var parent = ParentOf(row); bool on = checkedKeys.Contains(row.Key) || (parent != null && checkedKeys.Contains(parent.Key));
            UiChecks.Draw(g, new Rectangle(r.X, r.Y + (r.Height - size) / 2, size, size), on, !row.Protected && !(parent != null && checkedKeys.Contains(parent.Key)), false);
        }
        void ToggleCheck(Row row)
        {
            if (row == null || killing) return; if (row.Protected) { lblStatus.Text = row.Display + " 종료 불가: " + row.ProtectReason + "입니다."; return; }
            var parent = ParentOf(row); if (parent != null && checkedKeys.Contains(parent.Key)) { lblStatus.Text = "프로그램 전체를 골라 두었습니다. 프로세스를 따로 고르려면 먼저 " + parent.Display + " 선택을 푸세요."; return; }
            if (!checkedKeys.Remove(row.Key)) { checkedKeys.Add(row.Key); checkedKeys.RemoveWhere(k => { Row child; return lastRows.TryGetValue(k, out child) && ParentOf(child) == row; }); }
            procList.Invalidate(); UpdateProcessBar();
        }
        void ToggleExpand(Row row, bool open)
        {
            if (row.Pid != 0) { var parent = ParentOf(row); if (!open && parent != null) { procList.Select(parent.Key); ToggleExpand(parent, false); } return; }
            if (row.Count < 2 || open == expandedKeys.Contains(row.Key)) return; if (open) expandedKeys.Add(row.Key); else
            {
                expandedKeys.Remove(row.Key); int dropped = checkedKeys.Count(k => { Row child; return lastRows.TryGetValue(k, out child) && ParentOf(child) == row; });
                if (dropped > 0) lblStatus.Text = row.Display + ": 접으면서 골라 둔 프로세스 " + dropped + "개의 선택을 풀었습니다.";
            }
            UpdateProcList();
        }
        void ShowColumnMenu(Control anchor)
        {
            var menu = new ContextMenuStrip(); var group = new ToolStripMenuItem(chkIndividual.Text) { Checked = chkIndividual.Checked }; group.Click += (s, e) => chkIndividual.Checked = !chkIndividual.Checked; menu.Items.Add(group); menu.Items.Add(new ToolStripSeparator());
            foreach (var column in procList.Specs.Skip(2))
            {
                var spec = column; bool shown = !procList.ColumnHidden(procList.Specs.IndexOf(spec)); var item = new ToolStripMenuItem(spec.Title) { Checked = shown };
                item.Click += (s, e) => { spec.On = !shown; spec.From = 0; procList.Fit(); procList.Invalidate(true); }; menu.Items.Add(item);
            }
            UiTheme.StyleMenu(menu); menu.Closed += (s, e) => BeginInvoke((Action)menu.Dispose); menu.Show(anchor, new Point(0, anchor.Height));
        }
        string ProcessTip(Row r, int column)
        {
            if (column == 0) return r.Protected ? "종료할 수 없습니다. " + r.ProtectReason + "입니다" : "종료할 프로그램으로 고릅니다";
            int id = ProcSortIds[column]; string warning = ProcessResourceTip(r, id); if (warning != null) return warning;
            if ((id == 7 || id == 8) && r.GuiPartial) return "일부 프로세스를 읽지 못해 실제보다 작을 수 있습니다";
            if (id == 3) return "프로그램이 예약한 메모리입니다. 메모리 부족은 이 값의 합계로 정해집니다"; if (id == 4) return "RAM에 실제로 올라와 있는 이 프로그램만의 메모리입니다";
            return column == 1 && r.Pid == 0 ? r.Info + (r.Count > 1 ? "\n누르면 프로세스 " + r.Count + "개를 펼치거나 접습니다" : "") : null;
        }

        void RefreshGrowthRates()
        {
            appGrowth.Clear(); handleGrowth.Clear(); appRates.Clear(); handleRates.Clear(); leakingApps.Clear(); leakingHandles.Clear(); var enough = TimeSpan.FromMinutes(10);
            foreach (var item in leakTracker.Top("app", 20)) appGrowth[item.Key] = item.PerHour; foreach (var item in leakTracker.Top("handles", 20)) handleGrowth[item.Key] = item.PerHour;
            foreach (var item in leakTracker.Apps.Growth("app", LeakTracker.Window, enough)) appRates[item.Key] = item.PerHour; foreach (var item in leakTracker.Handles.Growth("handles", LeakTracker.Window, enough)) handleRates[item.Key] = item.PerHour;
            foreach (var item in leakTracker.Leaks()) if (item.Kind == "app") leakingApps.Add(item.Key); else if (item.Kind == "handles") leakingHandles.Add(item.Key);
        }
        // 추세는 프로그램 묶음마다 기록하므로 펼친 프로세스에는 값이 없다.
        double? Rate(Row row, bool handles) { double rate; return ParentOf(row) == null && (handles ? handleRates : appRates).TryGetValue(GroupKey(row), out rate) ? rate : (double?)null; }
        string RateText(Row row, bool handles) { var rate = Rate(row, handles); return !rate.HasValue ? "-" : handles ? (Math.Abs(rate.Value) < 1 ? "0" : rate.Value.ToString("+#,0;-#,0;0")) : Math.Abs(rate.Value) < 1 << 19 ? "0 MB" : Fmt.Signed((long)rate.Value); }
        bool Leaking(Row row, bool handles) { return ParentOf(row) == null && (handles ? leakingHandles : leakingApps).Contains(GroupKey(row)); }
        bool IsGrowing(Row row) { string key = GroupKey(row); return appGrowth.ContainsKey(key) || handleGrowth.ContainsKey(key); }
        bool IsAttention(Row r) { return ProcessResourceSeverity(r, 6) > 0 || ProcessResourceSeverity(r, 7) > 0 || ProcessResourceSeverity(r, 8) > 0; }
        long GuiValue(Row row, bool gdi)
        {
            ResourceStats stats; if (!resourceStats.TryGetValue(row.Key, out stats)) return -1;
            return (gdi ? stats.GdiRead : stats.UserRead) == 0 ? -1 : gdi ? stats.Gdi : stats.User;
        }
        string GuiText(Row row, bool gdi) { long value = GuiValue(row, gdi); if (value < 0) return "-"; var stats = resourceStats[row.Key]; return ((gdi ? stats.GdiRead : stats.UserRead) < stats.Count ? "≥" : "") + value.ToString("N0"); }

        void UpdateProcList()
        {
            if (snap == null || !ShouldRender) return; bool individual = chkIndividual.Checked; RefreshGrowthRates();
            var rows = individual ? Grouping.Individuals(snap, cmdlines) : diagnosisGroups.ToList(); var all = rows; if (individual || expandedKeys.Count > 0) MaybeQueryCommandLines();
            var children = individual || expandedKeys.Count == 0 ? new List<Row>() : Grouping.Individuals(snap, cmdlines).Where(r => expandedKeys.Contains(GroupKey(r))).ToList();
            lastRows = rows.Concat(children).ToDictionary(r => r.Key); checkedKeys.RemoveWhere(k => !lastRows.ContainsKey(k)); expandedKeys.RemoveWhere(k => !lastRows.ContainsKey(k)); RefreshResourceStats(lastRows.Values);
            processFilters.SetTexts("모두 " + rows.Count, "늘어나는 중 " + rows.Count(IsGrowing), "핸들 많음 " + rows.Count(IsAttention), "종료 가능 " + rows.Count(r => !r.Protected));
            SetHeader(NavSections.Processes, (individual ? "프로세스 " : "프로그램 ") + rows.Count + "개가 " + Fmt.GB(rows.Sum(r => r.Commit)) + "를 쓰고 있습니다", individual ? "프로세스를 하나씩 따로 보여 줍니다. 보기 설정에서 다시 묶을 수 있습니다." : "같은 프로그램의 프로세스는 한 줄로 묶었습니다. 줄을 누르면 프로세스가 하나씩 펼쳐집니다.");
            int filter = processFilters.SelectedIndex; if (filter != FilterAll) rows = rows.Where(r => filter == FilterGrowing ? IsGrowing(r) : filter == FilterHandles ? IsAttention(r) : !r.Protected).ToList();
            string f = txtFilter.Text.Trim(); if (f.Length > 0) rows = rows.Where(r => Has(r.Display, f) || Has(r.Exe, f) || Has(r.Info, f) || (individual && r.Pid.ToString() == f)).ToList();
            procMaxCommit = rows.Select(r => r.Commit).DefaultIfEmpty(0).Max(); var shown = new HashSet<string>(rows.Select(r => r.Key));
            procList.SetRows(rows.Concat(children.Where(r => shown.Contains(GroupKey(r))))); UpdateProcessBar();
        }
        static bool Has(string text, string q) { return text != null && text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0; }
        void MaybeQueryCommandLines()
        {
            if (cmdQueryRunning || (DateTime.Now - lastCmdQuery).TotalSeconds < 5) return;
            if (!snap.Procs.Any(p => p.Pid > 4 && !cmdlines.ContainsKey(p.Pid))) return;
            cmdQueryRunning = true; lastCmdQuery = DateTime.Now;
            Task.Run(() => SystemInfo.CommandLines()).ContinueWith(t => UI(() => { cmdQueryRunning = false; if (t.Status == TaskStatus.RanToCompletion) { cmdlines = t.Result; RenderSection(); } }));
        }

        List<Row> CheckedRows() { return checkedKeys.Where(lastRows.ContainsKey).Select(k => lastRows[k]).Where(r => !r.Protected).ToList(); }
        void UpdateProcessBar()
        {
            if (procBar == null) return; var rows = CheckedRows(); var one = rows.Count > 0 ? null : SelectedRow(); btnKill.Enabled = btnKillOne.Enabled = !killing;
            if (rows.Count > 0) { long commit = rows.Sum(r => r.Commit); procBar.Set(rows.Count + "개 선택. 종료하면 할당이 " + Fmt.Size(commit) + ", RAM이 " + Fmt.Size(rows.Sum(r => r.PrivWS)) + " 줄고, 한도까지 " + Fmt.GB(Math.Max(0, snap.CommitLimit - snap.CommitTotal + commit)) + " 남습니다.", btnSavePreset, btnKill); return; }
            if (one == null) { procBar.Set("종료할 프로그램을 고르거나, 줄을 눌러 자세히 보세요. 흐린 항목은 Windows에 꼭 필요한 프로세스라 고를 수 없습니다."); return; }
            btnFolder.Enabled = !string.IsNullOrEmpty(one.IconPath); string text = one.Display + (one.Pid != 0 ? " (PID " + one.Pid + ")" : "") + ": RAM " + Fmt.Size(one.PrivWS) + ", 핸들 " + one.Handles.ToString("N0") + "개. ";
            if (one.Protected) procBar.Set(text + one.ProtectReason + "라 종료할 수 없습니다.", btnTrend, btnFolder);
            else procBar.Set(text + (IsAttention(one) ? "핸들이나 GDI, USER 개체가 보통보다 많습니다. 다시 시작하면 돌아옵니다." : IsGrowing(one) ? "기록하는 동안 사용량이 늘었습니다. 추세를 확인해 보세요." : "눈에 띄는 문제는 없습니다."), btnTrend, btnFolder, btnKillOne);
        }
        void SaveCheckedAsPreset()
        {
            var names = CheckedRows().Select(r => r.Exe).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); if (names.Count == 0) return;
            KillPresets.Save(settings, KillPresets.Load(settings).Concat(names)); lblStatus.Text = "게임 전 정리에 " + string.Join(", ", names.Take(3)) + (names.Count > 3 ? " 등 " + names.Count + "개" : "") + "를 저장했습니다."; if (currentDiagnosis != null) ApplyHome();
        }

        async Task KillRows(List<Row> rows)
        {
            if (killing || closing || snap == null || rows.Count == 0) return;
            var msg = new StringBuilder("다음 프로그램을 강제로 종료합니다. 저장하지 않은 작업은 사라집니다.\n\n");
            foreach (var r in rows.Take(15)) msg.AppendLine(r.Display + "  (" + r.Exe + (r.Pid != 0 ? ", PID " + r.Pid : ", 프로세스 " + r.Targets.Count + "개") + ", 할당 " + Fmt.Size(r.Commit) + ")");
            if (rows.Count > 15) msg.AppendLine("… 외 " + (rows.Count - 15) + "개");
            if (MessageBox.Show(this, msg.ToString(), "프로그램 종료 확인", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            long before = snap.CommitTotal; int ok = 0; var errors = new List<string>(); killing = true; UpdateProcessBar();
            try
            {
                await Task.Run(() =>
                {
                    foreach (var r in rows)
                        foreach (var t in r.Targets)
                        {
                            string err;
                            if (Cleaner.Kill(t.Key, t.Value, out err)) ok++;
                            else errors.Add(r.Exe + " (PID " + t.Key + "): " + err);
                        }
                });
                await Task.Delay(800);
                if (closing || IsDisposed) return;
                foreach (var r in rows) checkedKeys.Remove(r.Key);
                bool refreshed = await RefreshAfterAction();
                if (closing || IsDisposed) return;
                string result = "프로세스 " + ok + "개를 종료했습니다." + (refreshed ? " 할당 변화: " + Fmt.Signed(snap.CommitTotal - before) : " " + lblStatus.Text); lblStatus.Text = result;
                if (errors.Count > 0) MessageBox.Show(this, result + "\n\n실패 " + errors.Count + "건:\n" + string.Join("\n", errors.Take(10)), "일부 종료 실패", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { if (!closing && !IsDisposed) lblStatus.Text = "종료 오류: " + ex.Message; }
            finally { killing = false; if (!closing && !IsDisposed) RenderSection(); }
        }
        async void KillContextRow() { var row = SelectedRow(); if (row != null && !row.Protected) await KillRows(new List<Row> { row }); }

        void ShowProcessTrend()
        {
            var row = SelectedRow(); if (row == null) return; string key = GroupKey(row); Row group; if (lastRows.TryGetValue(key, out group)) row = group;
            using (var dialog = new Form { Text = row.Display + " 메모리 추세", Font = Font, AutoScaleMode = AutoScaleMode.None, Size = new Size(S(720), S(500)), MinimumSize = new Size(S(480), S(500)), StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, MinimizeBox = false })
            {
                var commit = new UiLineChart(120) { Format = v => Fmt.Size((long)v), Margin = new Padding(0, 0, 0, S(24)) }; var handles = new UiLineChart(120) { Format = v => v.ToString("N0") + "개" };
                SetSeries(commit, leakTracker.Apps.Series(key)); SetSeries(handles, leakTracker.Handles.Series(key));
                dialog.Controls.Add(new UiStack(new UiHead("할당 메모리", "지금 " + Fmt.Size(row.Commit)), commit, new UiHead("핸들", "지금 " + row.Handles.ToString("N0") + "개"), handles) { Dock = DockStyle.Fill, Padding = new Padding(S(24)) });
                UiTheme.Apply(dialog); dialog.ShowDialog(this);
            }
        }
        // 변화가 보이도록 바닥을 0보다 위에 두고 처음 값을 아래에 적는다.
        static void SetSeries(UiLineChart chart, List<SeriesPoint> series)
        {
            chart.Points = series.Select(p => new KeyValuePair<DateTime, double>(p.Time, p.Value)).ToList(); chart.Axis = new string[0];
            if (series.Count > 1)
            {
                double low = series.Min(p => p.Value), high = series.Max(p => p.Value), range = Math.Max(1, Math.Max(high - low, high * .02)); chart.From = series[0].Time; chart.To = series[series.Count - 1].Time; chart.Min = Math.Max(0, low - range); chart.Max = high + range * .1;
                chart.Axis = new[] { series[0].Time.ToString("HH:mm") + "에 " + chart.Format(series[0].Value), "지금" };
            }
            UiFlow.Reflow(chart); chart.Invalidate();
        }

        // 묶음 키(g:경로)나 화면 이름으로 행을 찾아간다
        void ShowProgram(string target) { RevealProgram(r => GroupKey(r) == target || r.Display == target, "지금은 실행 중이 아닙니다."); }
        void RevealProgram(Func<Row, bool> match, string missing)
        {
            processFilters.SelectedIndex = FilterAll; txtFilter.Clear(); Navigate(NavSections.Processes); if (snap == null) return;
            var row = procList.Items.Cast<ListViewItem>().Select(i => (Row)i.Tag).FirstOrDefault(match); if (row == null) lblStatus.Text = missing; else { procList.Select(row.Key); procList.Focus(); }
        }
        async Task RunGamePreset()
        {
            if (killing || snap == null) return; var plan = KillPresets.Resolve(diagnosisGroups, KillPresets.Load(settings));
            if (plan.Targets.Count == 0) { MessageBox.Show(this, "골라 둔 프로그램 가운데 지금 실행 중인 것이 없습니다.", "게임 전 정리", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            await KillRows(plan.Targets);
        }
    }
}
