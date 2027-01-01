using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
namespace MemDoctor
{
    class UiSurface : Panel
    {
        public Func<Color> FillColor=()=>Palette.Surface, EdgeColor=()=>Palette.Border;
        public int Corner=12;
        public UiSurface(){DoubleBuffered=true;ResizeRedraw=true;AutoSizeMode=AutoSizeMode.GrowAndShrink;Padding=new Padding(UiScale.Pixels(16));BackColor=Palette.Surface;}
        protected override void OnPaintBackground(PaintEventArgs e){e.Graphics.Clear(Parent==null?Palette.Background:Parent.BackColor);e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;using(var path=Palette.Rounded(new RectangleF(1,1,Math.Max(1,Width-3),Math.Max(1,Height-3)),UiScale.Pixels(Corner)))using(var b=new SolidBrush(FillColor()))using(var p=new Pen(EdgeColor(),UiScale.Factor)){e.Graphics.FillPath(b,path);e.Graphics.DrawPath(p,path);}}
    }
    class ChoiceBar : FlowLayoutPanel
    {
        public readonly List<UiButton> Buttons=new List<UiButton>();
        int selected;
        public event Action<int> Changed;
        public int SelectedIndex {get{return selected;}set{if(selected==value)return;selected=value;RefreshButtons();if(Changed!=null)Changed(value);}}
        public ChoiceBar(params string[] titles){AutoSize=true;WrapContents=false;Padding=new Padding(UiScale.Pixels(3));Margin=Padding.Empty;BackColor=Palette.Current.Segment;foreach(string title in titles){int i=Buttons.Count;var button=new UiButton{Text=title,AutoSize=true,IsSegment=true,DesignHeight=30,Font=UiFonts.Get(12),MinimumSize=Size.Empty,Margin=new Padding(0,0,UiScale.Pixels(2),0)};button.Click+=(s,e)=>SelectedIndex=i;Buttons.Add(button);Controls.Add(button);}RefreshButtons();}
        protected override void OnPaintBackground(PaintEventArgs e){e.Graphics.Clear(Parent==null?Palette.Surface:Parent.BackColor);e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;UiDrawing.Round(e.Graphics,ClientRectangle,UiScale.Pixels(8),Palette.Current.Segment);}
        void RefreshButtons(){for(int i=0;i<Buttons.Count;i++){Buttons[i].SegmentSelected=i==selected;Buttons[i].Invalidate();}}
    }
    class UiPaletteButton : UiButton
    {
        public UiPaletteButton(){Text="";AccessibleName="테마 바꾸기";}
        protected override void OnPaint(PaintEventArgs e){var g=e.Graphics;g.Clear(Parent==null?Palette.Surface:Parent.BackColor);g.SmoothingMode=SmoothingMode.AntiAlias;if(ClientRectangle.Contains(PointToClient(Cursor.Position)))UiDrawing.Round(g,new RectangleF(0,0,Width-1,Height-1),UiScale.Pixels(6),Palette.Blend(BackColor,Palette.Text,.06f));if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-2,-2));float k=UiScale.Factor*.85f,x=Width/2f-10*k,y=Height/2f-10*k;using(var path=new GraphicsPath()){path.AddArc(x,y,20*k,20*k,60,300);path.AddBezier(x+15*k,y+18.66f*k,x+9*k,y+14*k,x+16*k,y+12*k,x+17*k,y+14*k);path.CloseFigure();using(var p=new Pen(Palette.Muted,1.5f*k))g.DrawPath(p,path);}using(var b=new SolidBrush(Palette.Muted))foreach(var point in new[]{new PointF(5,10),new PointF(8,5),new PointF(14,5),new PointF(17,10)})g.FillEllipse(b,x+(point.X-1)*k,y+(point.Y-1)*k,2*k,2*k);}
    }
}
