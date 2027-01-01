using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace MemDoctor
{
    // 오래 걸리는 저장 공간 작업의 바탕: 취소 토큰과 화면 스레드로 돌아오는 길
    class StorageWorkView : UiStack
    {
        readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        protected readonly CancellationToken Token;
        protected volatile bool Closed;
        protected StorageWorkView() { Token=lifetime.Token; }
        internal virtual void CancelWork() {if(Closed)return;Closed=true;lifetime.Cancel();}
        protected override void Dispose(bool disposing)
        {
            if(disposing){CancelWork();lifetime.Dispose();}
            base.Dispose(disposing);
        }
        protected void Post(Action action)
        {
            if(Closed || IsDisposed || !IsHandleCreated)return;
            try {BeginInvoke((Action)(()=>{if(!Closed&&!IsDisposed)action();}));}catch(InvalidOperationException){}
        }
        protected static int S(int v) { return UiScale.Pixels(v); }
        protected static T Gap<T>(T c,int top) where T:Control { c.Margin=new Padding(0,S(top),0,0);return c; }
        protected static UiButton Button(string text,Action click)
        {
            var b=new UiButton {Text=text,Font=UiFonts.Get(14,true),DesignHeight=36,AutoSize=true};b.Click+=(s,e)=>click();return b;
        }
        protected static string Date(DateTime value){return value==DateTime.MinValue?"-":value.ToString("yyyy-MM-dd HH:mm");}
        protected static string Failure(Task task){return task.Exception!=null?task.Exception.GetBaseException().Message:"작업이 취소되었습니다.";}
    }

    class StorageEntry
    {
        public DiskUsageNode Node;
        public DiskUsageFile File;
        public bool OwnFiles;
        public string Path {get{return Node!=null?Node.FullPath:File.FullPath;}}
        public long Allocated {get{return Node!=null?(OwnFiles?Node.OwnFilesAllocated:Node.Allocated):File.Allocated;}}
        public long Size {get{return Node!=null?(OwnFiles?Node.OwnFilesSize:Node.Size):File.Size;}}
        public string Reason {get{return OwnFiles?"파일 목록을 펼쳐 개별 파일을 선택하세요.":Node!=null?Node.ProtectedReason:File.ProtectedReason;}}
        public DeleteRequest Request()
        {
            return new DeleteRequest {Path=Path,IsDirectory=Node!=null,ExpectedSize=Node!=null?Allocated:Size,ExpectedLastWrite=File!=null?(DateTime?)File.LastWrite:null};
        }
    }

    // 용량 분석. 지도(Map)는 드라이브 화면의 왼쪽 단에, 이 부품(자세한 목록과 삭제)은 그 아래 전체 너비에 놓인다.
    class StorageAnalysisView : StorageWorkView
    {
        const int PageSize=200, MapTiles=9;
        public readonly UiStack Map=new UiStack();
        readonly UiHead mapHead=new UiHead(""),detailHead=new UiHead("분석 결과 자세히 보기","체크한 항목만 지웁니다");
        readonly StorageTreemap treemap=new StorageTreemap {Visible=false};
        readonly UiText startTitle=new UiText("",16,true), startNote=UiText.Muted("");
        readonly UiStack startCard;
        readonly UiButton startButton,scanButton,folderButton,upButton,explorer,deleteButton,previous,next;
        readonly UiFillRow placeRow;
        readonly ComboBox categoryChoice=new UiComboBox {DropDownStyle=ComboBoxStyle.DropDownList,Width=S(230),AccessibleName="파일 종류"};
        readonly TextBox targetPath=new TextBox {Font=UiFonts.Get(14),BorderStyle=BorderStyle.FixedSingle,AccessibleName="분석할 위치"}, location=new TextBox {Font=UiFonts.Get(14),BorderStyle=BorderStyle.FixedSingle,ReadOnly=true,AccessibleName="지금 보는 폴더"};
        readonly TextBox record=new TextBox {Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,AutoSize=false,Height=S(220),AccessibleName="작업 기록"};
        readonly CheckBox filesVisible=new UiCheckBox {Text="이 폴더의 파일도 보기",AutoSize=true};
        readonly UiText progress=UiText.Muted("",13),pathProgress=UiText.Muted("",13),resultNote=UiText.Muted("",13);
        readonly UiText pageInfo=UiText.Muted("",13),selection=new UiText("");
        readonly UiFlowTable folders=new UiFlowTable(0,12,"이름:240","디스크 사용량:135:r","상위 대비:140","크기:130:r","파일 수:85:r","수정 날짜:160","상태:130") {CheckBoxes=true,PercentageColumn=2,InlineBarColumn=2,SortColumn=1,SortDescending=true,AccessibleName="폴더별 사용량"};
        readonly UiFlowTable largest=new UiFlowTable(1,12,"이름:240","경로:380","디스크 사용량:140:r","크기:140:r","종류:160","수정 날짜:160") {CheckBoxes=true,AccessibleName="큰 파일"};
        readonly UiBarList categories=new UiBarList();
        readonly ChoiceBar tabs=new ChoiceBar("폴더별","큰 파일 500개","종류별","작업 기록");
        readonly Control[] panels;
        readonly FlowLayoutPanel paging=new FlowLayoutPanel {AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,WrapContents=false};
        readonly Dictionary<string,StorageEntry> selected=new Dictionary<string,StorageEntry>(StringComparer.OrdinalIgnoreCase);
        CancellationTokenSource scanCancel;
        internal DiskUsageResult Result;
        DiskUsageNode current;
        List<DiskUsageFile> ownFiles=new List<DiskUsageFile>();
        List<StorageEntry> entries=new List<StorageEntry>();
        int page,listingVersion;
        bool scanning,deleting,listing,syncing,stale,failed;
        string resultSummary="";
        // 분석할 위치가 바뀌었다 (드라이브 카드의 선택 표시용)
        internal event Action TargetChanged;
        internal string Target {get{return targetPath.Text;}set{if(!scanning&&!deleting)targetPath.Text=value;}}
        internal string TargetDrive {get{try{return System.IO.Path.GetPathRoot(targetPath.Text.Trim());}catch(ArgumentException){return "";}}}

        public StorageAnalysisView()
        {
            scanButton=Button("분석하기",ScanClick);folderButton=Button("폴더 선택",ChooseFolder);startButton=Button("분석하기",ScanClick);startButton.Primary=true;
            upButton=Button("상위로",()=>{if(current!=null&&current.Parent!=null)EnterFolder(current.Parent);});
            explorer=Button("탐색기에서 열기",()=>OpenExplorer(FocusedEntry()!=null?FocusedEntry().Path:current!=null?current.FullPath:null));
            startCard=UiStack.Card(startTitle,Gap(startNote,6),Gap(startButton,16));startCard.Padding=new Padding(S(24));
            placeRow=new UiFillRow(location,upButton,explorer);
            Map.Controls.AddRange(new Control[]{mapHead,new UiFillRow(targetPath,folderButton,scanButton),Gap(placeRow,8),Gap(startCard,12),Gap(treemap,12),Gap(progress,12),pathProgress,resultNote});
            targetPath.TextChanged+=(s,e)=>{ShowState();if(TargetChanged!=null)TargetChanged();};
            targetPath.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Enter&&!scanning){e.SuppressKeyPress=true;ScanClick();}};
            filesVisible.CheckedChanged+=(s,e)=>{if(current!=null)EnterFolder(current);};
            previous=Button("이전",()=>{page--;RenderFolder();});next=Button("다음",()=>{page++;RenderFolder();});
            folders.ItemCheck+=CheckEntry;largest.ItemCheck+=CheckEntry;
            folders.DoubleClick+=(s,e)=>{var entry=folders.SelectedItems.Count==0?null:folders.SelectedItems[0].Tag as StorageEntry;if(entry!=null)OpenEntry(entry);};
            folders.ColumnCaps[0]=S(420);largest.ColumnCaps[0]=S(300);
            SetupMenu(folders);SetupMenu(largest);
            categoryChoice.Items.Add("모든 종류");categoryChoice.SelectedIndex=0;categoryChoice.SelectedIndexChanged+=(s,e)=>RenderLargest();
            foreach(var table in new ListView[]{folders,largest})
            {
                table.HandleCreated+=(s,e)=>Post(SyncChecks);
                table.VisibleChanged+=(s,e)=>Post(SyncChecks);
            }
            deleteButton=Button("선택 항목 삭제",DeleteSelected);
            panels=new Control[]{new UiStack(filesVisible,Gap(folders,8)),new UiStack(categoryChoice,Gap(largest,8)),categories,record};
            tabs.Changed+=i=>{ShowTab();SyncChecks();Post(SyncChecks);};
            previous.Margin=new Padding(0,0,S(8),0);paging.Controls.AddRange(new Control[]{previous,next});
            Controls.Add(detailHead);Controls.Add(tabs);foreach(var panel in panels)Controls.Add(Gap(panel,12));
            Controls.Add(Gap(pageInfo,10));Controls.Add(Gap(paging,6));Controls.Add(Gap(selection,16));Controls.Add(Gap(deleteButton,8));
            Visible=false;ShowTab();SetButtons();
        }
        void ShowTab(){for(int i=0;i<panels.Length;i++)panels[i].Visible=i==tabs.SelectedIndex;pageInfo.Visible=tabs.SelectedIndex==0;paging.Visible=tabs.SelectedIndex==0&&entries.Count>PageSize;selection.Visible=deleteButton.Visible=tabs.SelectedIndex<2;UiFlow.Reflow(this);}
        // 고른 드라이브의 결과가 있으면 지도를, 없으면 시작 안내를 보인다.
        void ShowState()
        {
            bool match=Result!=null&&string.Equals(TargetDrive,System.IO.Path.GetPathRoot(Result.Root.FullPath),StringComparison.OrdinalIgnoreCase),show=match&&!scanning;
            string place=StorageNames.Place(show&&current!=null?current.FullPath:targetPath.Text);mapHead.Text=(place.Length==0?"드라이브":place)+"에서 자리를 차지하는 것";mapHead.Note=show?"누르면 안쪽 폴더가 열립니다":"";
            treemap.Visible=placeRow.Visible=resultNote.Visible=show;startCard.Visible=!show;progress.Visible=show||scanning||failed||stale;pathProgress.Visible=scanning;startButton.Visible=!scanning;
            startTitle.Text=scanning?"분석하고 있습니다":stale?"파일을 지웠습니다. 크기를 다시 재 주세요":"아직 분석하지 않았습니다";
            startNote.Text=scanning?"다른 화면을 봐도 계속 진행합니다.":"폴더마다 디스크를 얼마나 쓰는지 잽니다. 드라이브 전체는 몇 분까지 걸릴 수 있습니다. 파일은 읽기만 합니다.";
            scanButton.Text=scanning?"취소":match?"다시 분석":"분석하기";detailHead.Text=(Result==null?"":StorageNames.Place(Result.Root.FullPath)+" ")+"분석 결과 자세히 보기";Visible=Result!=null||record.TextLength>0;UiFlow.Reflow(this);
        }
        internal void UpdateDrives(List<DriveVolumeInfo> drives)
        {
            if(targetPath.TextLength>0)return;string system=System.IO.Path.GetPathRoot(Environment.SystemDirectory);
            var first=drives.FirstOrDefault(d=>d.Ready&&string.Equals(d.Name,system,StringComparison.OrdinalIgnoreCase))??drives.FirstOrDefault(d=>d.Ready);if(first!=null)targetPath.Text=first.Name;
        }
        void ChooseFolder(){using(var dialog=new FolderBrowserDialog {Description="용량을 분석할 폴더 선택",ShowNewFolderButton=false})if(dialog.ShowDialog(this)==DialogResult.OK)targetPath.Text=dialog.SelectedPath;}
        void ScanClick(){if(scanning){if(scanCancel!=null){try{scanCancel.Cancel();}catch(ObjectDisposedException){}}scanButton.Text="취소 중…";scanButton.Enabled=false;}else StartScan(targetPath.Text);}
        internal void StartScan(string path)
        {
            if(Closed||scanning||deleting)return;var ready=Handle; // 목록이 아직 숨어 있어도 결과를 받을 수 있게 한다
            targetPath.Text=path;scanning=true;failed=false;listingVersion++;SetButtons();progress.Text="분석을 준비하는 중…";ShowState();
            var cancel=CancellationTokenSource.CreateLinkedTokenSource(Token);scanCancel=cancel;
            Task.Run(()=>DiskUsageScanner.Scan(path,cancel.Token,p=>Post(()=>
            {
                if(!scanning)return;progress.Text="파일 "+p.Files.ToString("N0")+"개, "+Fmt.Size(p.Bytes)+", "+p.Elapsed.ToString(@"hh\:mm\:ss")+" 지남";
                pathProgress.Text=p.CurrentPath;
            }))).ContinueWith(task=>
            {
                var error=task.Exception;cancel.Dispose();
                Post(()=>
                {
                    scanCancel=null;scanning=false;SetButtons();
                    if(task.Status!=TaskStatus.RanToCompletion){failed=true;progress.Text="분석하지 못했습니다: "+Failure(task);ShowState();return;}
                    ApplyResult(task.Result);
                });
            });
        }
        internal void ApplyResult(DiskUsageResult result)
        {
            Result=result;stale=false;selected.Clear();filesVisible.Checked=false;ownFiles.Clear();
            resultSummary=(result.Cancelled?"중간에 취소해서 일부만 잰 결과입니다. ":DateTime.Now.ToString("HH:mm")+"에 분석했습니다. ")+"파일 "+result.Root.Files.ToString("N0")+"개, 폴더 "+result.Root.Folders.ToString("N0")+"개를 "+(result.Elapsed.TotalMinutes>=1?(int)result.Elapsed.TotalMinutes+"분 ":"")+result.Elapsed.Seconds+"초 동안 확인했습니다. 디스크 사용량 "+Fmt.Size(result.Root.Allocated)+", 파일 크기 합계 "+Fmt.Size(result.Root.Size)+"입니다.";
            progress.Text=resultSummary;pathProgress.Text="";
            resultNote.Text=result.Note.Replace("·",", ")+(!result.IsAdmin&&result.Root.Inaccessible>0&&result.Note.IndexOf("관리자",StringComparison.Ordinal)<0?"\n관리자 권한으로 실행하면 읽지 못한 폴더를 더 많이 분석할 수 있습니다.":"");
            categoryChoice.Items.Clear();categoryChoice.Items.Add("모든 종류");foreach(var c in result.Categories)categoryChoice.Items.Add(c.Name);categoryChoice.SelectedIndex=0;
            long largestCategory=result.Categories.Select(c=>c.Allocated).DefaultIfEmpty(0).Max();
            categories.Set(result.Categories.Select(c=>new UiBarList.Item {Name=c.Name,Value=Fmt.Size(c.Allocated),Ratio=largestCategory>0?(double)c.Allocated/largestCategory:0,Note=(result.Root.Allocated>0?(c.Allocated*100.0/result.Root.Allocated).ToString("0.#")+"%, ":"")+"크기 "+Fmt.Size(c.Size)+", 파일 "+c.Files.ToString("N0")+"개"}));
            EnterFolder(result.Root);RenderLargest();UpdateSelection();tabs.SelectedIndex=0;ShowTab();ShowState();
        }
        void OpenEntry(StorageEntry entry){if(entry.OwnFiles){tabs.SelectedIndex=0;filesVisible.Checked=true;}else if(entry.Node!=null)EnterFolder(entry.Node);}
        // 큰 것 몇 개만 칸으로 두고 나머지는 "그 외"로 묶는다.
        void RenderMap()
        {
            var sorted=entries.Where(x=>x.Allocated>0).ToList();long total=sorted.Sum(x=>x.Allocated);int shown=sorted.Count<=MapTiles?sorted.Count:MapTiles-1;while(shown>1&&sorted[shown-1].Allocated<total*0.012)shown--;
            var tiles=sorted.Take(shown).Select(x=>
            {
                var n=x.Node;string name=x.OwnFiles?"이 폴더의 파일":n!=null?n.Name:x.File.Name;string note=x.OwnFiles?n.OwnFiles.ToString("N0")+"개":x.Reason!=null?"지울 수 없음":n!=null?"파일 "+n.Files.ToString("N0")+"개":x.File.Category;
                return new TreemapItem {Name=name,Note=note,Bytes=x.Allocated,Locked=x.Reason!=null&&!x.OwnFiles,Tip=x.Path+(x.Reason==null?"":"\n"+x.Reason),Open=n!=null&&!n.IsLink&&!n.ReadFailed?(Action)(()=>OpenEntry(x)):null};
            }).ToList();
            if(sorted.Count>shown)tiles.Add(new TreemapItem {Name="그 외 "+(sorted.Count-shown).ToString("N0")+"개",Bytes=sorted.Skip(shown).Sum(x=>x.Allocated),Rest=true,Tip="아래 폴더별 목록에서 모두 볼 수 있습니다"});
            treemap.Set(tiles);
        }
        void EnterFolder(DiskUsageNode node)
        {
            if(Closed||deleting||stale)return;
            if(node.IsLink){progress.Text="링크 폴더는 따라가지 않습니다.";return;}
            current=node;page=0;ownFiles.Clear();location.Text=node.FullPath;int version=++listingVersion;
            listing=filesVisible.Checked&&!node.ReadFailed&&!node.NotScanned;BuildEntries();ShowState();
            if(!listing)return;
            progress.Text="현재 폴더의 파일 목록을 읽는 중…";
            Task.Run(()=>{string error;var files=DiskUsageScanner.ListFiles(node.FullPath,out error);return new KeyValuePair<List<DiskUsageFile>,string>(files,error);}).ContinueWith(task=>
            {
                var error=task.Exception;Post(()=>
                {
                    if(version!=listingVersion||current!=node)return;listing=false;
                    if(task.Status!=TaskStatus.RanToCompletion){progress.Text="파일 목록 오류: "+Failure(task);BuildEntries();return;}
                    ownFiles=task.Result.Key;progress.Text=task.Result.Value??resultSummary;BuildEntries();
                });
            });
        }
        void BuildEntries()
        {
            if(current==null)return;
            entries=current.Children.Select(n=>new StorageEntry {Node=n}).ToList();
            if(filesVisible.Checked&&!listing)entries.AddRange(ownFiles.Select(f=>new StorageEntry {File=f}));
            else if(current.OwnFiles>0)entries.Add(new StorageEntry {Node=current,OwnFiles=true});
            entries=entries.OrderByDescending(x=>x.Allocated).ThenByDescending(x=>x.Size).ToList();RenderFolder();RenderMap();
        }
        static string State(DiskUsageNode node){return node.IsLink?"링크":node.ReadFailed?"읽을 수 없음":node.NotScanned?"검사 안 됨":"";}
        HardwareRow FolderRow(StorageEntry entry)
        {
            string name=entry.OwnFiles?"이 폴더의 파일 "+entry.Node.OwnFiles.ToString("N0")+"개" : entry.Node!=null?entry.Node.Name:entry.File.Name;
            if(entry.File!=null&&entry.File.CloudOnly)name+=" [클라우드 전용]";
            double ratio=current.Allocated>0?entry.Allocated*100.0/current.Allocated:0;
            string state=entry.Node!=null&&!entry.OwnFiles?State(entry.Node):entry.File!=null&&entry.File.CloudOnly?"클라우드 전용":entry.OwnFiles?(listing?"읽는 중…":"두 번 눌러 펼치기"):"";
            return new HardwareRow((entry.OwnFiles?"own:":"")+entry.Path,name,Fmt.Size(entry.Allocated),ratio.ToString("0.0")+"%",Fmt.Size(entry.Size),entry.Node!=null?(entry.OwnFiles?entry.Node.OwnFiles:entry.Node.Files).ToString("N0"):"1",Date(entry.Node!=null?entry.Node.LastWrite:entry.File.LastWrite),state)
                {Tag=entry,Checked=!entry.OwnFiles&&selected.ContainsKey(entry.Path),Color=entry.Reason!=null?(Color?)Palette.Muted:null,ToolTip=entry.Path+(entry.Reason==null?"":"\n"+entry.Reason)};
        }
        void RenderFolder()
        {
            int pages=Math.Max(1,(entries.Count+PageSize-1)/PageSize);page=Math.Max(0,Math.Min(page,pages-1));syncing=true;
            try{folders.UpdateRows(entries.Skip(page*PageSize).Take(PageSize).Select(FolderRow));}finally{syncing=false;}
            pageInfo.Text="항목 "+entries.Count.ToString("N0")+"개"+(pages>1?", "+pages+"쪽 가운데 "+(page+1)+"쪽":"")+". 두 번 누르면 안쪽 폴더가 열립니다.";paging.Visible=pages>1&&tabs.SelectedIndex==0;previous.Enabled=page>0;next.Enabled=page+1<pages;
            upButton.Enabled=current!=null&&current.Parent!=null&&!deleting;
        }
        void RenderLargest()
        {
            string category=categoryChoice.SelectedIndex>0?categoryChoice.SelectedItem as string:null;
            var files=Result==null?Enumerable.Empty<DiskUsageFile>():Result.LargestFiles.Where(f=>category==null||f.Category==category);
            syncing=true;try{largest.UpdateRows(files.Select(file=>
            {
                var entry=new StorageEntry {File=file};
                return new HardwareRow(file.FullPath,file.Name+(file.CloudOnly?" [클라우드 전용]":""),file.FullPath,Fmt.Size(file.Allocated),Fmt.Size(file.Size),file.Category,Date(file.LastWrite))
                    {Tag=entry,Checked=selected.ContainsKey(file.FullPath),Color=file.ProtectedReason!=null?(Color?)Palette.Muted:null,ToolTip=file.FullPath+(file.ProtectedReason==null?"":"\n"+file.ProtectedReason)};
            }));}finally{syncing=false;}
        }
        void CheckEntry(object sender,ItemCheckEventArgs e)
        {
            if(syncing)return;var table=(ListView)sender;var entry=table.Items[e.Index].Tag as StorageEntry;
            if(entry==null)return;
            if(deleting||scanning){e.NewValue=e.CurrentValue;return;}
            if(entry.Reason!=null){e.NewValue=CheckState.Unchecked;return;}
            if(e.NewValue==CheckState.Checked)selected[entry.Path]=entry;else selected.Remove(entry.Path);
            UpdateSelection();Post(SyncChecks);
        }
        void SyncChecks()
        {
            if(syncing||Closed||IsDisposed)return;
            syncing=true;try{foreach(var table in new ListView[]{folders,largest}){if(!table.IsHandleCreated||table.RecreatingHandle)continue;foreach(ListViewItem item in table.Items){if(item==null)continue;var entry=item.Tag as StorageEntry;item.Checked=entry!=null&&!entry.OwnFiles&&selected.ContainsKey(entry.Path);}}}finally{syncing=false;}
        }
        static bool Under(string child,string parent){return child.StartsWith(parent.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);}
        static List<StorageEntry> Effective(IEnumerable<StorageEntry> source)
        {
            var result=new List<StorageEntry>();foreach(var entry in source.OrderBy(x=>x.Path.Length))if(!result.Any(p=>p.Node!=null&&Under(entry.Path,p.Path)))result.Add(entry);return result;
        }
        void UpdateSelection(){selection.Text=selected.Count==0?"고른 항목이 없습니다":"고른 항목 "+selected.Count+"개, "+Fmt.Size(Effective(selected.Values).Sum(x=>x.Allocated));deleteButton.Enabled=selected.Count>0&&!scanning&&!deleting&&!stale;}
        void SetButtons(){scanButton.Enabled=startButton.Enabled=!deleting;folderButton.Enabled=!scanning&&!deleting;targetPath.ReadOnly=scanning||deleting;UpdateSelection();}
        StorageEntry FocusedEntry(){foreach(var table in new ListView[]{folders,largest})if(table.Focused&&table.SelectedItems.Count>0)return table.SelectedItems[0].Tag as StorageEntry;return folders.SelectedItems.Count>0?folders.SelectedItems[0].Tag as StorageEntry:null;}
        void SetupMenu(ListView list)
        {
            var menu=new ContextMenuStrip();menu.Items.Add("탐색기에서 열기",null,(s,e)=>{if(list.SelectedItems.Count>0){var item=list.SelectedItems[0].Tag as StorageEntry;if(item!=null)OpenExplorer(item.Path);}});list.ContextMenuStrip=menu;menu.Opening+=(s,e)=>UiTheme.StyleMenu(menu);
            list.MouseDown+=(s,e)=>{if(e.Button==MouseButtons.Right){var item=list.GetItemAt(e.X,e.Y);if(item!=null){list.SelectedItems.Clear();item.Selected=true;}}};
            list.Disposed+=(s,e)=>menu.Dispose();
        }
        void OpenExplorer(string path)
        {
            if(string.IsNullOrWhiteSpace(path))return;
            try{Process.Start(new ProcessStartInfo("explorer.exe","/select,\""+path+"\"") {UseShellExecute=true});}catch(Exception ex){progress.Text="탐색기 오류: "+ex.Message;}
        }
        void DeleteSelected()
        {
            if(scanning||deleting||selected.Count==0)return;
            var items=selected.Values.ToList();bool recycle;
            using(var dialog=new StorageDeleteDialog(items,S,UiFonts.Get(14),Effective(items).Sum(x=>x.Allocated))) {if(dialog.ShowDialog(this)!=DialogResult.OK)return;recycle=dialog.ToRecycleBin;}
            if(!recycle&&MessageBox.Show(this,"영구 삭제한 파일은 되돌릴 수 없습니다. 계속할까요?","영구 삭제 확인",MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            BeginDelete(items,recycle);
        }
        internal void BeginDelete(List<StorageEntry> items,bool recycle)
        {
            if(Closed||deleting||scanning)return;
            if(items.Any(x=>x.OwnFiles||x.Reason!=null))throw new InvalidOperationException("보호되거나 묶인 항목은 삭제할 수 없습니다.");
            deleting=true;SetButtons();var requests=items.Select(x=>x.Request()).ToList();
            Task.Run(()=>StorageCleaner.DeleteItems(requests,recycle,Token,(done,total)=>Post(()=>progress.Text="삭제 중 "+done+" / "+total))).ContinueWith(task=>
            {
                var error=task.Exception;Post(()=>
                {
                    deleting=false;SetButtons();
                    if(task.Status!=TaskStatus.RanToCompletion){record.AppendText("삭제 오류: "+Failure(task)+Environment.NewLine);tabs.SelectedIndex=3;return;}
                    var done=task.Result;var ok=new HashSet<string>(done.Where(x=>x.Ok).Select(x=>x.Path),StringComparer.OrdinalIgnoreCase);
                    long bytes=Effective(items.Where(x=>ok.Contains(x.Path))).Sum(x=>x.Allocated);
                    string message="성공 "+done.Count(x=>x.Ok)+"개 / "+done.Count+"개, "+(recycle?"휴지통 이동 대상 ":"확보 용량(분석 기준) ")+Fmt.Size(bytes)+(recycle?" (실제 공간 확보는 휴지통을 비운 후)":"");
                    record.AppendText(message+Environment.NewLine+string.Join(Environment.NewLine,done.Select(x=>(x.Ok?"[완료] ":"[실패] ")+x.Path+": "+(x.Ok?x.Note:x.Error)+(x.Ok||x.LockedBy.Count==0?"":" (쓰고 있는 프로그램: "+FileLocks.Names(x.LockedBy)+")")))+Environment.NewLine);
                    if(done.Any(x=>x.Ok))
                    {
                        stale=true;listingVersion++;Result=null;current=null;entries.Clear();selected.Clear();folders.UpdateRows(new HardwareRow[0]);largest.UpdateRows(new HardwareRow[0]);categories.Set(new UiBarList.Item[0]);treemap.Set(new TreemapItem[0]);
                        location.Text="";UpdateSelection();
                    }
                    string locked=FileLocks.Names(done.Where(x=>!x.Ok).SelectMany(x=>x.LockedBy));
                    progress.Text=message+(locked.Length>0?"\n"+locked+"에서 쓰고 있는 파일은 남겨 두었습니다. 닫고 다시 시도하면 지울 수 있습니다.":"");tabs.SelectedIndex=3;ShowTab();ShowState();
                });
            });
        }
        internal override void CancelWork(){if(scanCancel!=null){try{scanCancel.Cancel();}catch(ObjectDisposedException){}}base.CancelWork();}
    }

    class StorageDeleteDialog : Form
    {
        readonly RadioButton recycle;
        public bool ToRecycleBin {get{return recycle.Checked;}}
        public StorageDeleteDialog(List<StorageEntry> entries,Func<int,int> scale,Font font,long allocated)
        {
            Text="선택 항목 삭제 확인";Font=font;AutoScaleMode=AutoScaleMode.None;StartPosition=FormStartPosition.CenterParent;
            Size=new Size(scale(650),scale(420));MinimumSize=new Size(scale(480),scale(330));ShowInTaskbar=false;
            var root=new TableLayoutPanel {Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(scale(12))};root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.Percent,100));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var summary=new WrappingLabel {Text=entries.Count+"개, 디스크 사용량 "+Fmt.Size(allocated)+" 선택됨\n다음 경로를 삭제합니다 (앞쪽 10개)."};
            var paths=new TextBox {Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Both,WordWrap=false,Text=string.Join(Environment.NewLine,entries.Take(10).Select(x=>x.Path))};
            recycle=new RadioButton {Text="휴지통으로 이동",Checked=true,AutoSize=true};var permanent=new RadioButton {Text="영구 삭제",AutoSize=true};
            var choices=new FlowLayoutPanel {Dock=DockStyle.Top,AutoSize=true};choices.Controls.AddRange(new Control[]{recycle,permanent});
            var buttons=new FlowLayoutPanel {Dock=DockStyle.Bottom,AutoSize=true,FlowDirection=FlowDirection.RightToLeft};
            var cancel=new UiButton {Text="취소",DialogResult=DialogResult.Cancel,AutoSize=true};var ok=new UiButton {Text="삭제",DialogResult=DialogResult.OK,AutoSize=true};buttons.Controls.AddRange(new Control[]{cancel,ok});
            root.Controls.Add(summary,0,0);root.Controls.Add(paths,0,1);root.Controls.Add(choices,0,2);root.Controls.Add(buttons,0,3);Controls.Add(root);AcceptButton=ok;CancelButton=cancel;
            UiTheme.Apply(this);HandleCreated+=(s,e)=>{AppTheme.ApplyTitleBar(Handle,Palette.Dark);AppTheme.ApplyCaptionColor(Handle,AppTheme.ToColorRef(Palette.Background),AppTheme.ToColorRef(Palette.Border));};
        }
    }
}
