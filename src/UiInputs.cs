using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace MemDoctor
{
    class UiToggle : UiCheckBox
    {
        public UiToggle(){AutoSize=false;Size=new Size(UiScale.Pixels(46),UiScale.Pixels(30));AccessibleRole=AccessibleRole.CheckButton;}
        public static void Draw(Graphics g,Rectangle rect,bool on,bool enabled)
        {
            var track=new RectangleF(rect.X,rect.Y,rect.Width,rect.Height);
            using(var path=Palette.Rounded(track,rect.Height/2f))using(var b=new SolidBrush(enabled?(on?Palette.Accent:Palette.Muted):Palette.Surface))using(var edge=new Pen(Palette.Muted,UiScale.Factor)){g.FillPath(b,path);if(!enabled)g.DrawPath(edge,path);} // 못 바꾸는 상태는 테두리만
            int pad=UiScale.Pixels(3),d=Math.Max(1,rect.Height-pad*2);
            using(var b=new SolidBrush(enabled?(on?Palette.AccentText:Palette.Surface):Palette.Muted))g.FillEllipse(b,on?rect.Right-pad-d:rect.Left+pad,rect.Top+pad,d,d);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent==null?Palette.Background:Parent.BackColor);e.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Draw(e.Graphics,new Rectangle(Width-UiScale.Pixels(40)-1,(Height-UiScale.Pixels(24))/2,UiScale.Pixels(40),UiScale.Pixels(24)),Checked,Enabled);
            if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(e.Graphics,Rectangle.Inflate(ClientRectangle,-2,-2));
        }
    }

    // A themed numeric editor: keyboard input, up/down keys, wheel and explicit step buttons.
    class UiNumber : UserControl
    {
        readonly TextBox input=new TextBox {BorderStyle=BorderStyle.None,TextAlign=HorizontalAlignment.Right};
        readonly StepButton up=new StepButton(true),down=new StepButton(false);
        decimal current,minimum,maximum=100;bool syncing;
        public event EventHandler ValueChanged;
        public decimal Minimum {get{return minimum;}set{minimum=value;Value=current;}}
        public decimal Maximum {get{return maximum;}set{maximum=value;Value=current;}}
        public decimal Value {get{return current;}set{decimal next=Math.Max(minimum,Math.Min(maximum,value));bool changed=next!=current;current=next;syncing=true;input.Text=current.ToString("0",CultureInfo.CurrentCulture);syncing=false;if(changed&&ValueChanged!=null)ValueChanged(this,EventArgs.Empty);}}
        public UiNumber()
        {
            DoubleBuffered=true;Size=new Size(UiScale.Pixels(110),UiScale.Pixels(30));MinimumSize=Size;Controls.Add(input);Controls.Add(up);Controls.Add(down);
            up.Click+=(s,e)=>Value++;down.Click+=(s,e)=>Value--;
            input.TextChanged+=(s,e)=>{decimal n;if(!syncing&&decimal.TryParse(input.Text,out n)&&n>=minimum&&n<=maximum){bool changed=n!=current;current=n;if(changed&&ValueChanged!=null)ValueChanged(this,EventArgs.Empty);}};
            input.Validating+=(s,e)=>Value=current;
            input.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Up||e.KeyCode==Keys.Down){Value+=e.KeyCode==Keys.Up?1:-1;e.Handled=true;e.SuppressKeyPress=true;}};
            input.KeyPress+=(s,e)=>{if(!char.IsControl(e.KeyChar)&&!char.IsDigit(e.KeyChar))e.Handled=true;};
            input.MouseWheel+=(s,e)=>{if(input.Focused)Value+=Math.Sign(e.Delta);};
            input.Text="0";AccessibleRole=AccessibleRole.SpinButton;
        }
        protected override void OnLayout(LayoutEventArgs e){base.OnLayout(e);if(input==null)return;int w=UiScale.Pixels(24);input.SetBounds(UiScale.Pixels(8),(Height-input.PreferredHeight)/2,Math.Max(1,Width-w-UiScale.Pixels(14)),input.PreferredHeight);up.SetBounds(Width-w-1,1,w,Height/2);down.SetBounds(Width-w-1,Height/2,w,Height-Height/2-1);}
        protected override void OnPaint(PaintEventArgs e){base.OnPaint(e);using(var b=new SolidBrush(Palette.Input))e.Graphics.FillRectangle(b,ClientRectangle);using(var p=new Pen(ContainsFocus?Palette.Accent:Palette.Border))e.Graphics.DrawRectangle(p,0,0,Width-1,Height-1);}
        class StepButton : Control
        {
            readonly bool increase;bool hover;
            public StepButton(bool increase){this.increase=increase;DoubleBuffered=true;Cursor=Cursors.Hand;TabStop=false;AccessibleName=increase?"값 증가":"값 감소";}
            protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hover=true;Invalidate();}protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=false;Invalidate();}
            protected override void OnPaint(PaintEventArgs e){e.Graphics.Clear(hover?Palette.Hover:Palette.Input);float x=Width/2f,y=Height/2f,d=increase?1:-1;using(var p=new Pen(Enabled?Palette.Text:Palette.Muted,UiScale.Factor))e.Graphics.DrawLines(p,new[]{new PointF(x-3,y+d*2),new PointF(x,y-d*1),new PointF(x+3,y+d*2)});}
        }
    }
}
