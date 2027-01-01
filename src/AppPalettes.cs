using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace MemDoctor
{
    // 이름 붙은 테마 6종. 다크·라이트는 2026-12-24 확정 시안(B안), 나머지 넷은 2026-10-21 시안.
    // 색 값은 시안과 같다. 프론트엔드의 Palette는 여기 색을 그대로 쓴다.
    // 설정 ui.theme 값: "system"(기본, Windows 앱 모드에 따라 dark/light) 또는 아래 Id.
    class ThemePalette
    {
        public string Id = "", Name = "", Description = "";
        public bool IsDark;                 // 제목 표시줄·스크롤바를 어둡게 할지 (AppTheme.ApplyTitleBar / ApplyControlTheme)

        // 바탕
        public Color Background;            // 창 바탕 (bg)
        public Color Sidebar;               // 사이드바 (side)
        public Color SidebarLine;           // 사이드바 경계·그래프 눈금 (line)
        public Color Surface;               // 카드·표 바탕 (surface)
        public Color Inset;                 // 카드 안의 작은 칸 (inset)
        public Color Border;                // 카드 테두리·막대 바탕 (border)
        public Color RowLine;               // 표 행 구분선 (row-line)
        public Color Selection;             // 선택한 메뉴·행 (sel)
        // 글자
        public Color Text;                  // 본문 (text)
        public Color TextSecondary;         // 메뉴 글자 (text2)
        public Color Body;                  // 카드 설명 (body)
        public Color Muted;                 // 보조 글자 (muted)
        public Color Faint;                 // 메뉴 묶음 제목 (faint)
        public Color Link;                  // 링크 (link)
        // 강조와 버튼
        public Color Accent;                // 강조·주 버튼 (accent)
        public Color AccentText;            // 주 버튼 글자 (on-accent)
        public Color Button;                // 보조 버튼·입력칸 바탕 (btn)
        public Color ButtonBorder;          // 보조 버튼 테두리 (btn-line)
        public Color ButtonAlt;             // 패널 안 버튼 (btn2)
        public Color Chip;                  // 카드 안 작은 버튼 (chip)
        public Color Segment, SegmentOn;    // 세그먼트 버튼 바탕 / 선택된 칸 (seg / seg-on)
        // 상태 (주의=주황, 위험=빨강 계열, 모든 테마에서 같은 의미)
        public Color Ok;                    // 정상 (ok)
        public Color Warn;                  // 주의 점·아이콘 (warn)
        public Color WarnOn;                // 주의 색 위의 글자 (on-warn)
        public Color WarnText;              // 주의 수치 글자 (warn-text)
        public Color WarnSoft, WarnBorder, WarnInk;   // 주의 배너 바탕·테두리·글자 (warn-soft / warn-line / warn-ink)
        public Color WarnBadge, WarnBadgeText;        // "주의" 칩 (warn-bg / warn-ink2)
        public Color Bad;                   // 위험 점·막대 (crit)
        public Color BadText;               // 위험 수치 글자 (crit-text)
        public Color BadSoft, BadBorder;    // 위험 버튼 바탕·테두리 (crit-soft / crit-line2)
        public Color BadCardBorder;         // 위험 카드 테두리 (crit-line)
        public Color BadBadge, BadBadgeText;          // "위험" 칩 (crit-bg / crit-ink)
        public Color InfoBadge, InfoBadgeText;        // "참고" 칩 (info-bg / info-ink)
        public Color InfoSoft, InfoSoftText;          // 정보 칩 (info-bg2 / info-ink2)

        // 메모리 구성 그래프용 (시안에 없는 색은 다른 색에서 만든다)
        public Color Standby { get { return Mix(Accent, Surface, 0.45f); } }
        public Color Free { get { return Mix(Muted, Surface, 0.65f); } }
        public Color Stripe { get { return Mix(Surface, Inset, 0.5f); } }   // 표 줄무늬
        public Color Hover { get { return Mix(Surface, Selection, 0.55f); } }

        // 자료 색: 막대 구획·격자·타일·선. light/dark는 확정 시안(B안) 값이고 나머지 테마는 그 테마의 색에서 만든다.
        // Segments 순서: 큰 프로그램 4개, 그 외, 시스템, 출처 불명(경고색 — 다른 용도로 쓰지 않는다)
        public Color[] Segments, Heat, Tiles;
        public Color Line;                  // 선 그래프·목록 막대
        public Color Hatch;                 // 출처 불명 빗금
        // 자료 색 위의 글자: 흰색과 거의 검정 중 대비가 큰 쪽
        public static Color InkOn(Color fill)
        {
            Color dark = Color.FromArgb(0x13, 0x14, 0x16);
            return ThemePalettes.Contrast(fill, Color.White) >= ThemePalettes.Contrast(fill, dark) ? Color.White : dark;
        }
        internal ThemePalette WithData(string segments, string heat, string tiles, string line, string hatch)
        {
            Func<string, Color[]> parse = v => v.Split(' ').Select(x => ColorTranslator.FromHtml("#" + x)).ToArray();
            if (segments != null) { Segments = parse(segments); Heat = parse(heat); Tiles = parse(tiles); Line = parse(line)[0]; Hatch = parse(hatch)[0]; return this; }
            Line = Accent; Hatch = Mix(Warn, IsDark ? Color.White : Surface, 0.4f);
            Segments = new[] { Accent, Ok, Mix(Accent, Surface, 0.4f), Mix(Accent, Ok, 0.5f), Mix(Muted, Surface, 0.6f), Mix(Muted, Surface, 0.3f), Warn };
            Heat = new[] { Accent, Mix(Accent, Surface, 0.4f), Mix(Accent, Surface, 0.65f), Mix(Accent, Surface, 0.85f) };
            Tiles = new[] { Segments[0], Segments[1], Segments[2], Segments[4], Segments[3], Heat[3] };
            return this;
        }

        public Color ForLevel(int level) { return level >= 2 ? Bad : level == 1 ? Warn : Ok; }

        public static Color Mix(Color a, Color b, float weightB)
        {
            float w = Math.Max(0, Math.Min(1, weightB));
            return Color.FromArgb((int)Math.Round(a.R * (1 - w) + b.R * w), (int)Math.Round(a.G * (1 - w) + b.G * w), (int)Math.Round(a.B * (1 - w) + b.B * w));
        }
    }

    static class ThemePalettes
    {
        public const string SystemId = "system";
        public static readonly string[] Ids = { "dark", "light", "midnight", "graphite", "nord", "contrast" };

        // 시안의 토큰 순서. 한 줄 = 테마 하나.
        static readonly string[] Keys = { "bg", "side", "line", "accent", "on-accent", "text", "text2", "faint", "muted", "sel", "warn", "on-warn", "crit", "btn", "btn-line", "warn-soft", "warn-line", "warn-ink", "crit-bg", "crit-ink", "warn-bg", "warn-ink2", "info-bg", "info-ink", "surface", "border", "crit-line", "crit-text", "ok", "body", "chip", "warn-text", "seg", "seg-on", "row-line", "inset", "btn2", "crit-line2", "crit-soft", "info-bg2", "info-ink2", "link" };
        static readonly string[][] Defs =
        {
            new[] { "dark", "다크", "어두운 회색 · 파랑", "1", "#131416 #131416 #34383D #4797FF #131416 #DEE0E3 #C4C7CC #999CA1 #999CA1 #263142 #E79613 #131416 #FF7A6B #1C1E21 #34383D #3A2B12 #5A431A #F0B04C #4A1F1B #FFB3A8 #3A2B12 #F0B04C #25272A #C4C7CC #1C1E21 #34383D #5A2B26 #FF9A8C #37BE60 #999CA1 #25272A #E79613 #25272A #3E4248 #34383D #25272A #1C1E21 #6B2E28 #2B1715 #25272A #DEE0E3 #6FB0FF" },
            new[] { "light", "라이트", "흰 바탕 · 검정 단추", "0", "#F3F3F3 #F3F3F3 #E3E3E3 #171717 #FFFFFF #171717 #3D3D3D #636363 #636363 #E9EEF4 #F39639 #131416 #C93A28 #FFFFFF #E3E3E3 #FDEBD3 #F9C48C #944800 #FDE3DF #A32D1F #FDEBD3 #944800 #F0F0F0 #3D3D3D #FFFFFF #E3E3E3 #F2B4AA #B5321F #3F7F38 #636363 #F5F5F5 #944800 #F3F3F3 #FFFFFF #E3E3E3 #F5F5F5 #FFFFFF #F0B2A8 #FFF1EF #F0F0F0 #3D3D3D #3B6594" },
            new[] { "midnight", "미드나잇", "남색 바탕 · 하늘색", "1", "#0B1020 #0E1428 #1C2540 #7AA2FF #0A1024 #E6EBFA #C3CCE6 #8893B5 #9AA5C6 #1E2B52 #F0A848 #1C1204 #FF7C8A #141B33 #2A3558 #241C1A #5A4220 #EBD3AE #3E1A26 #FFB6C0 #3D2C14 #FFD496 #1A2648 #BCCBF5 #121933 #222C4A #5A2636 #FF9AA6 #5ED3A0 #B5BFDB #1D2645 #FFC874 #0D1328 #26325C #1A2240 #0E1429 #1A2240 #6A2A3A #2A1420 #1A2852 #A9C2FF #8DB0FF" },
            new[] { "graphite", "그라파이트", "무채색 회색 · 민트", "1", "#18191B #1E1F22 #2E3034 #3CC8A6 #06201A #ECEDEE #CDD0D4 #8E9399 #A0A5AB #23403A #E9A23B #1C1305 #F2766B #232528 #3A3D42 #2A2219 #57421F #E8D2B0 #44201C #FFB4AA #45331A #FFD592 #22302D #A9E3D4 #222326 #313338 #5A2C27 #FF998F #8FD16A #B9BDC2 #2C2E32 #FFC56E #151618 #34373C #2A2C30 #1A1B1E #2A2C30 #6A2E28 #2C1816 #1E3A33 #8EE6CF #6FDDC2" },
            new[] { "nord", "노르딕", "회청색 밝은 화면", "0", "#ECEFF4 #E5E9F0 #D3D9E3 #4C6F9C #FFFFFF #2E3440 #3B4252 #5C6577 #566072 #D2DCEB #C77D2E #FFFFFF #BF616A #F5F7FA #C9D1DE #F7EBDD #E3C29A #5E4120 #F3DADD #8E3A42 #F5E1C8 #7A4E1A #DCE5F0 #3B5677 #F8F9FB #D8DEE8 #E2B7BC #A84A54 #5E8F5B #434C5E #E5E9F0 #A0601A #DEE3EB #F8F9FB #E5E9F0 #EEF1F5 #EEF1F5 #DDA9AF #F8E8EA #D8E1EE #42628A #4C6F9C" },
            new[] { "contrast", "고대비", "검정 바탕 · 노랑, 잘 보이게", "1", "#000000 #000000 #FFFFFF #FFD400 #000000 #FFFFFF #FFFFFF #E0E0E0 #E6E6E6 #3A3500 #FFB000 #000000 #FF5C5C #000000 #FFFFFF #1A1200 #FFB000 #FFFFFF #FF5C5C #000000 #FFB000 #000000 #FFFFFF #000000 #000000 #FFFFFF #FF5C5C #FF7B7B #00E676 #FFFFFF #1F1F1F #FFD24D #000000 #3A3A3A #6E6E6E #121212 #000000 #FF5C5C #000000 #FFFFFF #000000 #FFD400" },
        };

        static List<ThemePalette> all;
        public static IReadOnlyList<ThemePalette> All { get { if (all == null) all = Defs.Select(d => WithData(Build(d))).ToList(); return all; } }

        static ThemePalette WithData(ThemePalette p)
        {
            switch (p.Id)
            {
                case "light": return p.WithData("4A749F 6FAE67 8FB0D1 5AA9C9 D5D8DC 5F6575 F39639", "4A749F 8FB0D1 C7D6E6 E4EBF2", "4A749F 6FAE67 8FB0D1 D5D8DC 5AA9C9 E4EBF2", "4A749F", "F9C48C");
                case "dark": return p.WithData("4797FF 37BE60 5AA9C9 386197 50565E 3E4248 E79613", "4797FF 386197 2A4C5B 25272A", "4797FF 37BE60 5AA9C9 34383D 386197 50565E", "4797FF", "F0B04C");
                case "contrast": return p.WithData("FFD400 00E676 FFFFFF 66D9FF 8A8A8A 3A3A3A FFB000", "FFD400 8A7600 4A4000 1F1F1F", "FFD400 00E676 FFFFFF 8A8A8A 66D9FF 3A3A3A", "FFD400", "FFE0A0");
                default: return p.WithData(null, null, null, null, null);
            }
        }

        public static ThemePalette Dark { get { return Get("dark"); } }
        public static ThemePalette Light { get { return Get("light"); } }

        // 모르는 Id면 null
        public static ThemePalette Get(string id) { return All.FirstOrDefault(p => p.Id == id); }

        // 설정값 정리: 알려진 Id나 "system"이 아니면 "system". 예전 값 "light"/"dark"는 그대로 유효하다.
        public static string Normalize(string setting)
        {
            string v = (setting ?? "").Trim().ToLowerInvariant();
            return v == SystemId || Ids.Contains(v) ? v : SystemId;
        }

        // 실제로 쓸 팔레트. "system"이면 Windows 앱 모드에 따라 dark/light.
        // Windows 고대비 모드가 켜져 있으면 설정과 상관없이 contrast (글자가 잘 보이는 쪽을 우선).
        public static ThemePalette Resolve(string setting, bool systemDark, bool highContrast)
        {
            if (highContrast) return Get("contrast");
            string id = Normalize(setting);
            if (id == SystemId) return systemDark ? Dark : Light;
            return Get(id);
        }

        // 설정 화면·팔레트 메뉴에 보여 줄 목록: (Id, 이름). 맨 앞은 "시스템 설정 따르기".
        public static List<KeyValuePair<string, string>> Choices()
        {
            var list = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(SystemId, "시스템 설정 따르기") };
            list.AddRange(All.Select(p => new KeyValuePair<string, string>(p.Id, p.Name)));
            return list;
        }

        // WCAG 대비 (1~21). 테스트와 프론트엔드의 글자색 고르기에 쓴다.
        public static double Contrast(Color a, Color b)
        {
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }
        static double Luminance(Color c)
        {
            Func<int, double> ch = v => { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); };
            return 0.2126 * ch(c.R) + 0.7152 * ch(c.G) + 0.0722 * ch(c.B);
        }

        static ThemePalette Build(string[] def)
        {
            var hex = def[4].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (hex.Length != Keys.Length) throw new InvalidOperationException("테마 " + def[0] + " 색 개수 " + hex.Length);
            var c = new Dictionary<string, Color>();
            for (int i = 0; i < Keys.Length; i++) c[Keys[i]] = ColorTranslator.FromHtml(hex[i]);
            return new ThemePalette
            {
                Id = def[0], Name = def[1], Description = def[2], IsDark = def[3] == "1",
                Background = c["bg"], Sidebar = c["side"], SidebarLine = c["line"], Surface = c["surface"], Inset = c["inset"], Border = c["border"], RowLine = c["row-line"], Selection = c["sel"],
                Text = c["text"], TextSecondary = c["text2"], Body = c["body"], Muted = c["muted"], Faint = c["faint"], Link = c["link"],
                Accent = c["accent"], AccentText = c["on-accent"], Button = c["btn"], ButtonBorder = c["btn-line"], ButtonAlt = c["btn2"], Chip = c["chip"], Segment = c["seg"], SegmentOn = c["seg-on"],
                Ok = c["ok"], Warn = c["warn"], WarnOn = c["on-warn"], WarnText = c["warn-text"], WarnSoft = c["warn-soft"], WarnBorder = c["warn-line"], WarnInk = c["warn-ink"], WarnBadge = c["warn-bg"], WarnBadgeText = c["warn-ink2"],
                Bad = c["crit"], BadText = c["crit-text"], BadSoft = c["crit-soft"], BadBorder = c["crit-line2"], BadCardBorder = c["crit-line"], BadBadge = c["crit-bg"], BadBadgeText = c["crit-ink"],
                InfoBadge = c["info-bg"], InfoBadgeText = c["info-ink"], InfoSoft = c["info-bg2"], InfoSoftText = c["info-ink2"]
            };
        }
    }
}
