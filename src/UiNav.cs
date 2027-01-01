using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace MemDoctor
{
    // 왼쪽 메뉴 6개 + 설정, 그리고 메뉴마다 딸린 탭. 화면 ID는 설정에 저장되므로 이름을 바꾸지 말 것.
    static class UiSections
    {
        public const string Startup = "startup", Settings = "settings", Snapshots = "snapshots", Cause = "cause", Preset = "preset", Hardware = "hardware", History = "history";
        public class Group
        {
            public string Title, Icon; public KeyValuePair<string, string>[] Tabs;
            public Group(string title, string icon, params string[] tabs) { Title = title; Icon = icon; Tabs = Enumerable.Range(0, tabs.Length / 2).Select(i => new KeyValuePair<string, string>(tabs[i * 2], tabs[i * 2 + 1])).ToArray(); }
            public bool Has(string id) { return Tabs.Any(t => t.Key == id); }
        }
        // 아이콘은 시안과 같은 24×24 선 그림 (M·L·H·V·C, 소문자는 상대 좌표, O는 원)
        public static readonly Group[] Groups =
        {
            new Group("진단", "M 3 12 h 4 l 3 -8 l 4 16 l 3 -8 h 4", NavSections.Home, "진단"),
            new Group("메모리", "M 4 7 h 16 v 10 h -16 v -10 M 8 7 v 10 M 12 7 v 10 M 16 7 v 10", Cause, "원인 찾기", NavSections.Memory, "전체 구성", NavSections.KernelPool, "커널 풀", NavSections.Zombies, "좀비 프로세스", Snapshots, "스냅샷 비교", NavSections.MemoryCleanup, "정리"),
            new Group("프로그램", "M 4 5 h 16 v 14 h -16 v -14 M 4 9 h 16", NavSections.Processes, "실행 중", Startup, "시작 프로그램", Preset, "게임 전 정리"),
            new Group("하드웨어", "M 7 7 h 10 v 10 h -10 v -10 M 10 3 v 4 M 14 3 v 4 M 10 17 v 4 M 14 17 v 4 M 3 10 h 4 M 3 14 h 4 M 17 10 h 4 M 17 14 h 4", Hardware, "한눈에", NavSections.Cpu, "CPU", NavSections.Gpu, "그래픽", NavSections.Network, "네트워크"),
            new Group("저장 공간", "M 4 6 c 0 -3 16 -3 16 0 v 12 c 0 3 -16 3 -16 0 v -12 M 4 6 c 0 3 16 3 16 0 M 4 12 c 0 3 16 3 16 0", NavSections.Storage, "드라이브", NavSections.StorageCleanup, "정리"),
            new Group("기록", "M 12 7 v 5 l 3 2 O 12 12 9", History, "기록"),
            new Group("설정", "M 4 7 h 9 M 17 7 h 3 M 4 17 h 3 M 11 17 h 9 M 15 5 v 4 M 9 15 v 4", Settings, "설정"),
        };
        public static readonly string[] All = Groups.SelectMany(g => g.Tabs.Select(t => t.Key)).ToArray();
        public static string Normalize(string id) { return All.Contains(id) ? id : NavSections.Normalize(id); }
        public static Group GroupOf(string id) { return Groups.FirstOrDefault(g => g.Has(id)) ?? Groups[0]; }
    }

    class UiNav : Control
    {
        readonly Rectangle[] rows = new Rectangle[UiSections.Groups.Length];
        readonly Dictionary<string, FindingLevel> levels = new Dictionary<string, FindingLevel>();
        readonly ToolTip statsTip = new ToolTip { AutoPopDelay = 15000 }, themeTip = new ToolTip();
        readonly UiButton paletteButton = new UiPaletteButton { AccessibleName = "테마 바꾸기", Size = new Size(UiScale.Pixels(34), UiScale.Pixels(34)) };
        KeyValuePair<string, string>[] stats = { Pair("CPU", "-"), Pair("GPU", "-"), Pair("RAM", "-"), Pair("받기", "-") };
        ContextMenuStrip paletteMenu; Rectangle statsArea; string selected = NavSections.Home, themeId = "system", tipText; int hovered = -1, focused, warningCount;
        public event Action<string> ThemeRequested, Navigate;
        static KeyValuePair<string, string> Pair(string a, string b) { return new KeyValuePair<string, string>(a, b); }
        static int S(int v) { return UiScale.Pixels(v); }
        public string ThemeId { get { return themeId; } set { themeId = value; PlacePalette(); Invalidate(); } }
        public string SelectedSection { get { return selected; } }
        public UiNav()
        {
            Width = S(200); Dock = DockStyle.Left; TabStop = true; BackColor = Palette.Sidebar; Font = UiFonts.Get(15);
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Controls.Add(paletteButton); paletteButton.Click += (s, e) => ShowPaletteMenu(); Resize += (s, e) => PlacePalette(); PlacePalette(); AccessibleName = "주 메뉴"; AccessibleRole = AccessibleRole.List;
        }
        void PlacePalette()
        {
            Measure(); var last = rows[rows.Length - 1]; paletteButton.Location = new Point(Width - S(18) - paletteButton.Width, last.Top + (last.Height - paletteButton.Height) / 2);
            themeTip.SetToolTip(paletteButton, "테마: " + ThemePalettes.Resolve(themeId, AppTheme.SystemPrefersDark(), AppTheme.HighContrast).Name);
        }
        public void ShowPaletteMenu()
        {
            if (paletteMenu != null) paletteMenu.Dispose(); paletteMenu = new PaletteMenu();
            foreach (var choice in ThemePalettes.Choices()) { string id = choice.Key; var item = new PalettePreview(id, choice.Value) { Current = id == ThemeId }; item.Click += (s, e) => { if (ThemeRequested != null) ThemeRequested(id); }; paletteMenu.Items.Add(item); }
            var screen = Screen.FromControl(paletteButton).WorkingArea; var desired = paletteButton.PointToScreen(new Point(0, -paletteMenu.Height - S(8)));
            desired.X = Math.Max(screen.Left, Math.Min(desired.X, screen.Right - paletteMenu.Width)); desired.Y = Math.Max(screen.Top, Math.Min(desired.Y, screen.Bottom - paletteMenu.Height)); paletteMenu.Show(desired);
        }
        public void SelectSection(string id) { selected = UiSections.Normalize(id); focused = Array.IndexOf(UiSections.Groups, UiSections.GroupOf(selected)); Invalidate(); }
        // 아래쪽 실시간 숫자. tip에는 마지막 갱신 시각과 프로세스 수를 담는다.
        public void ApplyStats(string cpu, string gpu, string ram, string receive, string tip)
        {
            var next = new[] { Pair("CPU", cpu), Pair("GPU", gpu), Pair("RAM", ram), Pair("받기", receive) };
            if (!next.SequenceEqual(stats)) { stats = next; Invalidate(statsArea); }
            if (tip != tipText) { tipText = tip; statsTip.SetToolTip(this, tip); }
        }
        public int LevelOf(string id) { FindingLevel level; return levels.TryGetValue(id, out level) ? (int)level : 0; }
        public void Apply(DiagnosisResult result)
        {
            levels.Clear(); warningCount = result.Findings.Count(f => f.Level >= FindingLevel.Warning);
            foreach (var f in result.Findings.Where(f => f.Level >= FindingLevel.Warning))
            {
                Mark(NavSections.Home, f.Level); string target = ForAction(f.Action); if (target != null) Mark(target, f.Level);
                if (f.Id.StartsWith("zombies") || f.Id.StartsWith("unknown")) { Mark(NavSections.Zombies, f.Level); Mark(NavSections.Memory, f.Level); Mark(UiSections.Cause, f.Level); }
                if (f.Id.StartsWith("nonpaged") || f.Id == "pooltag.trend" || f.Id == "pooltag.large") Mark(NavSections.KernelPool, f.Level);
                if (f.Id == "app.trend" || f.Id == "handles.trend" || f.Id == "handles.large" || f.Id == "gui.large") Mark(NavSections.Processes, f.Level);
                if (f.Id == "ram" || f.Id == "commit") Mark(NavSections.Memory, f.Level);
                if (f.Id.StartsWith("disk.")) Mark(NavSections.StorageCleanup, f.Level);
            }
            Invalidate();
        }
        void Mark(string id, FindingLevel level) { FindingLevel old; if (!levels.TryGetValue(id, out old) || level > old) levels[id] = level; }
        internal static string ForAction(FindingAction action)
        {
            switch (action) { case FindingAction.ShowMemory: return NavSections.Memory; case FindingAction.ShowProcesses: return NavSections.Processes; case FindingAction.ShowZombies: return NavSections.Zombies; case FindingAction.ShowKernelPool: return NavSections.KernelPool; case FindingAction.ShowMemoryCleanup: return NavSections.MemoryCleanup; case FindingAction.ShowStorageCleanup: return NavSections.StorageCleanup; default: return null; }
        }
        void Measure()
        {
            int x = S(12), w = Width - S(24), h = S(44), y = S(16), last = rows.Length - 1;
            for (int i = 0; i < last; i++) { rows[i] = new Rectangle(x, y, w, h); y += h + S(4); }
            rows[last] = new Rectangle(x, Math.Max(y + S(8), Height - h - S(16)), w, h);
            int statsHeight = stats.Length * S(25) + S(22); int top = rows[last].Top - statsHeight - S(8); statsArea = top >= y ? new Rectangle(x, top, w, statsHeight) : Rectangle.Empty;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e); Measure(); var g = e.Graphics; var c = Palette.Current; g.SmoothingMode = SmoothingMode.AntiAlias; var current = UiSections.GroupOf(selected);
            for (int i = 0; i < rows.Length; i++)
            {
                var group = UiSections.Groups[i]; var r = rows[i]; bool active = group == current;
                if (active || hovered == i) UiDrawing.Round(g, new RectangleF(r.X, r.Y, r.Width - 1, r.Height - 1), S(6), active ? (Palette.HighContrast || c.Surface == c.Sidebar ? c.Selection : c.Surface) : Palette.Blend(BackColor, c.Text, 0.05f), active && Palette.HighContrast ? (Color?)c.Accent : null, UiScale.Factor);
                Color ink = active ? c.Text : c.Muted; Icon(g, group.Icon, new RectangleF(r.X + S(12), r.Y + (r.Height - S(18)) / 2f, S(18), S(18)), ink);
                UiType.One(g, group.Title, UiFonts.Get(15, active), new Rectangle(r.X + S(42), r.Y, r.Width - S(74), r.Height), ink);
                if (i == 0 && warningCount > 0)
                {
                    string count = warningCount.ToString(); var font = UiFonts.Get(13, true); int bw = Math.Max(S(22), UiType.Width(count, font) + S(12)); var badge = new Rectangle(r.Right - S(12) - bw, r.Y + (r.Height - S(22)) / 2, bw, S(22)); bool bad = LevelOf(NavSections.Home) >= 2;
                    UiDrawing.Round(g, badge, S(11), bad ? c.BadBadge : c.WarnBadge); UiType.One(g, count, font, badge, bad ? c.BadBadgeText : c.WarnBadgeText, TextFormatFlags.HorizontalCenter);
                }
                int level = i == 0 ? 0 : group.Tabs.Max(t => LevelOf(t.Key)); if (level > 0) using (var b = new SolidBrush(Palette.ForLevel(level))) g.FillEllipse(b, r.Right - S(20), r.Y + (r.Height - S(6)) / 2, S(6), S(6));
                if (Focused && ShowFocusCues && focused == i) ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(r, -S(2), -S(2)));
            }
            if (statsArea.IsEmpty) return; using (var p = new Pen(c.Border, UiScale.Factor)) g.DrawLine(p, statsArea.Left, statsArea.Top, statsArea.Right, statsArea.Top);
            for (int i = 0; i < stats.Length; i++) { var line = new Rectangle(statsArea.X + S(12), statsArea.Y + S(11) + i * S(25), statsArea.Width - S(24), S(25)); UiType.One(g, stats[i].Key, UiFonts.Get(13), line, c.Muted); UiType.One(g, stats[i].Value, UiFonts.Get(13, true), new Rectangle(line.X + S(38), line.Y, line.Width - S(38), line.Height), c.Text, TextFormatFlags.Right); }
        }
        internal static void Icon(Graphics g, string data, RectangleF box, Color ink)
        {
            float k = box.Width / 24f; var saved = g.Save(); g.TranslateTransform(box.X, box.Y); g.ScaleTransform(k, k);
            using (var pen = new Pen(ink, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) using (var path = new GraphicsPath())
            {
                var t = data.Split(' '); int i = 0; float x = 0, y = 0; string cmd = ""; Func<float> n = () => float.Parse(t[i++], System.Globalization.CultureInfo.InvariantCulture);
                while (i < t.Length)
                {
                    if (char.IsLetter(t[i][0])) cmd = t[i++];
                    float ox = x, oy = y;
                    switch (cmd)
                    {
                        case "M": x = n(); y = n(); path.StartFigure(); break;
                        case "l": x += n(); y += n(); path.AddLine(ox, oy, x, y); break;
                        case "h": x += n(); path.AddLine(ox, oy, x, y); break;
                        case "v": y += n(); path.AddLine(ox, oy, x, y); break;
                        case "c": { float a = ox + n(), b = oy + n(), c = ox + n(), d = oy + n(); x = ox + n(); y = oy + n(); path.AddBezier(ox, oy, a, b, c, d, x, y); break; }
                        case "O": { float cx = n(), cy = n(), r = n(); path.StartFigure(); path.AddEllipse(cx - r, cy - r, r * 2, r * 2); break; }
                        default: throw new FormatException("아이콘 명령 " + cmd);
                    }
                }
                g.DrawPath(pen, path);
            }
            g.Restore(saved);
        }
        int Hit(Point p) { for (int i = 0; i < rows.Length; i++) if (rows[i].Contains(p)) return i; return -1; }
        void Go(int i) { focused = i; if (Navigate != null) Navigate(UiSections.Groups[i].Tabs[0].Key); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int hit = Hit(e.Location); if (hit != hovered) { hovered = hit; Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = -1; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return; Focus(); int hit = Hit(e.Location); if (hit >= 0) Go(hit); }
        protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || k == Keys.Enter || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down) { focused = Math.Max(0, Math.Min(rows.Length - 1, focused + (e.KeyCode == Keys.Up ? -1 : 1))); e.Handled = true; Invalidate(); }
            else if (e.KeyCode == Keys.Enter) { Go(focused); e.Handled = true; }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void Dispose(bool disposing) { if (disposing) { themeTip.Dispose(); statsTip.Dispose(); if (paletteMenu != null) paletteMenu.Dispose(); } base.Dispose(disposing); }
    }
}
