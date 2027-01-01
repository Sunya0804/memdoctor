using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MemDoctor
{
    // Explicit WM_PRINT handling matches the existing UiCheckBox capture behavior.
    class UpdateActionButton : UiButton
    {
        protected override void WndProc(ref Message m)
        {
            if((m.Msg==0x317||m.Msg==0x318)&&m.WParam!=IntPtr.Zero)
            {
                using(var g=System.Drawing.Graphics.FromHdc(m.WParam))OnPaint(new PaintEventArgs(g,ClientRectangle));
                return;
            }
            base.WndProc(ref m);
        }
    }

    partial class MainForm
    {
        Timer updateTimer;
        UiButton updateLink;
        Version availableUpdate;
        readonly HashSet<string> notifiedUpdateVersions=new HashSet<string>();
        bool updateChecking,updateInstalling,updateBalloonActive;
        string updateMessage="새 버전을 확인할 수 있습니다.";

        void InitializeUpdateUi(FlowLayoutPanel bottom)
        {
            updateLink=new UpdateActionButton{AutoSize=true,ChipStyle=true,DesignHeight=30,MaximumSize=new System.Drawing.Size(S(480),0),Visible=false,
                Font=UiFonts.Get(13,true),Margin=new Padding(S(12),S(8),S(4),0),AccessibleName="새 버전 업데이트"};
            updateLink.Click+=async(s,e)=>await InstallAvailableUpdate();
            bottom.Controls.Add(updateLink);
            settingsView.UpdateCheckRequested+=async()=>await CheckForUpdates(true);
        }

        void ConfigureUpdateChecks()
        {
            DisposeUpdateChecks();
            if(screenshotDir!=null||!collectorsStarted||closing||IsDisposed||!settings.GetBool(SettingKeys.UpdateAutoCheck,true))return;
            updateTimer=new Timer{Interval=60000};
            updateTimer.Tick+=async(s,e)=>
            {
                // Set the next interval before awaiting, including when the request fails.
                updateTimer.Interval=24*60*60*1000;
                await CheckForUpdates(false);
            };
            updateTimer.Start();
        }

        void DisposeUpdateChecks()
        {
            if(updateTimer==null)return;
            updateTimer.Stop();updateTimer.Dispose();updateTimer=null;
        }

        bool UpdateUiAlive {get{return !closing&&!IsDisposed&&!Disposing;}}
        void RefreshUpdateUi()
        {
            if(!UpdateUiAlive)return;
            bool busy=updateChecking||updateInstalling;
            settingsView.SetUpdateState(updateMessage,busy);
            updateLink.Visible=updateInstalling||availableUpdate!=null;
            updateLink.Text=updateInstalling&&updateMessage=="다운로드 중…"?"다운로드 중…":availableUpdate==null?"":"새 버전 v"+availableUpdate+" 사용 가능, 업데이트";
            updateLink.Enabled=!busy;
            SyncStatusBar();if(updateLink.Visible)updateLink.CreateControl();
        }

        static string ShortUpdateError(string message)
        {
            message=string.IsNullOrWhiteSpace(message)?"잠시 후 다시 시도해 주세요.":message.Replace("\r"," ").Replace("\n"," ");
            return message.Length>140?message.Substring(0,140)+"…":message;
        }

        void ShowAvailableUpdate(Version version)
        {
            availableUpdate=version;
            updateMessage="새 버전 v"+version+" 사용 가능. 상태 줄의 업데이트를 누르세요.";
            RefreshUpdateUi();
            if(screenshotDir==null&&trayIcon!=null&&notifiedUpdateVersions.Add(version.ToString()))
            {
                updateBalloonActive=true;
                trayIcon.ShowBalloonTip(6000,"메모리 닥터 업데이트","새 버전 v"+version+"을 사용할 수 있습니다. 클릭하면 업데이트할 수 있습니다.",ToolTipIcon.Info);
            }
        }

        async Task CheckForUpdates(bool manual)
        {
            if(!UpdateUiAlive||updateChecking||updateInstalling)return;
            if(!manual&&(screenshotDir!=null||!settings.GetBool(SettingKeys.UpdateAutoCheck,true)))return;
            updateChecking=true;
            if(manual)updateMessage="새 버전 확인 중…";
            RefreshUpdateUi();
            Version latest=null;
            bool offerInstall=false;
            try
            {
                latest=await Task.Run(()=>AppUpdater.CheckLatest(AppUpdater.Current));
                if(!UpdateUiAlive)return;
                if(!manual&&!settings.GetBool(SettingKeys.UpdateAutoCheck,true))return;
                if(latest!=null){ShowAvailableUpdate(latest);offerInstall=manual;}
                else if(manual){availableUpdate=null;updateMessage="최신 버전입니다";}
            }
            catch(Exception ex)
            {
                // Background check failures never produce an error dialog or balloon.
                if(manual&&UpdateUiAlive)updateMessage="확인 실패: "+ShortUpdateError(ex.GetBaseException().Message);
            }
            finally
            {
                updateChecking=false;RefreshUpdateUi();
            }
            if(offerInstall&&UpdateUiAlive)await InstallAvailableUpdate();
        }

        async Task InstallAvailableUpdate()
        {
            if(!UpdateUiAlive||updateChecking||updateInstalling||availableUpdate==null)return;
            if(screenshotDir!=null){updateMessage="스크린숏 모드에서는 업데이트를 설치하지 않습니다.";RefreshUpdateUi();return;}
            updateInstalling=true;
            var version=availableUpdate;
            try
            {
                if(MessageBox.Show(this,"v"+version+"로 업데이트하고 다시 시작합니다. 진행 중인 정리 작업이 있으면 끝난 뒤 진행하세요.",
                    "업데이트 확인",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                updateMessage="다운로드 중…";RefreshUpdateUi();
                var download=await Task.Run(()=>
                {
                    string error;
                    string path=AppUpdater.DownloadVerified(version,out error);
                    return Tuple.Create(path,error);
                });
                if(!UpdateUiAlive)return;
                if(download.Item1==null){UpdateFailed(download.Item2);return;}
                string applyError;
                if(AppUpdater.ApplyAndRestart(download.Item1,out applyError))
                {
                    // RequestExit sets exitRequested before Close, bypassing close-to-tray.
                    RequestExit();
                    return;
                }
                UpdateFailed(applyError);
            }
            catch(Exception ex){if(UpdateUiAlive)UpdateFailed(ex.GetBaseException().Message);}
            finally{updateInstalling=false;RefreshUpdateUi();}
        }

        void UpdateFailed(string error)
        {
            error=string.IsNullOrWhiteSpace(error)?"업데이트 파일을 받거나 적용하지 못했습니다.":error;
            updateMessage="업데이트 실패: "+ShortUpdateError(error);RefreshUpdateUi();
            MessageBox.Show(this,error,"업데이트 실패",MessageBoxButtons.OK,MessageBoxIcon.Error);
        }
    }
}
