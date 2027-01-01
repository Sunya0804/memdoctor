using System;
using System.Collections.Generic;

namespace MemDoctor
{
    // 하드웨어 모니터가 한 번 측정한 결과. HardwareMonitor.Sample()이 매번 새 객체를 만들어 돌려주며, 이후 수정되지 않는다.
    // 값을 얻지 못한 항목은 null(숫자는 double?/long?)이고, 그 이유는 각 섹션의 Note/Source에 적힌다.
    class HardwareSnapshot
    {
        public DateTime Time = DateTime.Now;
        public double IntervalSeconds;          // 직전 Sample()과의 간격. 첫 측정이면 0 (이때 속도·사용률 값은 null 또는 0)
        public CpuInfo Cpu = new CpuInfo();
        public List<GpuInfo> Gpus = new List<GpuInfo>();
        public NetworkInfo Network = new NetworkInfo();
        public StorageInfo Storage = new StorageInfo();
        public List<ProgramUsage> Programs;      // null이면 첫 표본을 기다리는 중("측정 중"), CPU·메모리·디스크 각 상위 10개의 합집합
        public SystemSummary System = new SystemSummary();
        public List<string> Errors = new List<string>(); // 섹션 단위로 실패한 수집 ("GPU: ..." 형식). 다른 섹션 값은 정상일 수 있음
        public double CollectMilliseconds;      // 이번 Sample()에 걸린 시간
    }

    class CpuInfo
    {
        public string Name = "";
        public int PhysicalCores, LogicalProcessors;
        public int BaseMhz;                     // Win32_Processor.MaxClockSpeed (기본 클럭)
        public double? UsagePercent;            // 전체 사용률 (작업 관리자와 같은 % Processor Utility, 0~100)
        public double? EffectiveMhz;            // 전체 평균 실효 클럭 (부스트 반영)
        public double? MaxCoreMhz;              // 논리 프로세서 중 가장 높은 실효 클럭
        public List<CpuCoreSample> PerCore = new List<CpuCoreSample>(); // 논리 프로세서별
        public double? TemperatureC;
        public string TemperatureSource = "";   // 값을 얻은 출처 (예: "LibreHardwareMonitor: Core (Tctl/Tdie)")
        public string TemperatureNote = "";     // 값이 없거나 부정확할 수 있는 이유
        public double? PackagePowerW;           // LibreHardwareMonitor 실행 중일 때만
    }

    class CpuCoreSample
    {
        public int Index;                       // 논리 프로세서 번호 (0부터)
        public double? UsagePercent;
        public double? EffectiveMhz;
    }

    class GpuInfo
    {
        public string Name = "";
        public string Vendor = "";              // "NVIDIA", "AMD", "Intel", 그 외 ""
        public string Luid = "";                // 어댑터 식별자 (예: "0x00000000_0x0001A2B3"). 측정 간 같은 GPU를 찾는 키
        public bool IsIntegrated;               // 내장 GPU로 판단되면 true (공유 메모리 위주)
        public double? UsagePercent;            // 가장 바쁜 엔진 기준 사용률 (작업 관리자와 같은 방식)
        public List<GpuEngineUsage> Engines = new List<GpuEngineUsage>(); // 엔진 종류별 사용률 (3D, Copy, VideoDecode ...)
        public double? TemperatureC;
        public double? TemperatureWarningC;     // 드라이버가 알려 준 경고 온도 (없으면 null)
        public double? CoreClockMhz;
        public double? MaxCoreClockMhz;
        public double? MemoryClockMhz;
        public double? FanRpm;
        public double? FanPercent;              // NVML만 제공
        public double? PowerW;                  // NVML만 제공
        public double? PowerLimitW;             // NVML만 제공
        public double? PowerPercent;            // 드라이버 기준 전력 비율 (D3DKMT)
        public long? DedicatedUsedBytes, DedicatedTotalBytes;
        public long? SharedUsedBytes, SharedTotalBytes;
        public List<GpuProcessUsage> TopProcesses = new List<GpuProcessUsage>(); // 사용률 높은 순, 최대 10개
        public string Source = "";              // 사용한 출처 (예: "NVML, D3DKMT, 성능 카운터")
        public string Note = "";                // 일부 값이 없는 이유
    }

    class GpuEngineUsage
    {
        public string EngineType = "";          // 성능 카운터의 engtype (3D, Copy, VideoDecode, Compute_0 ...)
        public double UsagePercent;
    }

    class GpuProcessUsage
    {
        public int Pid;
        public string Name = "";
        public double UsagePercent;             // 그 프로세스가 가장 많이 쓴 엔진의 사용률
        public long DedicatedBytes;
    }

    class NetworkInfo
    {
        public List<NetAdapterInfo> Adapters = new List<NetAdapterInfo>(); // 연결된(Up) 어댑터만, 루프백 제외
        public double TotalSendBps, TotalReceiveBps; // 바이트/초 (비트 아님)
        public List<NetProcessUsage> TopProcesses = new List<NetProcessUsage>(); // 최대 15개
        public bool PerProcessBytesAvailable;   // true면 TopProcesses의 속도·누적 값이 유효, false면 Connections만 유효
        public string PerProcessSource = "";    // "ETW (Microsoft-Windows-Kernel-Network)" 또는 "TCP 연결 목록"
        public string PerProcessNote = "";      // 프로세스별 사용량을 못 얻는 이유 등
    }

    class NetAdapterInfo
    {
        public string Id = "", Name = "", Description = "", Type = "";
        public long LinkSpeedBps;               // 링크 속도 (비트/초, 어댑터가 보고한 값)
        public double SendBps, ReceiveBps;      // 바이트/초
        public long TotalSentBytes, TotalReceivedBytes; // 어댑터가 켜진 이후 누적
        public string IPv4 = "";
    }

    class NetProcessUsage
    {
        public int Pid;
        public string Name = "";
        public double SendBps, ReceiveBps;      // 바이트/초 (PerProcessBytesAvailable일 때만 의미 있음)
        public long TotalSentBytes, TotalReceivedBytes; // 모니터 시작 이후 누적
        public int Connections;                 // 현재 연결된(ESTABLISHED) TCP 연결 수
    }

    class ProgramUsage
    {
        public string Name = "";                // 표시 이름 (프로그램 화면의 묶음 이름과 같음)
        public int Pid;                         // 대표 PID (묶음에서 물리 메모리가 가장 큰 프로세스)
        public int Count;                       // 묶인 프로세스 수
        public double CpuPercent;               // 논리 프로세서 전체를 100%로 본 사용률
        public long PrivateBytes;               // 물리 메모리 (개인 작업 집합)
        public double? ReadBps, WriteBps;       // 디스크 읽기·쓰기 (바이트/초). 문서에 없는 자리라 확인할 수 없으면 null
    }

    class StorageInfo
    {
        public List<DriveVolumeInfo> Drives = new List<DriveVolumeInfo>();
        public List<PhysicalDiskInfo> Disks = new List<PhysicalDiskInfo>();
        public string Note = "";                // 온도·수명 등을 못 얻은 이유
    }

    class DriveVolumeInfo
    {
        public string Name = "";                // "C:\"
        public string Label = "", Format = "", DriveType = ""; // DriveType: "고정", "이동식", "네트워크", "CD-ROM", "RAM" 등
        public bool Ready;
        public long TotalBytes, FreeBytes, UsedBytes;
        public double UsedPercent;
        public int? DiskNumber;                 // 이 볼륨이 있는 물리 디스크 번호 (알 수 없으면 null)
    }

    class PhysicalDiskInfo
    {
        public int Number;                      // 디스크 번호 (디스크 관리의 "디스크 0")
        public string Model = "", MediaType = "", BusType = "", Health = ""; // Health: "정상", "경고", "비정상", "알 수 없음"
        public long SizeBytes;
        public List<string> DriveLetters = new List<string>(); // "C:", "D:" ...
        public double? ReadBps, WriteBps;       // 바이트/초
        public double? ActivePercent;           // 활성 시간 % (작업 관리자와 같은 방식)
        public double? TemperatureC;            // 관리자 권한 필요
        public double? WearPercent;             // SSD 수명 소모율 (0 = 새것). 관리자 권한 + 드라이버 지원 필요
    }

    class SystemSummary
    {
        public string ComputerName = "", OsName = "", OsVersion = "", Motherboard = "", Bios = "";
        public TimeSpan Uptime;
        public bool IsAdmin;
    }
}
