using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MemDoctor
{
    static class UiTheme
    {
        static readonly HashSet<Control> tracked=new HashSet<Control>();

        static ThemePalette previous=ThemePalettes.Light;
        public static Color Ink(Color color){return color==Palette.Bad||color==Palette.Warn||color==Palette.Muted?color:Palette.Text;}
        class Roles {public string Back,Fore;public Color LastBack,LastFore;}
        static readonly Dictionary<Control,Roles> roles=new Dictionary<Control,Roles>();
        static string Role(Color color,ThemePalette palette,bool ink)
        {
            string[] order=ink?new[]{"Text","Muted","Body","TextSecondary","Faint","WarnInk","WarnText","BadText","Warn","Bad","Accent","Link","AccentText","WarnOn","Ok"}:new[]{"Background","Surface","WarnSoft","BadSoft","Inset","Button","Selection","Sidebar","Border","Chip","Segment","SegmentOn"};
            foreach(string name in order)if((Color)typeof(ThemePalette).GetField(name).GetValue(palette)==color)return name;
            if(!ink&&color==palette.Stripe)return "Stripe";if(!ink&&color==palette.Hover)return "Hover";
            return ink?"Text":"Background";
        }
        static bool InPage(Control control){for(var p=control.Parent;p!=null;p=p.Parent)if(p is UiMainPanel)return true;return false;}
        static Color ResolveRole(string role){return role=="Stripe"?Palette.Stripe:role=="Hover"?Palette.Hover:(Color)typeof(ThemePalette).GetField(role).GetValue(Palette.Current);}
        public static void BeginChange(ThemePalette old){previous=old;}
        public static void Apply(Control control)
        {
            if(control==null||control.IsDisposed)return;
            Roles state;if(!roles.TryGetValue(control,out state)){state=new Roles{Back=Role(control.BackColor,Palette.Current,false),Fore=Role(control.ForeColor,Palette.Current,true),LastBack=control.BackColor,LastFore=control.ForeColor};roles.Add(control,state);}else{if(control.BackColor!=state.LastBack)state.Back=Role(control.BackColor,previous,false);if(control.ForeColor!=state.LastFore)state.Fore=Role(control.ForeColor,previous,true);}
            if(tracked.Add(control)){control.ControlAdded+=(s,e)=>Apply(e.Control);control.Disposed+=(s,e)=>{tracked.Remove((Control)s);roles.Remove((Control)s);};if(NeedsNativeTheme(control))control.HandleCreated+=(s,e)=>{AppTheme.ApplyControlTheme(control.Handle,Palette.Dark);UiChrome.Apply(control);};}
            if(control is Form)control.BackColor=control is MainForm?Palette.Sidebar:Palette.Background;
            else if(control is UiSurface)control.BackColor=((UiSurface)control).FillColor();
            else if(control is ChoiceBar)control.BackColor=Palette.Current.Segment;
            else if(control is UiSearchBox||control.Parent is UiSearchBox)control.BackColor=Palette.Surface;
            else if(control is UiNav)control.BackColor=Palette.Sidebar;
            else if(control is TextBoxBase||control is ComboBox||control is UiNumber)control.BackColor=Palette.Input;
            else if(control is ListView||control is TreeView)control.BackColor=Palette.Surface;
            else if(control is Label||control is CheckBox||control is RadioButton)control.BackColor=control.Parent==null?Palette.Background:control.Parent.BackColor;
            else if(control is UiPage||control is UiMainPanel)control.BackColor=Palette.Surface;
            // 화면 안쪽의 바탕은 창 바탕이 아니라 본문 판의 흰색이다.
            else control.BackColor=ResolveRole(state.Back=="Background"&&InPage(control)?"Surface":state.Back);
            control.ForeColor=ResolveRole(state.Fore);state.LastBack=control.BackColor;state.LastFore=control.ForeColor;
            var link=control as LinkLabel;if(link!=null){link.LinkColor=Palette.Current.Link;link.ActiveLinkColor=Palette.Accent;link.DisabledLinkColor=Palette.Muted;}
            if(control is CheckBox&&!(control is UiCheckBox))((CheckBox)control).FlatStyle=FlatStyle.Flat;if(control is RadioButton)((RadioButton)control).FlatStyle=FlatStyle.Flat;
            if(control.ContextMenuStrip!=null)StyleMenu(control.ContextMenuStrip);
            if(control.IsHandleCreated&&(NeedsNativeTheme(control))){AppTheme.ApplyControlTheme(control.Handle,Palette.Dark);UiChrome.Apply(control);}
            foreach(Control child in control.Controls)Apply(child);control.Invalidate();
        }
        static bool NeedsNativeTheme(Control control){return control is ListView||control is TreeView||control is TextBoxBase||control is ComboBox||(control is ScrollableControl&&((ScrollableControl)control).AutoScroll);}
        public static void StyleMenu(ContextMenuStrip menu){if(menu is PaletteMenu)return;menu.Renderer=new ToolStripProfessionalRenderer(new ThemeTable());menu.BackColor=Palette.Surface;menu.ForeColor=Palette.Text;foreach(ToolStripItem item in menu.Items){item.BackColor=Palette.Surface;item.ForeColor=Palette.Text;}}
        class ThemeTable : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground {get{return Palette.Surface;}}public override Color MenuItemSelected {get{return Palette.Selection;}}public override Color MenuItemBorder {get{return Palette.Border;}}public override Color MenuBorder {get{return Palette.Border;}}public override Color ImageMarginGradientBegin {get{return Palette.Surface;}}public override Color ImageMarginGradientMiddle {get{return Palette.Surface;}}public override Color ImageMarginGradientEnd {get{return Palette.Surface;}}
        }
    }

    partial class MainForm
    {
        string themeId;
        void InitializeTheme()
        {
            themeId=screenshotDir!=null?(Program.ScreenshotPalette??(Program.ScreenshotTheme.HasValue?AppTheme.ToSetting(Program.ScreenshotTheme.Value):"light")):ThemePalettes.Normalize(settings.GetString(SettingKeys.Theme,"system"));
            Palette.Configure(ThemePalettes.Resolve(themeId,AppTheme.SystemPrefersDark(),AppTheme.HighContrast));
        }
        void BindTheme()
        {
            SyncThemeSelector();settingsView.ThemeSelected+=SelectTheme;
            navigation.ThemeRequested+=SelectTheme;navigation.ThemeId=themeId;
            SystemEvents.UserPreferenceChanged+=SystemThemeChanged;UiTheme.BeginChange(Palette.Current);UiTheme.Apply(this);ApplyWindowTheme();
        }
        void SyncThemeSelector(){settingsView.SelectTheme(themeId);}
        void SelectTheme(string id){themeId=ThemePalettes.Normalize(id);settings.Set(SettingKeys.Theme,themeId);SyncThemeSelector();navigation.ThemeId=themeId;ApplyTheme();}
        void SystemThemeChanged(object sender,UserPreferenceChangedEventArgs e){if(themeId=="system"||AppTheme.HighContrast||Palette.HighContrast!=AppTheme.HighContrast)UI(ApplyTheme);}
        void ApplyTheme(){var old=Palette.Current;Palette.Configure(ThemePalettes.Resolve(themeId,AppTheme.SystemPrefersDark(),AppTheme.HighContrast));UiTheme.BeginChange(old);SuspendLayout();UiTheme.Apply(this);ApplyWindowTheme();if(snap!=null)UpdateOverview();else UpdateDiagnosis();ResumeLayout(true);Invalidate(true);}
        protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);ApplyWindowTheme();}
        void ApplyWindowTheme(){if(!IsHandleCreated)return;AppTheme.ApplyTitleBar(Handle,Palette.Dark);AppTheme.ApplyCaptionColor(Handle,AppTheme.ToColorRef(Palette.Sidebar),AppTheme.ToColorRef(Palette.Border));}
    }
}
