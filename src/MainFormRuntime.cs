using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MemDoctor
{
    partial class MainForm
    {
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window,int command);
        readonly AlertMonitor alertMonitor=new AlertMonitor();
        NotifyIcon trayIcon;
        ContextMenuStrip trayMenu;
        ToolStripMenuItem trayHeadline,trayAlerts;
        DiagnosisResult currentDiagnosis;
        FindingAction balloonAction;
        bool collectorsStarted,trayOpened,exitRequested,closeBalloonShown;
        bool ShouldRender {get{return screenshotDir!=null||(Visible&&WindowState!=FormWindowState.Minimized);}}

        void InitializeRuntime()
        {
            alertMonitor.ApplySettings(settings);
            InitializeHistory();
            if(screenshotDir!=null)return;
            if(Program.StartInTray)ShowInTaskbar=false;
            trayMenu=new ContextMenuStrip();
            trayMenu.Items.Add("열기",null,(s,e)=>OpenFromTray());
            trayHeadline=new ToolStripMenuItem("진단 준비 중") {Enabled=false};trayMenu.Items.Add(trayHeadline);
            trayAlerts=new ToolStripMenuItem("알림 사용") {Checked=alertMonitor.Enabled};
            trayAlerts.Click+=(s,e)=>{settings.Set(SettingKeys.AlertsEnabled,!alertMonitor.Enabled);ApplyAlertSettings();settingsView.ReloadAlerts();};
            trayMenu.Items.Add(trayAlerts);trayMenu.Items.Add(new ToolStripSeparator());trayMenu.Items.Add("종료",null,(s,e)=>RequestExit());
            trayMenu.Opening+=(s,e)=>{UiTheme.StyleMenu(trayMenu);trayAlerts.Checked=alertMonitor.Enabled;};
            trayIcon=new NotifyIcon {Icon=Icon??SystemIcons.Application,Text="메모리 닥터",ContextMenuStrip=trayMenu,Visible=true};
            trayIcon.DoubleClick+=(s,e)=>OpenFromTray();
            trayIcon.BalloonTipClicked+=async(s,e)=>{OpenFromTray();if(updateBalloonActive){updateBalloonActive=false;await InstallAvailableUpdate();}else HandleFindingAction(balloonAction);};
            Resize+=(s,e)=>{if(WindowState==FormWindowState.Minimized&&settings.GetBool(SettingKeys.TrayMinimizeToTray,false))HideToTray(false);};
            UpdateTray();SetRefreshInterval();
        }
        protected override void OnShown(EventArgs e){base.OnShown(e);Navigate(currentSection);SetRefreshInterval();}
        protected override void SetVisibleCore(bool value)
        {
            if(value&&screenshotDir==null&&Program.StartInTray&&!trayOpened)
            {
                if(!IsHandleCreated)CreateHandle();
                if(!collectorsStarted)BeginInvoke((Action)StartCollectors);
                base.SetVisibleCore(false);return;
            }
            base.SetVisibleCore(value);
        }
        void OpenFromTray()
        {
            trayOpened=true;ShowInTaskbar=true;Show();
            if(WindowState==FormWindowState.Minimized)WindowState=settings.GetBool(SettingKeys.WindowMaximized,false)?FormWindowState.Maximized:FormWindowState.Normal;
            // STARTUPINFO can suppress the first native ShowWindow when launched hidden.
            ShowWindow(Handle,WindowState==FormWindowState.Maximized?3:5);
            SetRefreshInterval();Navigate(currentSection);RenderLatest();Activate();BringToFront();
        }
        void HideToTray(bool explain)
        {
            if(screenshotDir!=null||trayIcon==null)return;
            RememberWindow();Hide();ShowInTaskbar=false;SetRefreshInterval();
            if(explain&&!closeBalloonShown){updateBalloonActive=false;closeBalloonShown=true;balloonAction=FindingAction.None;trayIcon.ShowBalloonTip(4000,"메모리 닥터","트레이에서 계속 실행 중입니다. 아이콘을 두 번 누르면 다시 열립니다.",ToolTipIcon.Info);}
        }
        void SetRefreshInterval(){if(timer!=null)timer.Interval=settings.GetChoice(SettingKeys.RefreshSeconds,3,SettingKeys.RefreshChoices)*1000;}
        void ApplyAlertSettings(){alertMonitor.ApplySettings(settings);alertMonitor.Reset();if(trayAlerts!=null)trayAlerts.Checked=alertMonitor.Enabled;}
        void EvaluateAlerts()
        {
            if(screenshotDir!=null||trayIcon==null)return;
            foreach(var alert in alertMonitor.Evaluate(snap,currentDiagnosis,DateTime.Now))
            {
                updateBalloonActive=false;balloonAction=alert.Action;
                trayIcon.ShowBalloonTip(6000,alert.Title,alert.Message,alert.Level==FindingLevel.Critical?ToolTipIcon.Error:ToolTipIcon.Warning);
            }
        }
        void UpdateTray()
        {
            if(trayIcon==null)return;
            string text="메모리 닥터  RAM "+(snap==null?"-":(MemoryMath.RamRatio(snap)*100).ToString("0"))+"%  할당 "+(snap==null?"-":(MemoryMath.CommitRatio(snap)*100).ToString("0"))+"%";
            trayIcon.Text=text.Length>63?text.Substring(0,63):text;
            trayHeadline.Text=currentDiagnosis==null?"진단 준비 중":currentDiagnosis.Headline;
        }
        void RenderLatest()
        {
            if(!ShouldRender)return;
            if(snap!=null)UpdateOverview(diagnosisGroups);
            if(hardwareSample!=null)foreach(var view in HardwareViews)view.Apply(hardwareSample,false);
            if(currentDiagnosis!=null)ApplyHome();
        }
        void RequestExit(){exitRequested=true;Close();}
        void DisposeRuntime()
        {
            if(historyTimer!=null)historyTimer.Dispose();
            if(trayIcon!=null){trayIcon.Visible=false;trayIcon.Dispose();trayIcon=null;}
            if(trayMenu!=null)trayMenu.Dispose();
        }
    }
}
