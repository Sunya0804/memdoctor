using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;
namespace MemDoctor
{
    partial class MainForm
    {
        void InstallContextMenus()
        {
            var procs=ContextFor(procList);AddMenu(procs,"파일 위치 열기",()=>Explore(SelectedRow()==null?null:SelectedRow().IconPath));AddMenu(procs,"이름 복사",()=>Copy(SelectedRow()==null?null:SelectedRow().Display));AddMenu(procs,"경로 복사",()=>Copy(SelectedRow()==null?null:SelectedRow().IconPath));AddMenu(procs,"인터넷에서 검색",()=>Search(SelectedRow()==null?null:SelectedRow().Exe));
            var kill=AddMenu(procs,"종료…",KillContextRow);procs.Opening+=(s,e)=>kill.Visible=SelectedRow()!=null&&!SelectedRow().Protected;
            AddMenu(procs,"메모리 추세 보기",ShowProcessTrend);
            var parents=ContextFor(zParents);AddMenu(parents,"실행 중 화면에서 보기",()=>ShowZombieParent(zParents.Selected));AddMenu(parents,"파일 위치 열기",()=>Explore(ZombieText.FullPath(zParents.Selected)));AddMenu(parents,"경로 복사",()=>Copy(ZombieText.FullPath(zParents.Selected)));AddMenu(parents,"인터넷에서 검색",()=>Search(ZombieText.FileName(zParents.Selected)));
            var drivers=ContextFor(zDrivers);AddMenu(drivers,"파일 위치 열기",()=>Explore(zDrivers.Selected.Path));AddMenu(drivers,"경로 복사",()=>Copy(zDrivers.Selected.Path));AddMenu(drivers,"인터넷에서 검색",()=>Search(zDrivers.Selected.Name));
            var pools=ContextFor(poolList);AddMenu(pools,"태그 복사",()=>Copy(Cell(poolList,0)));AddMenu(pools,"인터넷에서 태그 검색",()=>Search("Windows pool tag "+Cell(poolList,0)));
        }
        static string Cell(ListView table,int column){return table.SelectedItems.Count==0||table.SelectedItems[0].SubItems.Count<=column?null:table.SelectedItems[0].SubItems[column].Text;}
        ContextMenuStrip ContextFor(ListView table)
        {
            var menu=new ContextMenuStrip();table.ContextMenuStrip=menu;table.MouseDown+=(s,e)=>{if(e.Button==MouseButtons.Right){var item=table.GetItemAt(e.X,e.Y);if(item!=null){table.SelectedItems.Clear();item.Selected=true;}}};
            menu.Opening+=(s,e)=>{if(table.SelectedItems.Count==0){e.Cancel=true;return;}UiTheme.StyleMenu(menu);};table.Disposed+=(s,e)=>menu.Dispose();return menu;
        }
        ToolStripMenuItem AddMenu(ContextMenuStrip menu,string text,Action action){var item=new ToolStripMenuItem(text);item.Click+=(s,e)=>action();menu.Items.Add(item);return item;}
        void Copy(string text){if(string.IsNullOrEmpty(text))return;try{Clipboard.SetText(text);}catch(Exception ex){lblStatus.Text=ex.Message;}}
        void Explore(string path){if(string.IsNullOrEmpty(path))return;try{Process.Start("explorer.exe","/select,\""+path+"\"");}catch(Exception ex){lblStatus.Text=ex.Message;}}
        void Search(string text){if(string.IsNullOrWhiteSpace(text))return;try{Process.Start(new ProcessStartInfo("https://www.google.com/search?q="+Uri.EscapeDataString(text)){UseShellExecute=true});}catch(Exception ex){lblStatus.Text=ex.Message;}}
    }
}
