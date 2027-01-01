using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
namespace MemDoctor
{
    class PaletteMenu:ContextMenuStrip
    {
        public PaletteMenu(){AutoSize=false;ShowImageMargin=false;ShowCheckMargin=false;Padding=new Padding(UiScale.Pixels(6));Size=new Size(UiScale.Pixels(232),UiScale.Pixels(28+7*46+12));DropShadowEnabled=true;var title=new ToolStripLabel("테마"){AutoSize=false,Size=new Size(UiScale.Pixels(220),UiScale.Pixels(28)),Font=UiFonts.Get(12),TextAlign=ContentAlignment.MiddleLeft,ForeColor=Palette.Muted,Margin=Padding.Empty};Items.Add(title);}
        protected override void OnSizeChanged(EventArgs e){base.OnSizeChanged(e);using(var path=Palette.Rounded(new RectangleF(0,0,Math.Max(1,Width),Math.Max(1,Height)),UiScale.Pixels(12))){var old=Region;Region=new Region(path);if(old!=null)old.Dispose();}}
        protected override void OnPaintBackground(PaintEventArgs e){e.Graphics.Clear(Palette.Surface);}
        protected override void OnPaint(PaintEventArgs e){base.OnPaint(e);e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;using(var p=new Pen(Palette.Border,UiScale.Factor))using(var path=Palette.Rounded(new RectangleF(.5f,.5f,Width-1,Height-1),UiScale.Pixels(12)))e.Graphics.DrawPath(p,path);}
    }
    class PalettePreview:ToolStripMenuItem
    {
        public readonly string Id;
        public bool Current;
        public PalettePreview(string id,string name){Id=id;Text=name;AutoSize=false;Size=new Size(UiScale.Pixels(220),UiScale.Pixels(44));Margin=new Padding(0,0,0,UiScale.Pixels(2));Padding=Padding.Empty;AccessibleName="테마: "+name;}
        protected override void OnPaint(PaintEventArgs e){var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;UiDrawing.Round(g,new RectangleF(0,0,Width,Height),UiScale.Pixels(8),Current?Palette.Selection:Selected?Palette.Hover:Palette.Surface);var r=new Rectangle(UiScale.Pixels(8),(Height-UiScale.Pixels(28))/2,UiScale.Pixels(44),UiScale.Pixels(28));UiDrawing.Preview(g,r,ThemePalettes.Resolve(Id,AppTheme.SystemPrefersDark(),false),false);int left=UiScale.Pixels(62);TextRenderer.DrawText(g,Text,UiFonts.Get(13),new Rectangle(left,0,Math.Max(1,Width-left-UiScale.Pixels(26)),Height),Palette.Text,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding);if(Current)UiDrawing.Check(g,new Rectangle(Width-UiScale.Pixels(24),(Height-UiScale.Pixels(16))/2,UiScale.Pixels(16),UiScale.Pixels(16)),Palette.Accent);}
    }
    class ThemePicker:FlowLayoutPanel
    {
        public readonly ThemeTile[] Tiles;
        string selectedId="system";
        public event Action<string> Picked;
        public string SelectedId{get{return selectedId;}}
        public ThemePicker(){AutoSize=false;AutoSizeMode=AutoSizeMode.GrowAndShrink;Dock=DockStyle.Top;WrapContents=true;Margin=Padding.Empty;AccessibleName="테마";AccessibleRole=AccessibleRole.Grouping;Tiles=ThemePalettes.Choices().Select(x=>new ThemeTile(this,x.Key,x.Value)).ToArray();Controls.AddRange(Tiles);SelectTheme("system");}
        int ContentHeight(int width){if(Tiles==null)return UiScale.Pixels(122);int rows=1,x=0;foreach(var tile in Tiles){int w=tile.Width+tile.Margin.Horizontal;if(x>0&&x+w>Math.Max(1,width)){rows++;x=0;}x+=w;}return rows*UiScale.Pixels(122);}
        public override Size GetPreferredSize(Size proposed){int width=proposed.Width>0?proposed.Width:Width;return new Size(width,ContentHeight(width));}
        protected override void OnSizeChanged(EventArgs e){base.OnSizeChanged(e);if(Tiles!=null){int height=ContentHeight(ClientSize.Width);if(Height!=height)Height=height;}}
        public void SelectTheme(string id){selectedId=ThemePalettes.Normalize(id);foreach(var tile in Tiles)tile.SetSelected(tile.Id==selectedId);}
        internal void Pick(ThemeTile tile){SelectTheme(tile.Id);if(Picked!=null)Picked(tile.Id);}
        internal void MoveFocus(ThemeTile tile,int offset){int i=Array.IndexOf(Tiles,tile);int target=(i+offset+Tiles.Length)%Tiles.Length;foreach(var t in Tiles)t.TabStop=false;Tiles[target].TabStop=true;Tiles[target].Focus();}
    }
    class ThemeTile:Control
    {
        readonly ThemePicker owner;
        public readonly string Id;
        bool selected,hover;
        public bool IsSelected {get{return selected;}}
        public ThemeTile(ThemePicker picker,string id,string name){owner=picker;Id=id;Text=name;AccessibleName="테마: "+name;AccessibleRole=AccessibleRole.RadioButton;Size=new Size(UiScale.Pixels(132),UiScale.Pixels(112));Margin=new Padding(0,0,UiScale.Pixels(10),UiScale.Pixels(10));Cursor=Cursors.Hand;SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint|ControlStyles.ResizeRedraw|ControlStyles.Selectable,true);}
        public void SetSelected(bool value){if(selected!=value){selected=value;AccessibilityNotifyClients(AccessibleEvents.StateChange,-1);}TabStop=value;Invalidate();}
        protected override void OnPaint(PaintEventArgs e){var g=e.Graphics;g.Clear(Parent==null?Palette.Surface:Parent.BackColor);g.SmoothingMode=SmoothingMode.AntiAlias;UiDrawing.Round(g,new RectangleF(1,1,Width-3,Height-3),UiScale.Pixels(10),Palette.Current.Inset,selected?Palette.Accent:hover?Palette.Current.ButtonBorder:Palette.Border,UiScale.Factor*(selected?2:1));UiDrawing.Preview(g,new Rectangle(UiScale.Pixels(8),UiScale.Pixels(8),UiScale.Pixels(116),UiScale.Pixels(72)),ThemePalettes.Resolve(Id,AppTheme.SystemPrefersDark(),false),true);TextRenderer.DrawText(g,Text,UiFonts.Get(13),new Rectangle(UiScale.Pixels(8),UiScale.Pixels(85),Width-UiScale.Pixels(16),UiFonts.Get(13).Height*2),Palette.Text,TextFormatFlags.HorizontalCenter|TextFormatFlags.WordBreak|TextFormatFlags.NoPadding);if(selected){var r=new Rectangle(Width-UiScale.Pixels(24),UiScale.Pixels(6),UiScale.Pixels(18),UiScale.Pixels(18));using(var b=new SolidBrush(Palette.Accent))g.FillEllipse(b,r);UiDrawing.Check(g,Rectangle.Inflate(r,-UiScale.Pixels(3),-UiScale.Pixels(3)),Palette.AccentText);}if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-UiScale.Pixels(5),-UiScale.Pixels(5)),Palette.Accent,Palette.Current.Inset);}
        protected override void OnClick(EventArgs e){base.OnClick(e);Focus();owner.Pick(this);}
        protected override bool IsInputKey(Keys data){var key=data&Keys.KeyCode;return key==Keys.Left||key==Keys.Right||key==Keys.Enter||key==Keys.Space||base.IsInputKey(data);}
        protected override void OnKeyDown(KeyEventArgs e){base.OnKeyDown(e);if(e.KeyCode==Keys.Left||e.KeyCode==Keys.Right){owner.MoveFocus(this,e.KeyCode==Keys.Left?-1:1);e.Handled=true;}else if(e.KeyCode==Keys.Enter||e.KeyCode==Keys.Space){owner.Pick(this);e.Handled=true;e.SuppressKeyPress=true;}}
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hover=true;Invalidate();}protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=false;Invalidate();}protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);Invalidate();}
        protected override AccessibleObject CreateAccessibilityInstance(){return new TileAccessibility(this);}
        class TileAccessibility:ControlAccessibleObject
        {
            readonly ThemeTile tile;public TileAccessibility(ThemeTile tile):base(tile){this.tile=tile;}
            public override AccessibleStates State{get{return base.State|AccessibleStates.Selectable|(tile.selected?AccessibleStates.Checked|AccessibleStates.Selected:0);}}
            public override string DefaultAction{get{return "선택";}}public override void DoDefaultAction(){tile.owner.Pick(tile);}
        }
    }
}
