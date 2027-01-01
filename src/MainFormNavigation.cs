using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace MemDoctor
{
    partial class MainForm
    {
        readonly AppSettings settings;
        readonly MemoryHistory memoryHistory=new MemoryHistory();
        readonly Dictionary<string,Control> pages=new Dictionary<string,Control>();
        UiNav navigation;
        Panel pageHost;
        HomeView home;
        StartupView startupView;PresetView presetView;
        SettingsView settingsView;
        ComboBox refreshSeconds;
        string currentSection=NavSections.Home,driveDiagnosisSignature="";
        HardwareSnapshot hardwareSample;
        List<Row> diagnosisGroups=new List<Row>();

        HardwareOverview hardwareOverview;
        HistoryView historyView;
        UiButton exportButton;
        UiPage RegisterPage(string id,Control control,bool fill,string title,string subtitle="")
        {
            var page=new UiPage(id,control,fill,title,subtitle){Dock=DockStyle.Fill,Visible=false};page.Tabs.Navigate+=Navigate;
            pages.Add(id,page);pageHost.Controls.Add(page);return page;
        }
        void RegisterHardware(string id,HardwareView view,string title){view.Attach(RegisterPage(id,view,false,title),peaks,ResetPeaks);}
        internal UiPage Page(string id){Control page;return pages.TryGetValue(id,out page)?(UiPage)page:null;}
        internal void Navigate(string id)
        {
            id=UiSections.Normalize(id);if(!pages.ContainsKey(id)){var next=UiSections.GroupOf(id).Tabs.Select(t=>t.Key).FirstOrDefault(pages.ContainsKey);if(next==null)return;id=next;}bool entering=currentSection!=id;
            pageHost.SuspendLayout();
            foreach(var pair in pages)if(pair.Value.Visible&&pair.Key!=id)pair.Value.Hide();
            pages[id].Show();pages[id].BringToFront();pageHost.ResumeLayout(true);
            currentSection=id;navigation.SelectSection(id);settings.Set(SettingKeys.Section,id);SyncTabLevels();
            if(id==NavSections.MemoryCleanup&&collectorsStarted)EnsureInitialTempEstimate();
            if(id==NavSections.Storage||id==NavSections.StorageCleanup)hardwareStorage.Cleanup.EnsureLoaded();
            if(id==UiSections.Startup&&ShouldRender)startupView.EnsureLoaded();
            if(id==UiSections.Settings&&ShouldRender)settingsView.EnsureLoaded();
            if(id==UiSections.History)LoadHistoryPeriod(false);
            if(id==UiSections.Snapshots)snapshotView.EnsureLoaded();
            if(id==NavSections.KernelPool&&entering)poolList.SelectedItems.Clear();
            RenderSection();
        }
        // 같은 메뉴의 탭을 모든 화면에 같은 순서로 단다. 등록되지 않은 화면은 뺀다.
        void BuildTabs(){foreach(var pair in pages)((UiPage)pair.Value).Tabs.Set(UiSections.GroupOf(pair.Key).Tabs.Where(t=>pages.ContainsKey(t.Key)),pair.Key);}
        void SetTabTitle(string id,string title){foreach(UiPage page in pages.Values)page.Tabs.SetTitle(id,title);}
        void SyncTabLevels(){var page=Page(currentSection);if(page!=null)foreach(var tab in UiSections.GroupOf(currentSection).Tabs)page.Tabs.SetLevel(tab.Key,navigation.LevelOf(tab.Key));}
        void BuildNavigation()
        {
            pageHost=new Panel {Dock=DockStyle.Fill,BackColor=Palette.Surface};navigation=new UiNav();navigation.Navigate+=Navigate;
            home=new HomeView(memoryHistory) {AdminBannerVisible=!isAdmin,Peaks=peaks};home.ActionRequested+=HandleHomeFinding;home.Navigate+=Navigate;
            var page=RegisterPage(NavSections.Home,home,false,home.Headline);page.Header.AddAction("보고서 저장",(s,e)=>SaveReport());page.Header.AddAction("다시 검사",(s,e)=>RecheckAll(),true);
            RegisterMemoryPages();RegisterPage(NavSections.Processes,BuildProcessTab(),true,"실행 중인 프로그램");
            RegisterPage(NavSections.Zombies,BuildZombieTab(),false,"좀비 프로세스").Header.AddAction("다시 검사",(s,e)=>ScanZombiesAsync());RegisterPage(NavSections.KernelPool,BuildPoolTab(),true,"커널 풀").Header.AddAction("다시 읽기",(s,e)=>RefreshAll());RegisterPage(NavSections.MemoryCleanup,BuildCleanupTab(),false,"메모리 정리");
            hardwareOverview=new HardwareOverview();hardwareCpu=new HardwareViewCpu();hardwareGpu=new HardwareViewGpu();hardwareNetwork=new HardwareViewNetwork();hardwareStorage=new HardwareViewStorage();
            RegisterHardware(UiSections.Hardware,hardwareOverview,"하드웨어를 확인하고 있습니다");RegisterHardware(NavSections.Cpu,hardwareCpu,"CPU");RegisterHardware(NavSections.Gpu,hardwareGpu,"그래픽");RegisterHardware(NavSections.Network,hardwareNetwork,"네트워크");RegisterHardware(NavSections.Storage,hardwareStorage,"저장 공간");
            hardwareOverview.Navigate+=Navigate;hardwareOverview.ProgramRequested+=ShowProgram;hardwareCpu.ProgramRequested+=ShowProgram;hardwareStorage.ProgramRequested+=ShowProgram;hardwareOverview.AttachPause(Page(UiSections.Hardware),chkAuto);
            RegisterPage(NavSections.StorageCleanup,hardwareStorage.Cleanup,false,"저장 공간 정리");
            startupView=new StartupView();settingsView=new SettingsView(settings);
            settingsView.SettingChanged+=SettingsChanged;
            var startup=RegisterPage(UiSections.Startup,startupView,true,startupView.Title,"꺼도 프로그램은 지워지지 않습니다. 여기서 언제든 다시 켤 수 있습니다.");var reread=startup.Header.AddAction("다시 읽기",(s,e)=>startupView.RefreshItems());startupView.Changed+=()=>{reread.Enabled=!startupView.IsBusy;startup.Header.Title=startupView.Title;if(startupView.Count.HasValue)SetTabTitle(UiSections.Startup,"시작 프로그램 "+startupView.Count);};RegisterPage(UiSections.Settings,settingsView,false,"설정","바꾸면 바로 저장됩니다.");settingsView.OpenHistoryFolder+=OpenHistoryFolder;
            presetView=new PresetView();presetView.Saved+=list=>{KillPresets.Save(settings,list);RenderSection();ApplyHome();};presetView.RunRequested+=async()=>await RunGamePreset();
            RegisterPage(UiSections.Preset,presetView,false,presetView.Title,"자주 끄는 프로그램을 골라 두면 한 번에 종료합니다. 고른 목록은 저장됩니다.");
            snapshotView=new SnapshotView(screenshotDir!=null,()=>snap==null?null:SavedSnapshot.From(snap,diagnosisGroups,zombies,""),PoolDescription);
            var saved=RegisterPage(UiSections.Snapshots,snapshotView,false,snapshotView.Title);var save=saved.Header.AddAction("지금 상태 저장",async(s,e)=>await snapshotView.SaveCurrent(),true);snapshotView.Changed+=()=>{save.Enabled=!snapshotView.IsBusy;saved.Header.Title=snapshotView.Title;saved.Header.Subtitle=snapshotView.Subtitle;};
            historyView=new HistoryView(memoryHistory);var historyPage=RegisterPage(UiSections.History,historyView,false,"기록");historyView.Attach(historyPage);exportButton=historyPage.Header.AddAction("CSV로 내보내기",(s,e)=>ExportHistory());
            historyView.PeriodChanged+=()=>LoadHistoryPeriod(true);historyView.OpenFolder+=OpenHistoryFolder;historyView.ChangeRetention+=()=>Navigate(UiSections.Settings);historyView.SelectedTimeChanged+=OnHistoryTimeChanged;
            BuildTabs();
        }
        void RecheckAll(){RefreshAll();RefreshHardware();RefreshPagefileAsync();ScanZombiesAsync();}
        protected override bool ProcessCmdKey(ref Message msg,Keys keyData){if(keyData==Keys.F5){RecheckAll();return true;}return base.ProcessCmdKey(ref msg,keyData);}
        void ApplyHome()
        {
            if(currentDiagnosis==null)return;
            home.Apply(currentDiagnosis,snap,zombies,diagnosisGroups,alertMonitor.Enabled?(double?)alertMonitor.CommitPercent:null);
            var preset=KillPresets.Load(settings);bool measured=hardwareStorage.Cleanup.Loaded;
            home.ApplyActions(preset.Count==0||snap==null?null:KillPresets.Resolve(diagnosisGroups,preset),preset.Count>0,measured?hardwareStorage.Cleanup.AvailableBytes:tempEstimate==null?(long?)null:tempEstimate.Bytes,measured?"캐시와 임시 파일 삭제":tempEstimate==null?"지울 수 있는 크기를 계산합니다":"24시간이 지난 임시 파일");
            var page=Page(NavSections.Home);page.Header.Title=home.Headline;page.Header.Subtitle=home.Subtitle;
            navigation.Apply(currentDiagnosis);SyncTabLevels();ApplyNavStats();
        }
        void ApplyNavStats()
        {
            var h=hardwareSample;var gpu=h==null?null:h.Gpus.OrderBy(g=>g.IsIntegrated).FirstOrDefault();
            navigation.ApplyStats(h==null||!h.Cpu.UsagePercent.HasValue?"-":h.Cpu.UsagePercent.Value.ToString("0")+"%",
                gpu==null||!gpu.UsagePercent.HasValue?"-":gpu.UsagePercent.Value.ToString("0")+"%"+(gpu.TemperatureC.HasValue?", "+gpu.TemperatureC.Value.ToString("0")+"°C":""),
                snap==null?"-":Fmt.GB(snap.PhysTotal-snap.PhysAvail),h==null?"-":HardwareText.Rate(h.Network.TotalReceiveBps),
                snap==null?"":"마지막 갱신 "+snap.Time.ToString("HH:mm:ss")+", 프로세스 "+snap.Procs.Count+"개\nF5를 누르면 바로 갱신합니다");
        }
        void HandleFindingAction(FindingAction action)
        {
            if(action==FindingAction.RelaunchAsAdmin){RelaunchAsAdmin();return;}
            string id=UiNav.ForAction(action);if(id!=null)Navigate(id);
        }
        void UpdateDiagnosis(List<Row> groups=null)
        {
            if(groups!=null)diagnosisGroups=groups;
            var result=Diagnosis.Evaluate(new DiagnosisInput {Snap=snap,Groups=diagnosisGroups,Zombies=zombies,Pagefile=pagefile,PoolCandidates=poolCandidates,IsAdmin=AppElevation.IsAdmin,History=memoryHistory,Drives=hardwareSample==null?null:hardwareSample.Storage.Drives,Leaks=leakTracker.Leaks()});
            currentDiagnosis=result;
            if(ShouldRender)ApplyHome();
            if(ShouldRender&&currentSection==UiSections.History&&historyView.PeriodHours==1)historyView.SetHistory(null,DateTime.Now);
            if(ShouldRender)UpdateTrackingViews();
            UpdateTray();
        }
        void UpdateHardwareDiagnosis(HardwareSnapshot sample)
        {
            hardwareSample=sample;
            string signature=string.Join("|",sample.Storage.Drives.OrderBy(d=>d.Name).Select(d=>d.Name+":"+d.Ready+":"+d.DriveType+":"+d.TotalBytes+":"+d.FreeBytes));
            if(signature==driveDiagnosisSignature)return;driveDiagnosisSignature=signature;UpdateDiagnosis();
        }
        void RestoreSettings()
        {
            chkAuto.Checked=settings.GetBool(SettingKeys.AutoRefresh,true);
            refreshSeconds.SelectedItem=settings.GetChoice(SettingKeys.RefreshSeconds,3,SettingKeys.RefreshChoices);
            timer.Interval=(int)refreshSeconds.SelectedItem*1000;
            chkIndividual.Checked=settings.GetBool(SettingKeys.ProcIndividual,false);
            procSorter.Column=Array.IndexOf(ProcSortIds,settings.GetInt(SettingKeys.ProcSortColumn,3,0,11));procSorter.Descending=settings.GetBool(SettingKeys.ProcSortDesc,true);
            poolSorter.Column=settings.GetInt(SettingKeys.PoolSortColumn,3,0,poolList.Columns.Count-1);poolSorter.Descending=settings.GetBool(SettingKeys.PoolSortDesc,true);
            Navigate(settings.GetString(SettingKeys.Section,NavSections.Home));
            if(screenshotDir==null)
            {
                var bounds=settings.GetWindow(Screen.AllScreens.Select(screen=>screen.WorkingArea).ToArray(),MinimumSize);
                if(bounds.HasValue)Bounds=bounds.Value;
                if(settings.GetBool(SettingKeys.WindowMaximized,false))WindowState=FormWindowState.Maximized;
            }
            chkAuto.CheckedChanged+=(s,e)=>{settings.Set(SettingKeys.AutoRefresh,chkAuto.Checked);settingsView.SyncRefresh();};
            refreshSeconds.SelectedIndexChanged+=(s,e)=>{if(refreshSeconds.SelectedItem==null)return;settings.Set(SettingKeys.RefreshSeconds,(int)refreshSeconds.SelectedItem);SetRefreshInterval();settingsView.SyncRefresh();};
            chkIndividual.CheckedChanged+=(s,e)=>settings.Set(SettingKeys.ProcIndividual,chkIndividual.Checked);
            procList.ColumnClick+=(s,e)=>{settings.Set(SettingKeys.ProcSortColumn,ProcSortIds[procSorter.Column]);settings.Set(SettingKeys.ProcSortDesc,procSorter.Descending);};
            poolList.ColumnClick+=(s,e)=>{settings.Set(SettingKeys.PoolSortColumn,poolSorter.Column);settings.Set(SettingKeys.PoolSortDesc,poolSorter.Descending);};
            LocationChanged+=(s,e)=>RememberWindow();SizeChanged+=(s,e)=>RememberWindow();
            UpdateDiagnosis();
        }
        void RememberWindow(){if(screenshotDir!=null||WindowState==FormWindowState.Minimized)return;settings.SetWindow(WindowState==FormWindowState.Normal?Bounds:RestoreBounds,WindowState==FormWindowState.Maximized);}
        void SaveSettings()
        {
            RememberWindow();string error;settings.Save(out error);
        }
        void RelaunchAsAdmin()
        {
            if(screenshotDir!=null)return;
            SaveSettings();string error;var result=AppElevation.RelaunchAsAdmin(new string[0],out error);
            if(result==ElevationResult.Started)RequestExit();else if(result==ElevationResult.Cancelled)lblStatus.Text=error;else MessageBox.Show(this,error,"관리자 실행 실패",MessageBoxButtons.OK,MessageBoxIcon.Error);
        }
        Control BuildAdminBanner()
        {
            var banner=new TableLayoutPanel {Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,RowCount=1,BackColor=Palette.WarningSurface,Padding=new Padding(S(40),S(4),S(24),S(4))};
            banner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));banner.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var label=new Label {AutoSize=true,Anchor=AnchorStyles.Left,Font=UiFonts.Get(13),ForeColor=Palette.Current.WarnInk,Text="관리자 권한 없이 실행 중입니다. 메모리 목록, 커널 풀, 정리 기능이 제한됩니다."};
            var button=new UiButton {Text="관리자 권한으로 다시 실행",Font=UiFonts.Get(13,true),DesignHeight=32,AutoSize=true,Anchor=AnchorStyles.Right};button.Click+=(s,e)=>RelaunchAsAdmin();banner.Controls.Add(label,0,0);banner.Controls.Add(button,1,0);return banner;
        }
    }
}
