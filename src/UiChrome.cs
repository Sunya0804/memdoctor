using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MemDoctor
{
    // Paint only native chrome; Windows continues to handle scrolling, hit testing and input.
    class UiChrome : NativeWindow
    {
        [StructLayout(LayoutKind.Sequential)] struct Rect {public int Left,Top,Right,Bottom;}
        [StructLayout(LayoutKind.Sequential)] struct ScrollInfo {public uint cbSize,mask;public int min,max;public uint page;public int pos,track;}
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h,int m,IntPtr w,IntPtr l);
        [DllImport("user32.dll",EntryPoint="SendMessageW")] static extern IntPtr HeaderRect(IntPtr h,int m,IntPtr w,out Rect r);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h,out Rect r);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out Rect r);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h,ref Point p);
        [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int Style(IntPtr h,int index);
        [DllImport("user32.dll")] static extern IntPtr GetWindowDC(IntPtr h);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h,IntPtr dc);
        [DllImport("user32.dll")] static extern bool GetScrollInfo(IntPtr h,int bar,ref ScrollInfo info);
        static readonly Dictionary<Control,UiChrome> windows=new Dictionary<Control,UiChrome>();
        readonly Control owner;readonly bool header;UiChrome child;bool painting;
        UiChrome(Control owner,IntPtr handle,bool header){this.owner=owner;this.header=header;AssignHandle(handle);}
        public static void Apply(Control c)
        {
            if(!c.IsHandleCreated)return;UiChrome window;
            if(!windows.TryGetValue(c,out window)||window.Handle!=c.Handle)
            {
                if(window!=null)window.Detach();window=new UiChrome(c,c.Handle,false);windows[c]=window;c.Disposed+=(s,e)=>{UiChrome old;if(windows.TryGetValue(c,out old)){old.Detach();windows.Remove(c);}};
            }
            var list=c as ListView;if(list!=null){IntPtr handle=SendMessage(c.Handle,0x101f,IntPtr.Zero,IntPtr.Zero);if(handle!=IntPtr.Zero&&(window.child==null||window.child.Handle!=handle)){if(window.child!=null)window.child.Detach();window.child=new UiChrome(c,handle,true);}}
            window.PaintChrome();if(window.child!=null)window.child.PaintChrome();
        }
        void Detach(){if(child!=null)child.Detach();if(Handle!=IntPtr.Zero)ReleaseHandle();}
        protected override void WndProc(ref Message m)
        {
            if(header&&m.Msg==0x14&&Palette.Dark&&!Palette.HighContrast&&m.WParam!=IntPtr.Zero)
            {
                Rect r;GetClientRect(Handle,out r);
                using(var g=Graphics.FromHdc(m.WParam))using(var b=new SolidBrush(Palette.Stripe))g.FillRectangle(b,0,0,r.Right,r.Bottom);
                m.Result=(IntPtr)1;return;
            }
            base.WndProc(ref m);if(m.Msg==0x317||m.Msg==0x318)PaintChrome(m.WParam);else if(m.Msg==0xf||m.Msg==0x85||m.Msg==0x114||m.Msg==0x115)PaintChrome();
        }
        void PaintChrome(IntPtr target=default(IntPtr))
        {
            if(painting||Handle==IntPtr.Zero||owner.IsDisposed||!Palette.Dark||Palette.HighContrast)return;painting=true;
            try
            {
                if(header){Rect rect;GetClientRect(Handle,out rect);var list=(ListView)owner;int last=-1;for(int i=0;i<list.Columns.Count;i++)if(list.Columns[i].Width>0)last=i;int right=0;if(last>=0){Rect r;HeaderRect(Handle,0x1207,(IntPtr)last,out r);right=r.Right;}using(var g=target==IntPtr.Zero?Graphics.FromHwnd(Handle):Graphics.FromHdc(target))using(var b=new SolidBrush(Palette.Stripe))g.FillRectangle(b,Math.Max(0,right),0,Math.Max(0,rect.Right-right),rect.Bottom);return;}
                int style=Style(Handle,-16);if((style&0x300000)==0)return;
                Rect window,client;GetWindowRect(Handle,out window);GetClientRect(Handle,out client);var origin=Point.Empty;ClientToScreen(Handle,ref origin);int x=origin.X-window.Left,y=origin.Y-window.Top;
                IntPtr dc=target==IntPtr.Zero?GetWindowDC(Handle):target;if(dc==IntPtr.Zero)return;
                try{using(var g=Graphics.FromHdc(dc))
                {
                    if((style&0x200000)!=0)DrawScroll(g,new Rectangle(x+client.Right,y,Math.Max(1,window.Right-window.Left-x-client.Right),client.Bottom),true);
                    if((style&0x100000)!=0)DrawScroll(g,new Rectangle(x,y+client.Bottom,client.Right,Math.Max(1,window.Bottom-window.Top-y-client.Bottom)),false);
                }}finally{if(target==IntPtr.Zero)ReleaseDC(Handle,dc);}
            }
            catch(ExternalException){}finally{painting=false;}
        }
        void DrawScroll(Graphics g,Rectangle rect,bool vertical)
        {
            using(var b=new SolidBrush(Palette.Background))g.FillRectangle(b,rect);int thickness=vertical?rect.Width:rect.Height,length=vertical?rect.Height:rect.Width;if(length<=thickness*2)return;
            var info=new ScrollInfo {cbSize=(uint)Marshal.SizeOf(typeof(ScrollInfo)),mask=0x17};GetScrollInfo(Handle,vertical?1:0,ref info);
            int track=length-thickness*2;int thumb=Math.Min(track,Math.Max(UiScale.Pixels(20),(int)(track*Math.Min(1,info.page/(double)Math.Max(1,info.max-info.min+1)))));int start=thickness+(int)((track-thumb)*Math.Max(0,info.pos-info.min)/(double)Math.Max(1,info.max-info.min-(int)info.page+1));
            var box=vertical?new Rectangle(rect.X+3,rect.Y+start,Math.Max(1,rect.Width-6),thumb):new Rectangle(rect.X+start,rect.Y+3,thumb,Math.Max(1,rect.Height-6));
            using(var b=new SolidBrush(Palette.Muted))g.FillRectangle(b,box);
            using(var p=new Pen(Palette.Muted))
            {
                for(int end=0;end<2;end++){float center=thickness/2f,at=end==0?center:length-center;float d=3;
                    if(vertical){float cx=rect.X+center,cy=rect.Y+at;g.DrawLines(p,new[]{new PointF(cx-d,cy+(end==0?d:-d)),new PointF(cx,cy),new PointF(cx+d,cy+(end==0?d:-d))});}
                    else{float cx=rect.X+at,cy=rect.Y+center;g.DrawLines(p,new[]{new PointF(cx+(end==0?d:-d),cy-d),new PointF(cx,cy),new PointF(cx+(end==0?d:-d),cy+d)});}}
            }
        }
    }
}
