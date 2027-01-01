using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MemDoctor
{
    enum ThemeMode { System, Light, Dark }

    // 다크 모드 지원용 시스템 기능. 색 자체(팔레트)는 프론트엔드가 정한다.
    // 모든 메서드는 실패해도 예외를 던지지 않는다 (오래된 Windows에서는 false를 반환하고 밝은 모양 그대로).
    static class AppTheme
    {
        const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        const int DwmUseImmersiveDarkMode = 20, DwmUseImmersiveDarkModeOld = 19; // Win10 20H1+ / 1809~1909
        const int DwmCaptionColor = 35, DwmBorderColor = 34;                    // Win11 22000+

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

        // 설정값 ↔ 열거형. 모르는 값은 System.
        public static ThemeMode Parse(string value)
        {
            return value == "light" ? ThemeMode.Light : value == "dark" ? ThemeMode.Dark : ThemeMode.System;
        }
        public static string ToSetting(ThemeMode mode)
        {
            return mode == ThemeMode.Light ? "light" : mode == ThemeMode.Dark ? "dark" : "system";
        }

        // Windows "앱 모드"가 어두움인지. 값을 읽을 수 없으면 false (밝게).
        public static bool SystemPrefersDark()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey))
                {
                    object v = key == null ? null : key.GetValue("AppsUseLightTheme");
                    return v is int && (int)v == 0;
                }
            }
            catch { return false; }
        }

        // 고대비 모드에서는 사용자 지정 색 대신 SystemColors를 써야 한다.
        public static bool HighContrast { get { return System.Windows.Forms.SystemInformation.HighContrast; } }

        // 실제로 어두운 모양을 쓸지. 고대비면 항상 false (시스템 색 사용).
        public static bool ResolveDark(ThemeMode mode, bool systemDark, bool highContrast)
        {
            if (highContrast) return false;
            return mode == ThemeMode.Dark || (mode == ThemeMode.System && systemDark);
        }

        // 제목 표시줄을 어둡게/밝게. 창 핸들이 만들어진 뒤(OnHandleCreated 이후) 부른다.
        public static bool ApplyTitleBar(IntPtr hwnd, bool dark)
        {
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                int on = dark ? 1 : 0;
                bool ok = DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkMode, ref on, 4) == 0
                       || DwmSetWindowAttribute(hwnd, DwmUseImmersiveDarkModeOld, ref on, 4) == 0;
                return ok;
            }
            catch { return false; }
        }

        // Windows 11에서 제목 표시줄 색을 앱 배경과 맞춘다. color는 Color.ToArgb()가 아니라 COLORREF(0x00BBGGRR).
        public static bool ApplyCaptionColor(IntPtr hwnd, int colorRef, int borderColorRef)
        {
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                int c = colorRef, b = borderColorRef;
                return DwmSetWindowAttribute(hwnd, DwmCaptionColor, ref c, 4) == 0 & DwmSetWindowAttribute(hwnd, DwmBorderColor, ref b, 4) == 0;
            }
            catch { return false; }
        }

        public static int ToColorRef(System.Drawing.Color c) { return c.R | (c.G << 8) | (c.B << 16); }

        // ListView·TreeView·스크롤바 같은 기본 컨트롤의 스크롤바와 헤더를 어둡게/밝게.
        // 각 컨트롤의 핸들이 만들어진 뒤 부른다. 어두우면 "DarkMode_Explorer", 밝으면 "Explorer".
        public static bool ApplyControlTheme(IntPtr hwnd, bool dark)
        {
            if (hwnd == IntPtr.Zero) return false;
            try { return SetWindowTheme(hwnd, dark ? "DarkMode_Explorer" : "Explorer", null) == 0; }
            catch { return false; }
        }
    }
}
