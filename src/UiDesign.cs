using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
namespace MemDoctor
{
    // CSS pixels become point sizes here; UiScale supplies device pixels for geometry.
    static class UiFonts
    {
        static readonly Dictionary<string,Font> cache=new Dictionary<string,Font>();
        static UiFonts(){Application.ApplicationExit+=(s,e)=>{foreach(var f in cache.Values)f.Dispose();cache.Clear();};}
        public static Font Get(float px,bool bold=false,string family="Malgun Gothic"){string key=family+"/"+px+"/"+bold;Font f;if(!cache.TryGetValue(key,out f)){f=new Font(family,px*.75f,bold?FontStyle.Bold:FontStyle.Regular);cache.Add(key,f);}return f;}
    }
    static class UiDrawing
    {
        public static void Round(Graphics g,RectangleF r,float radius,Color fill,Color? edge=null,float weight=1){if(r.Width<=0||r.Height<=0)return;using(var p=Palette.Rounded(r,radius))using(var b=new SolidBrush(fill)){g.FillPath(b,p);if(edge.HasValue)using(var pen=new Pen(edge.Value,weight))g.DrawPath(pen,p);}}
        public static void Preview(Graphics g,Rectangle r,ThemePalette c,bool large)
        {
            var saved=g.Save();using(var clip=Palette.Rounded(r,UiScale.Pixels(6)))g.SetClip(clip,CombineMode.Intersect);using(var b=new SolidBrush(c.Background))g.FillRectangle(b,r);
            int side=UiScale.Pixels(large?24:10),pad=UiScale.Pixels(large?8:5);using(var b=new SolidBrush(c.Sidebar))g.FillRectangle(b,r.X,r.Y,side,r.Height);using(var p=new Pen(c.SidebarLine,UiScale.Factor))g.DrawLine(p,r.X+side,r.Y,r.X+side,r.Bottom);
            int count=large?2:1,gap=UiScale.Pixels(large?6:0),h=Math.Max(1,(r.Height-2*pad-(count-1)*gap)/count);
            for(int i=0;i<count;i++){var card=new Rectangle(r.X+side+pad,r.Y+pad+i*(h+gap),Math.Max(1,r.Width-side-2*pad),h);Round(g,card,UiScale.Pixels(large?4:3),c.Surface);int inset=UiScale.Pixels(large?6:2),bar=Math.Max(1,card.Width-2*inset),thick=UiScale.Pixels(large?3:2);using(var b=new SolidBrush(c.Accent))g.FillRectangle(b,card.X+inset,card.Y+inset,bar*.7f,thick);using(var b=new SolidBrush(c.Warn))g.FillRectangle(b,card.X+inset,card.Bottom-inset-thick,bar*.4f,thick);}
            g.Restore(saved);using(var pen=new Pen(c.Border,UiScale.Factor))using(var path=Palette.Rounded(r,UiScale.Pixels(6)))g.DrawPath(pen,path);
        }
        public static void Check(Graphics g,Rectangle r,Color color){using(var p=new Pen(color,UiScale.Factor*2)){g.DrawLines(p,new[]{new PointF(r.Left+r.Width*.15f,r.Top+r.Height*.5f),new PointF(r.Left+r.Width*.4f,r.Bottom-r.Height*.15f),new PointF(r.Right-r.Width*.12f,r.Top+r.Height*.14f)});}}
    }
    class UiSearchBox:Panel
    {
        public readonly TextBox Input=new TextBox{BorderStyle=BorderStyle.None,Font=UiFonts.Get(13)};
        readonly Label cue=new Label{Text="이름이나 경로 검색",AutoSize=false,Font=UiFonts.Get(13)};
        public UiSearchBox(){DoubleBuffered=true;ResizeRedraw=true;Size=new Size(UiScale.Pixels(320),UiScale.Pixels(36));BackColor=Palette.Surface;Controls.Add(Input);Controls.Add(cue);cue.Click+=(s,e)=>Input.Focus();Input.TextChanged+=(s,e)=>cue.Visible=Input.TextLength==0;Resize+=(s,e)=>Arrange();Arrange();}
        void Arrange(){int left=UiScale.Pixels(38),height=Math.Max(Input.Font.Height,UiScale.LineHeight(Input.Font));Input.SetBounds(left,(Height-height)/2,Math.Max(1,Width-left-UiScale.Pixels(12)),height);cue.Bounds=Input.Bounds;cue.Visible=Input.TextLength==0;cue.BringToFront();}
        protected override void OnPaintBackground(PaintEventArgs e){e.Graphics.Clear(Parent==null?Palette.Background:Parent.BackColor);e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;UiDrawing.Round(e.Graphics,new RectangleF(.5f,.5f,Width-1,Height-1),UiScale.Pixels(8),Palette.Surface,Palette.Border,UiScale.Factor);Input.BackColor=cue.BackColor=Palette.Surface;cue.ForeColor=Palette.Current.Faint;Input.ForeColor=Palette.Text;float k=UiScale.Factor;using(var p=new Pen(Palette.Current.Faint,1.5f*k)){e.Graphics.DrawEllipse(p,12*k,10*k,12*k,12*k);e.Graphics.DrawLine(p,22*k,20*k,27*k,25*k);}}
    }
}
