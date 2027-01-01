using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
namespace MemDoctor
{
    // UI formatting only. SessionPeaks remains the single source of peak values/times.
    sealed class PeakHint
    {
        public string Text="", ToolTip="", ValueText="", TimeText="";
        public double? Value;
    }
    static class UiPeaks
    {
        public static string Time(DateTime value){return value.ToString(value.Date==DateTime.Today?"HH:mm":"M/d HH:mm");}
        public static PeakHint Read(SessionPeaks peaks,string key,double? current,Func<double,string> format)
        {
            var hint=new PeakHint();if(peaks==null)return hint;var p=peaks.Get(key);
            if(!p.HasValue)return hint;
            hint.Value=p.Value.Value;hint.ValueText="최고 "+format(p.Value.Value);hint.TimeText=Time(p.Value.Time);hint.Text=current.HasValue&&p.Value.Value<=current.Value?"":hint.ValueText+", "+hint.TimeText;
            hint.ToolTip="앱을 켠 "+peaks.Since.ToString("M/d HH:mm")+" 이후 가장 높았던 값 ("+p.Value.Time.ToString("M/d HH:mm:ss")+")";return hint;
        }
        public static string Size(double v){return Fmt.Size((long)v);}
        public static string Percent(double v){return HardwareText.Number(v,"%");}
        public static Func<double,string> Unit(string unit){return v=>HardwareText.Number(v,unit);}
        public static void Draw(Graphics g,PeakHint hint,Rectangle rect,int lines=1)
        {
            if(hint==null||string.IsNullOrEmpty(hint.Text))return;
            TextRenderer.DrawText(g,hint.Text,UiFonts.Get(12),rect,Palette.Muted,TextFormatFlags.NoPadding|TextFormatFlags.EndEllipsis|(lines>1?TextFormatFlags.WordBreak:TextFormatFlags.SingleLine));
        }
    }
    partial class MainForm
    {
        readonly SessionPeaks peaks=new SessionPeaks();
        HardwareView[] HardwareViews{get{return new HardwareView[]{hardwareOverview,hardwareCpu,hardwareGpu,hardwareNetwork,hardwareStorage};}}
        void ResetPeaks(){peaks.Reset();RenderLatest();}
        // This method is also used by the screenshot harness after actual background sampling.
        void ApplyHardwareSample(HardwareSnapshot data)
        {
            peaks.Observe(data);
            foreach(var view in HardwareViews)view.Apply(data,true,ShouldRender);
            hardwareUpdates++;UpdateHardwareDiagnosis(data);if(ShouldRender)ApplyNavStats();
            string errors=string.Join(" | ",data.Errors);lblHardwareStatus.Text=data.Errors.Count==0?"":"하드웨어: "+errors;hardwareStatusTip.SetToolTip(lblHardwareStatus,errors);
        }
    }
}
