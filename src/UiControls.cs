using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace MemDoctor
{
    static class UiChecks
    {
        public static void Draw(Graphics g,Rectangle box,bool check,bool enabled,bool focused)
        {
            var smoothing=g.SmoothingMode;g.SmoothingMode=SmoothingMode.AntiAlias;
            Color fill=enabled?(check?Palette.Accent:Palette.Input):Palette.Stripe;
            using(var path=Palette.Rounded(new RectangleF(box.X,box.Y,box.Width-1,box.Height-1),UiScale.Pixels(3)))
            using(var b=new SolidBrush(fill))using(var p=new Pen(enabled?(check?Palette.Accent:Palette.Muted):Palette.Border,UiScale.Factor))
            {g.FillPath(b,path);g.DrawPath(p,path);}
            if(check)using(var p=new Pen(enabled?Palette.AccentText:Palette.Muted,Math.Max(1,UiScale.Factor*1.5f)))
            {p.StartCap=p.EndCap=LineCap.Round;g.DrawLines(p,new[]{new PointF(box.X+box.Width*.23f,box.Y+box.Height*.51f),new PointF(box.X+box.Width*.43f,box.Y+box.Height*.71f),new PointF(box.X+box.Width*.77f,box.Y+box.Height*.28f)});}
            g.SmoothingMode=smoothing;
            if(focused)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(box,UiScale.Pixels(2),UiScale.Pixels(2)),Palette.Text,Palette.Surface);
        }
    }

    class UiCheckBox : CheckBox
    {
        public UiCheckBox(){FlatStyle=FlatStyle.Flat;SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);}
        public override Size GetPreferredSize(Size proposed){var text=TextRenderer.MeasureText(Text,Font);return new Size(text.Width+UiScale.Pixels(25),Math.Max(text.Height+UiScale.Pixels(6),UiScale.Pixels(22)));}
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent==null?Palette.Background:Parent.BackColor);int size=UiScale.Pixels(12);var box=new Rectangle(UiScale.Pixels(2),(Height-size)/2,size,size);
            UiChecks.Draw(e.Graphics,box,Checked,Enabled,false);
            var rect=new Rectangle(UiScale.Pixels(23),0,Math.Max(0,Width-UiScale.Pixels(23)),Height);TextRenderer.DrawText(e.Graphics,Text,Font,rect,Enabled?Palette.Text:Palette.Muted,TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
            if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(e.Graphics,rect,Palette.Text,BackColor);
        }
        protected override void OnGotFocus(EventArgs e){base.OnGotFocus(e);Invalidate();}
        protected override void OnLostFocus(EventArgs e){base.OnLostFocus(e);Invalidate();}
        protected override void WndProc(ref Message m)
        {
            // Native button WM_PRINT would otherwise paint the system checkbox in captures.
            if((m.Msg==0x317||m.Msg==0x318)&&m.WParam!=IntPtr.Zero)
            {using(var g=Graphics.FromHdc(m.WParam))OnPaint(new PaintEventArgs(g,ClientRectangle));return;}
            base.WndProc(ref m);
        }
    }

    class UiComboBox : ComboBox
    {
        public UiComboBox(){DrawMode=DrawMode.OwnerDrawFixed;FlatStyle=FlatStyle.Flat;ItemHeight=UiScale.LineHeight(Font)+UiScale.Pixels(4);DrawItem+=(s,e)=>{using(var b=new SolidBrush((e.State&DrawItemState.Selected)!=0?Palette.Selection:Palette.Input))e.Graphics.FillRectangle(b,e.Bounds);if(e.Index>=0)TextRenderer.DrawText(e.Graphics,GetItemText(Items[e.Index]),Font,Rectangle.Inflate(e.Bounds,-UiScale.Pixels(5),0),Palette.Text,TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);};}
        protected override void OnFontChanged(EventArgs e){base.OnFontChanged(e);ItemHeight=UiScale.LineHeight(Font)+UiScale.Pixels(4);}
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if((m.Msg==0xf||m.Msg==0x318||m.Msg==0x317)&&IsHandleCreated)
            {
                using(var g=(m.Msg==0x318||m.Msg==0x317)&&m.WParam!=IntPtr.Zero?Graphics.FromHdc(m.WParam):Graphics.FromHwnd(Handle))
                {
                    using(var b=new SolidBrush(Palette.Input))g.FillRectangle(b,ClientRectangle);
                    using(var p=new Pen(Focused?Palette.Accent:Palette.Border))g.DrawRectangle(p,0,0,Math.Max(0,Width-1),Math.Max(0,Height-1));
                    var r=new Rectangle(UiScale.Pixels(7),0,Math.Max(1,Width-UiScale.Pixels(30)),Height);
                    TextRenderer.DrawText(g,Text,Font,r,Enabled?Palette.Text:Palette.Muted,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding);
                    float x=Width-UiScale.Pixels(13),y=Height/2f;
                    using(var p=new Pen(Enabled?Palette.Text:Palette.Muted,UiScale.Factor))g.DrawLines(p,new[]{new PointF(x-4,y-2),new PointF(x,y+2),new PointF(x+4,y-2)});
                }
            }
        }
    }

    class UiButton : Button
    {
        bool hover,down;
        public bool SegmentSelected,IsSegment,ChipStyle,Primary;
        public int DesignHeight;
        public UiButton(){SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;MinimumSize=new Size(0,UiScale.Pixels(30));Padding=new Padding(UiScale.Pixels(12),UiScale.Pixels(4),UiScale.Pixels(12),UiScale.Pixels(4));UseVisualStyleBackColor=false;}
        public override Size GetPreferredSize(Size proposedSize){var size=TextRenderer.MeasureText(Text,Font);return new Size(size.Width+UiScale.Pixels(26),DesignHeight>0?UiScale.Pixels(DesignHeight):Math.Max(UiScale.Pixels(30),size.Height+UiScale.Pixels(12)));}
        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;g.Clear(Parent==null?Palette.Background:Parent.BackColor);g.SmoothingMode=SmoothingMode.AntiAlias;
            bool danger=Text.Contains("항목 종료")||Text.Contains("항목 삭제")||Text=="삭제"||Text=="다시 시작하기…";
            bool primary=!IsSegment&&(Primary||Text=="스캔"||Text=="선택한 정리 실행"||Text.StartsWith("선택 항목 정리")||Text=="관리자로 다시 실행"||Text=="드라이버 후보 찾기");
            var c=Palette.Current;Color fill=IsSegment?(SegmentSelected?c.SegmentOn:c.Segment):danger?c.BadSoft:primary?c.Accent:ChipStyle?c.Chip:c.Button,ink=primary?c.AccentText:danger?(Palette.HighContrast?c.BadText:c.BadBadgeText):c.Text,edge=danger?c.BadBorder:primary?c.Accent:c.ButtonBorder;
            if(!Enabled){fill=Palette.Stripe;ink=Palette.Muted;edge=Palette.Border;}else if(down)fill=Palette.Blend(fill,Palette.Text,0.15f);else if(hover)fill=primary?Palette.Blend(fill,Palette.AccentText,0.12f):Palette.Hover;
            using(var path=Palette.Rounded(new RectangleF(1,1,Math.Max(1,Width-3),Math.Max(1,Height-3)),UiScale.Pixels(6)))using(var b=new SolidBrush(fill))using(var p=new Pen(edge,UiScale.Factor)){g.FillPath(b,path);if(!IsSegment)g.DrawPath(p,path);}
            TextRenderer.DrawText(g,Text,Font,ClientRectangle,ink,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
            if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-UiScale.Pixels(4),-UiScale.Pixels(4)),ink,fill);
        }
        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hover=true;Invalidate();}protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=false;down=false;Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);down=e.Button==MouseButtons.Left;Invalidate();}protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);down=false;Invalidate();}
        protected override void OnKeyDown(KeyEventArgs e){base.OnKeyDown(e);if(e.KeyCode==Keys.Space){down=true;Invalidate();}}protected override void OnKeyUp(KeyEventArgs e){base.OnKeyUp(e);down=false;Invalidate();}
        protected override void OnEnabledChanged(EventArgs e){base.OnEnabledChanged(e);Invalidate();}
    }

    class UiDisclosure : TableLayoutPanel, IFlow
    {
        readonly UiButton toggle;
        readonly Control content;
        bool expanded;
        public bool Expanded {get{return expanded;}set{if(expanded==value)return;expanded=value;content.Visible=value;RowStyles[1].Height=value?UiScale.Pixels(150):0;toggle.Text=(value?"▾ ":"▸ ")+Caption;PerformLayout();UiFlow.Reflow(this);}}
        public int HeightFor(int width){return toggle.GetPreferredSize(Size.Empty).Height+toggle.Margin.Vertical+(expanded?UiScale.Pixels(150):0);}
        public string Caption;
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // Hidden RichEdit controls need a native handle to raise text-change notifications.
            if(content!=null&&!content.IsDisposed)AppTheme.ApplyControlTheme(content.Handle,Palette.Dark);
        }
        public UiDisclosure(string caption,Control content)
        {
            Caption=caption;this.content=content;Dock=DockStyle.Top;AutoSize=true;ColumnCount=1;RowCount=2;ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));RowStyles.Add(new RowStyle(SizeType.AutoSize));RowStyles.Add(new RowStyle(SizeType.Absolute,0));
            toggle=new UiButton {Text="▸ "+caption,AutoSize=true,Anchor=AnchorStyles.Left};toggle.Click+=(s,e)=>Expanded=!Expanded;Controls.Add(toggle,0,0);content.Dock=DockStyle.Fill;content.Visible=false;Controls.Add(content,0,1);content.TextChanged+=(s,e)=>{if(!string.IsNullOrEmpty(content.Text))Expanded=true;};
        }
    }

    class UiListView : ListView
    {
        readonly ImageList spacer=new ImageList();
        readonly Dictionary<int,int> hidden=new Dictionary<int,int>();
        public readonly Dictionary<int,int> ColumnCaps=new Dictionary<int,int>();
        public Func<object,int,double> BarRatio;
        public Func<ListViewItem,int,int> CellSeverity;
        public Func<ListViewItem,int,string> CellTip;
        public Func<ListViewItem,int> RowDot;
        public Func<ListViewItem,int,Tuple<string,int>> CellBadge;
        readonly ToolTip cellTooltip=new ToolTip {AutoPopDelay=15000};
        string shownCellTip;
        public int PercentageColumn=-1,SortColumn=-1,InlineBarColumn=-1;
        public bool DesignRows;
        // Empty viewport space belongs after the final column, not inside a data column.
        public bool FillLastColumn=false;
        public Func<ListViewItem,int,Font> CellFont;
        public Func<ListViewItem,int,Color?> CellInk;
        public void SetRowPadding(int pixels){if(SmallImageList!=null)SmallImageList.ImageSize=new Size(SmallImageList.ImageSize.Width,Font.Height+UiScale.Pixels(pixels*2));}
        public bool SortDescending=true;
        public int IconColumn=0;
        int hover=-1;
        protected int HoverIndex {get{return hover;}}
        bool fillPending,filling;
        public int RowHeight {get{return Math.Max(Font.Height+UiScale.Pixels(6),(SmallImageList==null?0:SmallImageList.ImageSize.Height)+2);}}
        public UiListView()
        {
            DoubleBuffered=true;OwnerDraw=true;ShowItemToolTips=true;View=View.Details;FullRowSelect=true;HideSelection=false;
            spacer.ImageSize=new Size(UiScale.Pixels(16),UiScale.Pixels(22));SmallImageList=spacer;
            DrawColumnHeader+=Header;DrawItem+=(s,e)=>{if(View!=View.Details)e.DrawDefault=true;};DrawSubItem+=Cell;
            MouseMove+=(s,e)=>{var hit=GetItemAt(e.X,e.Y);int next=hit==null?-1:hit.Index;if(next!=hover){int old=hover;hover=next;if(old>=0&&old<Items.Count)Invalidate(Items[old].Bounds);if(hover>=0)Invalidate(Items[hover].Bounds);}};
            MouseLeave+=(s,e)=>{hover=-1;Invalidate();};ColumnClick+=(s,e)=>Invalidate();
            ColumnWidthChanging+=(s,e)=>{if(hidden.ContainsKey(e.ColumnIndex)){e.NewWidth=0;e.Cancel=true;}};
            Resize+=(s,e)=>QueueFill();ColumnWidthChanged+=(s,e)=>QueueFill();
        }
        protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);AppTheme.ApplyControlTheme(Handle,Palette.Dark);QueueFill();}
        void QueueFill()
        {
            if(!FillLastColumn||fillPending||filling||!IsHandleCreated||IsDisposed||Disposing)return;fillPending=true;
            BeginInvoke((Action)(()=>
            {
                fillPending=false;if(!FillLastColumn||IsDisposed||Disposing||!IsHandleCreated)return;
                var visible=Columns.Cast<ColumnHeader>().Where(c=>!ColumnHidden(c.Index)&&c.Width>0).ToArray();
                if(visible.Length==0)return;int gap=ClientSize.Width-visible.Sum(c=>c.Width);
                if(gap<=0)return;
                filling=true;try{visible[visible.Length-1].Width+=gap;}finally{filling=false;}
            }));
        }
        public bool ColumnHidden(int column){return hidden.ContainsKey(column);}
        public void SetColumnVisible(int column,bool visible)
        {
            if(column<0||column>=Columns.Count)return;
            if(!visible&&!hidden.ContainsKey(column)){hidden[column]=Columns[column].Width;Columns[column].Width=0;}
            else if(visible&&hidden.ContainsKey(column)){int width=hidden[column];hidden.Remove(column);Columns[column].Width=width;}
        }
        void Header(object sender,DrawListViewColumnHeaderEventArgs e)
        {
            using(var b=new SolidBrush(DesignRows?Palette.Surface:Palette.Stripe))e.Graphics.FillRectangle(b,e.Bounds);
            var sorter=ListViewItemSorter as RowSorter;int column=sorter==null?SortColumn:sorter.Column;bool desc=sorter==null?SortDescending:sorter.Descending;
            string text=e.Header.Text+(column==e.ColumnIndex?(desc?" ▼":" ▲"):"");var rect=Rectangle.Inflate(e.Bounds,-UiScale.Pixels(7),0);
            TextRenderer.DrawText(e.Graphics,text,Font,rect,Palette.Muted,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding|(e.Header.TextAlign==HorizontalAlignment.Right?TextFormatFlags.Right:TextFormatFlags.Left));
            using(var p=new Pen(Palette.Border))e.Graphics.DrawLine(p,e.Bounds.Left,e.Bounds.Bottom-1,e.Bounds.Right,e.Bounds.Bottom-1);
        }
        void Cell(object sender,DrawListViewSubItemEventArgs e)
        {
            if(ColumnHidden(e.ColumnIndex))return;bool selected=e.Item.Selected;Color background=selected?Palette.Selection:e.ItemIndex==hover?Palette.Hover:DesignRows?Palette.Surface:e.ItemIndex%2==0?Palette.Surface:Palette.Stripe;
            int severity=CellSeverity==null?0:CellSeverity(e.Item,e.ColumnIndex);if(severity>0&&!DesignRows&&!selected)background=Palette.Blend(background,Palette.ForLevel(severity),selected?0.12f:0.14f);
            using(var b=new SolidBrush(background))e.Graphics.FillRectangle(b,e.Bounds);
            double ratio=0;if(BarRatio!=null)ratio=BarRatio(e.Item.Tag,e.ColumnIndex);else if(e.ColumnIndex==PercentageColumn)double.TryParse(e.SubItem.Text.TrimEnd('%'),out ratio);
            if(DesignRows)using(var rowLine=new Pen(Palette.Current.RowLine,UiScale.Factor))e.Graphics.DrawLine(rowLine,e.Bounds.Left,e.Bounds.Bottom-1,e.Bounds.Right,e.Bounds.Bottom-1);
            if(e.ColumnIndex==InlineBarColumn){var cell=Rectangle.Inflate(e.Bounds,-UiScale.Pixels(8),0);int number=UiScale.Pixels(58);TextRenderer.DrawText(e.Graphics,e.SubItem.Text,UiFonts.Get(13,false,"Consolas"),new Rectangle(cell.Left,cell.Top,number,cell.Height),Palette.Text,TextFormatFlags.Right|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);var track=new Rectangle(cell.Left+number+UiScale.Pixels(8),cell.Top+(cell.Height-UiScale.Pixels(6))/2,Math.Max(1,cell.Width-number-UiScale.Pixels(8)),UiScale.Pixels(6));e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;UiDrawing.Round(e.Graphics,track,UiScale.Pixels(3),Palette.Current.Chip);if(ratio>0)UiDrawing.Round(e.Graphics,new RectangleF(track.X,track.Y,Math.Max(1,(float)(track.Width*Math.Min(100,ratio)/100)),track.Height),Math.Min(UiScale.Pixels(3),(float)(track.Width*Math.Min(100,ratio)/200)),Palette.Accent);return;}
            if(ratio>0){var bar=Rectangle.Inflate(e.Bounds,-UiScale.Pixels(3),-UiScale.Pixels(4));if(BarRatio!=null){bar.Y=e.Bounds.Bottom-UiScale.Pixels(4);bar.Height=UiScale.Pixels(3);}bar.Width=(int)(bar.Width*Math.Min(100,ratio)/100);using(var b=new SolidBrush(Palette.Blend(background,Palette.Accent,0.45f)))e.Graphics.FillRectangle(b,bar);}
            if(CellBadge!=null){var badge=CellBadge(e.Item,e.ColumnIndex);if(badge!=null&&badge.Item2>0){var c=Palette.Current;var rect=Rectangle.Inflate(e.Bounds,-UiScale.Pixels(6),-UiScale.Pixels(4));int w=Math.Min(rect.Width,TextRenderer.MeasureText(badge.Item1,Font).Width+UiScale.Pixels(16));rect.Width=w;using(var path=Palette.Rounded(rect,UiScale.Pixels(10)))using(var b=new SolidBrush(badge.Item2==2?c.WarnBadge:c.InfoSoft))e.Graphics.FillPath(b,path);TextRenderer.DrawText(e.Graphics,badge.Item1,Font,rect,badge.Item2==2?c.WarnBadgeText:c.InfoSoftText,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);return;}}
            if(DrawCustomCell(e))return;
            var r=Rectangle.Inflate(e.Bounds,-UiScale.Pixels(7),0);
            if(e.ColumnIndex==0)
            {
                if(CheckBoxes){var box=new Rectangle(r.Left,e.Bounds.Top+(e.Bounds.Height-UiScale.Pixels(12))/2,UiScale.Pixels(12),UiScale.Pixels(12));UiChecks.Draw(e.Graphics,box,e.Item.Checked,Enabled,e.Item.Focused&&Focused&&ShowFocusCues);r.X+=UiScale.Pixels(20);r.Width-=UiScale.Pixels(20);}
            }
            if(e.ColumnIndex==0&&RowDot!=null){int dot=RowDot(e.Item);if(dot>0){using(var brush=new SolidBrush(dot==2?Palette.Warn:Palette.Accent))e.Graphics.FillEllipse(brush,r.X,e.Bounds.Top+e.Bounds.Height/2-UiScale.Pixels(3),UiScale.Pixels(6),UiScale.Pixels(6));}r.X+=UiScale.Pixels(12);r.Width-=UiScale.Pixels(12);}
            if(e.ColumnIndex==IconColumn&&SmallImageList!=null&&SmallImageList.Images.Count>0){int i=e.Item.ImageIndex;if(!string.IsNullOrEmpty(e.Item.ImageKey))i=SmallImageList.Images.IndexOfKey(e.Item.ImageKey);if(i>=0){e.Graphics.DrawImage(SmallImageList.Images[i],new Rectangle(r.Left,e.Bounds.Top+(e.Bounds.Height-UiScale.Pixels(16))/2,UiScale.Pixels(16),UiScale.Pixels(16)));r.X+=UiScale.Pixels(20);r.Width-=UiScale.Pixels(20);}}
            Color ink=UiTheme.Ink(e.SubItem.ForeColor);if(severity>0&&ink!=Palette.Bad)ink=severity>=2?Palette.Current.BadText:Palette.Current.WarnText;if(!Enabled)ink=Palette.Muted;
            if(CellInk!=null){var custom=CellInk(e.Item,e.ColumnIndex);if(custom.HasValue)ink=custom.Value;}
            TextRenderer.DrawText(e.Graphics,e.SubItem.Text,CellFont==null?Font:CellFont(e.Item,e.ColumnIndex)??Font,r,ink,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding|(Columns[e.ColumnIndex].TextAlign==HorizontalAlignment.Right?TextFormatFlags.Right:TextFormatFlags.Left));
        }
        protected virtual bool DrawCustomCell(DrawListViewSubItemEventArgs e){return false;}
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);if(CellTip==null)return;var hit=HitTest(e.Location);string text=hit.Item==null||hit.SubItem==null?null:CellTip(hit.Item,hit.Item.SubItems.IndexOf(hit.SubItem));
            if(text==shownCellTip)return;shownCellTip=text;cellTooltip.Hide(this);if(!string.IsNullOrEmpty(text))cellTooltip.Show(text,this,e.X+UiScale.Pixels(12),e.Y+UiScale.Pixels(18),15000);
        }
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);shownCellTip=null;cellTooltip.Hide(this);}
        protected override void Dispose(bool disposing){base.Dispose(disposing);if(disposing){spacer.Dispose();cellTooltip.Dispose();}}
    }
}
