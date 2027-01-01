using System;
using System.Windows.Forms;

namespace MemDoctor
{
    partial class MainForm
    {
        Timer hardwareWarmupTimer, initialTempEstimateTimer;
        bool hardwareWarmupScheduled, initialTempEstimateStarted;

        void ScheduleHardwareWarmup()
        {
            if (hardwareWarmupScheduled || closing || IsDisposed) return;
            hardwareWarmupScheduled = true;
            hardwareWarmupTimer = new Timer { Interval = 500 };
            hardwareWarmupTimer.Tick += (s, e) =>
            {
                DisposeStartupTimer(ref hardwareWarmupTimer);
                if (!closing && !IsDisposed) RefreshHardware();
            };
            hardwareWarmupTimer.Start();
        }

        void ScheduleInitialTempEstimate()
        {
            if (closing || IsDisposed || initialTempEstimateStarted) return;
            // RestoreSettings may already have selected this page before collectors start.
            if (screenshotDir != null || currentSection == NavSections.MemoryCleanup)
            {
                EnsureInitialTempEstimate();
                return;
            }
            if (initialTempEstimateTimer != null) return;
            initialTempEstimateTimer = new Timer { Interval = 30000 };
            initialTempEstimateTimer.Tick += (s, e) => EnsureInitialTempEstimate();
            initialTempEstimateTimer.Start();
        }

        void EnsureInitialTempEstimate()
        {
            if (closing || IsDisposed || initialTempEstimateStarted) return;
            RefreshTempEstimateAsync();
        }

        static string TempEstimateDescription(TempResult estimate)
        {
            string size = estimate == null ? "계산하는 중입니다." :
                "약 " + Fmt.Size(estimate.Bytes) + " (" + estimate.Files + "개 파일).";
            return string.Join(", ", Cleaner.TempDirs()) + "\n정리할 크기: " + size +
                " 사용 중인 파일과 최근 24시간 안에 바뀐 파일은 건너뜁니다. 디스크 공간만 늘고 메모리에는 영향이 없습니다.";
        }

        static void DisposeStartupTimer(ref Timer value)
        {
            if (value == null) return;
            value.Stop();
            value.Dispose();
            value = null;
        }

        void DisposeStartupTimers()
        {
            DisposeStartupTimer(ref hardwareWarmupTimer);
            DisposeStartupTimer(ref initialTempEstimateTimer);
        }
    }
}
