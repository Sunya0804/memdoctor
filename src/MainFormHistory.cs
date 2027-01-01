using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MemDoctor
{
    partial class MainForm
    {
        HistoryStore historyStore;
        Timer historyTimer;
        bool historyLoading,historyReloadPending;
        int historyGeneration;
        DateTime historyLoadedAt=DateTime.MinValue;
        int historyLoadedHours;
        int appsGeneration;
        DateTime? appsLoadingTime,appsLoadedTime,appsFailedTime;
        AppUsage appsLoaded; string appsError;
        void InitializeHistory()
        {
            if(screenshotDir!=null){exportButton.Enabled=false;return;}
            historyStore=new HistoryStore(HistoryStore.DefaultFolder,retentionDays:settings.GetInt(SettingKeys.HistoryRetentionDays,7,1,90));
            historyTimer=new Timer {Interval=60000};historyTimer.Tick+=(s,e)=>{if(currentSection==UiSections.History&&ShouldRender)LoadHistoryPeriod(true);};historyTimer.Start();
        }
        async void LoadInitialHistory()
        {
            if(historyStore==null)return;
            try
            {
                var loaded=await Task.Run(()=>{var now=DateTime.Now;historyStore.Prune(now);leakTracker.Prune(now);return Tuple.Create(historyStore.Load(now.AddHours(-2),now),leakTracker.ReadPast(now));});
                if(closing||IsDisposed)return;memoryHistory.Seed(loaded.Item1);leakTracker.Seed(loaded.Item2);UpdateDiagnosis();
            }
            catch(Exception ex){if(!closing&&!IsDisposed)lblStatus.Text="기록 읽기 오류: "+ex.Message;}
        }
        void AppendHistory()
        {
            if(historyStore!=null&&settings.GetBool(SettingKeys.HistoryEnabled,true))
            {
                historyStore.Append(memoryHistory.Last);
            }
        }
        async void LoadHistoryPeriod(bool force)
        {
            if(historyView==null)return;
            int hours=historyView.PeriodHours,version=++historyGeneration;
            if(historyStore==null){historyView.SetReport(null,true);historyView.SetHistory(new System.Collections.Generic.List<MemorySample>(),DateTime.Now);return;}
            if(hours==1)historyView.SetHistory(null,DateTime.Now);
            if(!force&&historyLoadedHours==hours&&(DateTime.Now-historyLoadedAt).TotalMinutes<1)return;
            if(historyLoading){historyReloadPending=true;return;}
            historyLoading=true;DateTime now=DateTime.Now;int points=historyView.GraphPoints;
            try
            {
                var loaded=await Task.Run(()=>Tuple.Create(HistoryReport.Read(historyStore,now),hours==1?null:historyStore.Load(now.AddHours(-hours),now,points)));
                if(closing||IsDisposed)return;
                if(version==historyGeneration&&hours==historyView.PeriodHours){historyView.SetReport(loaded.Item1,settings.GetBool(SettingKeys.HistoryEnabled,true));historyView.SetHistory(loaded.Item2,now);historyLoadedAt=now;historyLoadedHours=hours;RetryFailedApps();}
            }
            catch(Exception ex){if(!closing&&!IsDisposed)lblStatus.Text="기록 읽기 오류: "+ex.Message;}
            finally{historyLoading=false;if(historyReloadPending&&!closing&&!IsDisposed){historyReloadPending=false;LoadHistoryPeriod(true);}}
        }
        // 기록 화면에서 시점이 바뀌었을 때. 성공한 시각은 다시 읽지 않고, 늦게 온 결과는 버린다.
        void OnHistoryTimeChanged(DateTime? time)
        {
            if(closing||IsDisposed)return;
            if(!time.HasValue){appsGeneration++;appsLoadingTime=null;appsFailedTime=null;ClearAppsError();return;}
            DateTime at=time.Value;
            if(appsLoadedTime==at){appsGeneration++;appsLoadingTime=null;appsFailedTime=null;historyView.SetApps(appsLoaded);ClearAppsError();return;}
            if(appsLoadingTime==at)return;
            LoadProgramsAt(at);
        }
        void ClearAppsError(){if(appsError!=null&&lblStatus.Text==appsError)lblStatus.Text="";appsError=null;}
        // 실패한 시점은 같은 곳을 다시 누르거나 기록을 다시 읽을 때 한 번씩 재시도한다.
        void RetryFailedApps()
        {
            if(closing||IsDisposed||!appsFailedTime.HasValue||appsLoadingTime.HasValue)return;
            LoadProgramsAt(appsFailedTime.Value);
        }
        async void LoadProgramsAt(DateTime at)
        {
            int version=++appsGeneration;appsLoadingTime=at;appsFailedTime=null;historyView.SetAppsLoading();
            try
            {
                var usage=await Task.Run(()=>leakTracker.AppsAt(at));
                if(closing||IsDisposed||version!=appsGeneration)return;
                appsLoadingTime=null;appsLoadedTime=at;appsLoaded=usage;historyView.SetApps(usage);ClearAppsError();
            }
            catch(Exception ex)
            {
                if(closing||IsDisposed||version!=appsGeneration)return;
                appsLoadingTime=null;appsFailedTime=at;appsError="기록 읽기 오류: "+ex.Message;lblStatus.Text=appsError;historyView.SetAppsError();
            }
        }
        void OpenHistoryFolder()
        {
            try{Directory.CreateDirectory(HistoryStore.DefaultFolder);System.Diagnostics.Process.Start("explorer.exe","\""+HistoryStore.DefaultFolder+"\"");}
            catch(Exception ex){MessageBox.Show(this,ex.Message,"기록 폴더",MessageBoxButtons.OK,MessageBoxIcon.Error);}
        }
        void ExportHistory()
        {
            if(historyStore==null)return;
            using(var dialog=new SaveFileDialog {Filter="CSV 파일 (*.csv)|*.csv",FileName="메모리기록-"+DateTime.Now.ToString("yyyyMMdd")+".csv",DefaultExt="csv",AddExtension=true,OverwritePrompt=true})
                if(dialog.ShowDialog(this)==DialogResult.OK)ExportHistoryTo(dialog.FileName);
        }
        async void ExportHistoryTo(string path)
        {
            if(historyStore==null)return;DateTime now=DateTime.Now;int hours=historyView.PeriodHours;exportButton.Enabled=false;
            try
            {
                var result=await Task.Run(()=>{string error;int lines=historyStore.Export(now.AddHours(-hours),now,path,out error);return Tuple.Create(lines,error);});
                if(closing||IsDisposed)return;lblStatus.Text=result.Item1<0?"CSV 내보내기 오류: "+result.Item2:"CSV로 "+result.Item1.ToString("N0")+"줄을 저장했습니다: "+path;
            }
            catch(Exception ex){if(!closing&&!IsDisposed)lblStatus.Text="CSV 내보내기 오류: "+ex.Message;}
            finally{if(!closing&&!IsDisposed)exportButton.Enabled=true;}
        }
        void SettingsChanged(string key)
        {
            if(key==SettingKeys.UpdateAutoCheck){ConfigureUpdateChecks();return;}
            if(key.StartsWith("alerts.",StringComparison.Ordinal)){ApplyAlertSettings();return;}
            if(key==SettingKeys.RefreshSeconds){refreshSeconds.SelectedItem=settings.GetChoice(key,3,SettingKeys.RefreshChoices);SetRefreshInterval();}
            if(key==SettingKeys.AutoRefresh)chkAuto.Checked=settings.GetBool(key,true);
            if(key==SettingKeys.HistoryEnabled||key==SettingKeys.HistoryRetentionDays)historyLoadedAt=DateTime.MinValue;
            if(key==SettingKeys.HistoryRetentionDays&&historyStore!=null)historyStore.RetentionDays=settings.GetInt(key,7,1,90);
        }
    }
}
