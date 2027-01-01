using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace MemDoctor
{
    partial class MainForm
    {
        class ResourceStats
        {
            public int Count,GdiRead,UserRead,MaxHandles,MaxGdi=-1,MaxUser=-1;
            public long Gdi,User;
            public void Add(ProcInfo p)
            {
                Count++;MaxHandles=Math.Max(MaxHandles,p.HandleCount);
                if(p.GdiObjects>=0){GdiRead++;Gdi+=p.GdiObjects;MaxGdi=Math.Max(MaxGdi,p.GdiObjects);}
                if(p.UserObjects>=0){UserRead++;User+=p.UserObjects;MaxUser=Math.Max(MaxUser,p.UserObjects);}
            }
        }
        readonly Dictionary<string,ResourceStats> resourceStats=new Dictionary<string,ResourceStats>();
        static string ProcessGroupKey(ProcInfo p){return "g:"+(string.IsNullOrEmpty(p.Path)?p.Name:p.Path).ToLowerInvariant();}
        void RefreshResourceStats(IEnumerable<Row> rows)
        {
            resourceStats.Clear();var byPid=snap.Procs.GroupBy(p=>p.Pid).ToDictionary(g=>g.Key,g=>g.First());
            var groups=snap.Procs.Where(p=>p.Pid!=0).ToLookup(ProcessGroupKey);
            foreach(var row in rows)
            {
                var stats=new ResourceStats();resourceStats[row.Key]=stats;
                if(row.Pid!=0){ProcInfo p;if(byPid.TryGetValue(row.Pid,out p))stats.Add(p);continue;}
                var seen=new HashSet<int>();
                foreach(var target in row.Targets){ProcInfo p;if(byPid.TryGetValue(target.Key,out p)&&seen.Add(p.Pid))stats.Add(p);}
                // Protected members are absent from Targets, but their resource readings count too.
                foreach(var p in groups[row.Key])if(seen.Add(p.Pid))stats.Add(p);
            }
        }
        static int ResourceLevel(long value,long large,long huge){return value>=huge?2:value>=large?1:0;}
        int ProcessResourceSeverity(Row row,int column)
        {
            ResourceStats stats;if(row==null||!resourceStats.TryGetValue(row.Key,out stats))return 0;
            return column==6?ResourceLevel(stats.MaxHandles,Diagnosis.LargeHandles,Diagnosis.HugeHandles)
                :column==7?ResourceLevel(stats.MaxGdi,Diagnosis.LargeGuiObjects,Diagnosis.HugeGuiObjects)
                :column==8?ResourceLevel(stats.MaxUser,Diagnosis.LargeGuiObjects,Diagnosis.HugeGuiObjects):0;
        }
        string ProcessResourceTip(Row row,int column)
        {
            if(ProcessResourceSeverity(row,column)==0)return null;
            return column==6?"보통 수천 개 이하입니다. 다시 시작하면 돌아옵니다":"프로세스 하나의 한도인 10,000개에 가깝습니다";
        }
        void HandleHomeFinding(Finding finding)
        {
            if(finding==null)return;
            if(finding.Id=="handles.large"||finding.Id=="gui.large")
            {
                bool handles=finding.Id=="handles.large";
                var target=snap==null?null:snap.Procs.Where(p=>p.Pid!=0&&(handles?p.HandleCount>=Diagnosis.LargeHandles:Math.Max(p.GdiObjects,p.UserObjects)>=Diagnosis.LargeGuiObjects))
                    .OrderByDescending(p=>handles?p.HandleCount:Math.Max(p.GdiObjects,p.UserObjects)).FirstOrDefault();
                if(target==null){Navigate(NavSections.Processes);lblStatus.Text="새로 읽은 값에는 기준을 넘는 프로세스가 없습니다.";return;}
                string key=ProcessGroupKey(target);RevealProgram(row=>chkIndividual.Checked?row.Pid==target.Pid:row.Key==key,"지금은 실행 중이 아닙니다.");return;
            }
            if(finding.Id=="pooltag.large")
            {
                int first=finding.Title.IndexOf('\''),last=first<0?-1:finding.Title.IndexOf('\'',first+1);
                if(last>first)ShowPool(finding.Title.Substring(first+1,last-first-1));else Navigate(NavSections.KernelPool);return;
            }
            if(finding.Id=="unknown"||finding.Id=="unknown.trend"){Navigate(UiSections.Cause);return;}
            HandleFindingAction(finding.Action);
        }
    }
}
