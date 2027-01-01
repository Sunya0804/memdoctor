using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MemDoctor
{
    partial class MainForm
    {
        readonly LeakTracker leakTracker;
        bool reportSaving;
        SnapshotView snapshotView;
        string reportPath;
        void UpdateTrackingViews()
        {
            if(snapshotView!=null&&currentSection==UiSections.Snapshots)snapshotView.RefreshCurrent();
        }
        const string ReportSavedText="보고서를 저장했습니다";
        async void SaveReport()
        {
            if(reportSaving||snap==null)return;
            using(var dialog=new SaveFileDialog {Filter="HTML 보고서 (*.html)|*.html",DefaultExt="html",AddExtension=true,FileName="메모리닥터-보고서-"+DateTime.Now.ToString("yyyyMMdd-HHmm")+".html"})if(dialog.ShowDialog(this)==DialogResult.OK)await SaveReportTo(dialog.FileName);
        }
        LeakTracker CopyReportTracking()
        {
            // SeriesTracker is UI-thread-only. Copy series before background HTML rendering.
            var copy=new LeakTracker(null);foreach(string kind in new[]{"pool","app","handles","children"})foreach(var g in leakTracker.Top(kind,10))
            {copy.For(kind).Seed(g.Key,leakTracker.For(kind).Series(g.Key),g.Label);}return copy;
        }
        async Task SaveReportTo(string path)
        {
            if(reportSaving||snap==null)return;reportSaving=true;
            var input=new ReportInput {Snap=snap,Groups=diagnosisGroups.ToList(),Diagnosis=currentDiagnosis,Zombies=zombies,Pagefile=pagefile,History=memoryHistory.Samples.ToList(),Leaks=CopyReportTracking(),Hardware=hardwareSample,PoolDescriptions=new Dictionary<string,string>(poolDescriptions),PoolCandidates=new Dictionary<string,string>(poolCandidates),IsAdmin=isAdmin,MaskUser=settings.GetBool(SettingKeys.ReportMaskUser,true)};
            lblStatus.Text="보고서를 만드는 중…";
            try
            {
                string error=await Task.Run(()=>{input.Drivers=Zombies.ThirdPartyDrivers();string html=DiagnosticReport.Build(input),why;return DiagnosticReport.Save(html,path,out why)?null:why;});
                if(closing||IsDisposed)return;if(error!=null){lblStatus.Text="보고서 저장 오류: "+error;return;}
                reportPath=path;EnsureReportLinks();lblStatus.Text=ReportSavedText;SyncStatusBar();
            }
            catch(Exception ex){if(!closing&&!IsDisposed)lblStatus.Text="보고서 저장 오류: "+ex.Message;}
            finally{reportSaving=false;}
        }
        void EnsureReportLinks()
        {
            if(lblStatus.Parent.Controls.ContainsKey("reportOpen"))return;
            foreach(bool folder in new[]{false,true})
            {
                bool openFolder=folder;var link=new LinkLabel {Name=folder?"reportFolder":"reportOpen",Text=folder?"폴더 열기":"열기",AutoSize=true,LinkColor=Palette.Accent,Margin=new Padding(S(5),S(8),0,0)};
                link.LinkClicked+=(s,e)=>{if(reportPath==null)return;try{if(openFolder)Explore(reportPath);else Process.Start(new ProcessStartInfo(reportPath){UseShellExecute=true});}catch(Exception ex){lblStatus.Text=ex.Message;}};lblStatus.Parent.Controls.Add(link);
            }
        }
    }
}
