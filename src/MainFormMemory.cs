using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace MemDoctor
{
    // 메모리 메뉴의 화면을 만들고, 보이는 화면만 새로 그린다.
    partial class MainForm
    {
        CauseView causeView; CompositionView compositionView;
        void RegisterMemoryPages()
        {
            causeView = new CauseView(); causeView.Navigate += Navigate; causeView.PoolRequested += ShowPool; causeView.ProgramRequested += ShowProgram; causeView.SaveRequested += SaveSnapshotNow;
            AddMemoryActions(RegisterPage(UiSections.Cause, causeView, false, causeView.Title));
            compositionView = new CompositionView(); compositionView.ResetPeaksRequested += ResetPeaks; compositionView.ProgramRequested += ShowProgram;
            AddMemoryActions(RegisterPage(NavSections.Memory, compositionView, false, compositionView.Title));
        }
        void AddMemoryActions(UiPage page)
        {
            page.Header.AddAction("메모리 정리", (s, e) => Navigate(NavSections.MemoryCleanup));
            page.Header.AddAction("페이지 파일 설정", (s, e) => { Navigate(NavSections.MemoryCleanup); optPagefile.Focus(); }, true);
        }
        // 새 표본이 오거나 화면을 옮기거나 테마를 바꾼 뒤에 부른다. 숨은 화면은 건드리지 않는다.
        void RenderSection()
        {
            if (snap == null || !ShouldRender) return;
            switch (currentSection)
            {
                case UiSections.Cause: case NavSections.Memory:
                    if (!snap.PerfOk) { SetHeader(currentSection, "메모리 정보를 읽지 못했습니다", ""); return; }
                    if (currentSection == NavSections.Memory) { compositionView.Apply(snap, diagnosisGroups, zombies, pagefile, peaks); SetHeader(NavSections.Memory, compositionView.Title, compositionView.Subtitle); return; }
                    RefreshPoolStatuses(); causeView.Apply(snap, diagnosisGroups, zombies, pagefile, leakTracker, poolGrowth, poolLeaks, PoolUse); SetHeader(UiSections.Cause, causeView.Title, causeView.Subtitle); return;
                case NavSections.Processes: UpdateProcList(); return;
                case NavSections.KernelPool: UpdatePoolList(); return;
                case NavSections.Zombies: UpdateZombieTab(); return;
                case NavSections.MemoryCleanup:
                    UpdateCleanup(); SetHeader(NavSections.MemoryCleanup, "RAM은 " + Fmt.GB(snap.PhysAvail) + ", 할당은 " + Fmt.GB(Math.Max(0, snap.CommitLimit - snap.CommitTotal)) + " 남았습니다", "고른 일만 실행합니다. 할당 한도를 늘리는 것은 페이지 파일뿐이고, 나머지는 RAM이나 디스크를 비웁니다."); return;
                case UiSections.Startup: startupView.Apply(diagnosisGroups); return;
                case UiSections.Preset: presetView.Apply(snap, diagnosisGroups, KillPresets.Load(settings), killing); Page(UiSections.Preset).Header.Title = presetView.Title; return;
            }
        }
        void SetHeader(string id, string title, string subtitle) { var header = Page(id).Header; header.Title = title; header.Subtitle = subtitle; }
        void ShowPool(string tag) { focusedPoolTag = tag; Navigate(NavSections.KernelPool); var target = snap == null || snap.Pools == null ? null : snap.Pools.FirstOrDefault(p => p.Tag.Trim() == tag); if (target != null && poolList.Select(target.Tag)) poolList.Focus(); }
        async void SaveSnapshotNow() { Navigate(UiSections.Snapshots); while (!closing && !snapshotView.IsDisposed && snapshotView.IsBusy) await Task.Delay(50); if (!closing && !snapshotView.IsDisposed) await snapshotView.SaveCurrent(); }
    }
}
