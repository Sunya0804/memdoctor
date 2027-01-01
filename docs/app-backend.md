# 1단계 UI 개편 백엔드 (2026-10-19)

담당: Claude (백엔드). 화면은 Codex 담당.
새 파일: `src/AppSettings.cs`, `src/AppElevation.cs`, `src/Diagnosis.cs`, `tests/backend/AppTests.cs`.
`tests/backend/run-tests.ps1`의 백엔드 목록에 새 파일 3개를 추가했다. 테스트는 55개다.

## 1. 설정 저장 — `AppSettings` (AppSettings.cs)

- 저장 위치: `%APPDATA%\MemDoctor\settings.ini`. 형식은 UTF-8 `키=값` 줄이다.
- 읽기와 저장:
  - `AppSettings.Load(AppSettings.DefaultPath)`는 예외를 던지지 않는다. 파일이 깨졌으면 기본값을 쓰고, 이유는 `LoadError`에 남는다.
  - `Save(out error)`는 임시 파일에 쓴 뒤 교체한다. 실패하면 false를 반환한다.
- 스크린숏 모드와 테스트에서는 `AppSettings.InMemory()`를 쓴다. 파일을 읽지도 쓰지도 않는다.
- 값 읽기:
  - `GetString`, `GetBool`
  - `GetInt(key, 기본값, 최소, 최대)`: 범위를 벗어나면 기본값
  - `GetChoice(key, 기본값, 허용값...)`
  - 형식이 잘못된 값은 모두 기본값으로 처리한다.
- 값 쓰기:
  - `Set(key, string|int|bool)`, `Remove`. 값이 실제로 바뀌면 `Dirty`가 true가 된다.
  - 키는 영문, 숫자, `.`, `_`, `-`만 쓸 수 있다. 다른 문자가 있으면 `ArgumentException`.
- 창 위치:
  - `SetWindow(일반 크기 Rectangle, 최대화 여부)`로 저장한다.
  - `GetWindow(화면 작업 영역들, 최소 크기)`는 현재 모니터 배치에 맞춘 Rectangle을 돌려준다. 모니터가 빠져 제목 표시줄이 보이지 않으면 null이므로, 그때는 기본 위치를 쓴다.
  - 최대화 상태의 창은 `RestoreBounds`를 저장할 것.
- 키 상수는 `SettingKeys`에 있다:
  - 창 위치·최대화
  - 마지막 화면 `nav.section`
  - 사이드바 접힘
  - 자동 새로고침, 주기 `RefreshChoices = 1,2,3,5,10`
  - 프로그램 목록 모드와 정렬, 커널 풀 정렬
  - 새 키가 필요하면 백엔드에 요청한다.
- 화면 ID는 `NavSections`에 있다:
  - `home`, `memory`, `processes`, `zombies`, `pool`, `cpu`, `gpu`, `network`, `storage`, `cleanup.memory`, `cleanup.storage`
  - `Normalize()`는 모르는 값을 `home`으로 바꾼다.

## 2. 관리자로 다시 실행 — `AppElevation` (AppElevation.cs)

- `AppElevation.IsAdmin`
- `RelaunchAsAdmin(args, out error)`
  - 같은 exe를 `runas`로 실행하고 `Started`, `Cancelled`(UAC에서 "아니요"), `Failed` 중 하나를 돌려준다.
  - `Started`이면 호출한 쪽이 **설정을 먼저 저장한 뒤** 자기 창을 닫는다. 새 창이 시작할 때 설정을 읽기 때문이다.
  - `Cancelled`이면 조용히 무시하거나 상태 표시줄에 안내만 한다.
- 이 메서드는 UAC 창을 띄우는 동안 블로킹하므로 UI 스레드에서 불러도 된다(사용자 동작에 대한 응답이다).

## 3. 홈 진단 — `Diagnosis` (Diagnosis.cs)

`Diagnosis.Evaluate(new DiagnosisInput { ... })`는 `DiagnosisResult`를 돌려준다. 계산이 가볍기 때문에 UI 스레드에서 매번 불러도 된다.

| 입력 | 내용 |
|---|---|
| `Snap` | 필수. 없거나 `PerfOk == false`이면 "collect" 카드 하나만 나온다 |
| `Groups` | null이면 내부에서 `Grouping.Groups(Snap)`을 계산한다. 이미 계산한 값이 있으면 넘긴다 |
| `Zombies`, `Pagefile`, `PoolCandidates` | MainForm의 기존 필드. 아직 없으면 null |
| `IsAdmin` | |
| `History` | `MemoryHistory`. 증가 추세를 판정할 때 쓴다 |
| `Drives` | 마지막 `HardwareSnapshot.Storage.Drives` |

결과:
- `Overall`: 가장 높은 수준. `FindingLevel`은 Info=0, Warning=1, Critical=2이고 `Palette.ForLevel((int)level)`과 맞는다.
- `Headline`: 예) "조치가 필요한 문제 1건, 주의 3건", "특별한 이상이 없습니다"
- `Summary`: 가장 높은 수준의 항목 제목과 값을 3개까지 이은 문자열
- `Findings`: 위험, 주의, 참고 순서로 정렬돼 있다.

`Finding`의 필드는 `Id`, `Level`, `Title`, `Value`(큰 숫자, 없으면 ""), `Detail`, `Action`, `ActionText`(버튼 글자)이다.

| Id | 조건 | 수준 | Action |
|---|---|---|---|
| `zombies` | 좀비 > 3000 | 2만 초과면 위험 | ShowZombies |
| `commit` | 커밋 ≥ 75% | 90% 이상이면 위험 | 고정 페이지 파일이면 ShowMemoryCleanup, 아니면 ShowProcesses |
| `ram` | RAM > 92% (새 항목) | 97% 초과면 위험 | ShowProcesses |
| `unknown` | 출처 불명 > 15% | 30% 초과면 위험 | ShowMemory |
| `nonpaged` | 논페이지드 > 1GB | 2GB 초과면 위험 | ShowKernelPool |
| `nonpaged.trend` | 최근 1시간(20분 이상 기록) 기울기 ≥ 50MB/h (새 항목) | 주의 | ShowKernelPool |
| `unknown.trend` | 같은 방식, ≥ 512MB/h (새 항목) | 주의 | ShowZombies 또는 ShowMemory |
| `disk.C:` 등 | 고정 드라이브 여유 < 10% 또는 < 10GB (새 항목) | < 5% 또는 < 2GB면 위험 | ShowStorageCleanup |
| `admin` | 일반 권한 (새 항목) | 참고 | RelaunchAsAdmin |
| `devtools` | AI·개발 도구 실행 중 | 참고 | ShowProcesses |
| `top` | 커밋이 가장 큰 프로그램 | 참고 | ShowProcesses |

`FindingAction`을 화면으로 연결하는 방법:
- `ShowX`는 `NavSections`의 같은 이름 화면으로 이동한다.
- `ShowMemoryCleanup`은 `cleanup.memory`, `ShowStorageCleanup`은 `cleanup.storage`로 이동한다.
- `RelaunchAsAdmin`은 2장의 절차를 따른다.

`MemoryMath`:
- `UnknownCommit`, `CommitRatio`, `RamRatio`, `UnknownRatio`
- 개요 카드와 차트도 이 값을 써서 진단과 숫자가 어긋나지 않게 한다.

## 4. 메모리 기록 — `MemoryHistory` (Diagnosis.cs)

- `new MemoryHistory()`: 5초 간격으로 최대 1440개, 즉 2시간을 메모리에만 보관한다. 앱을 끄면 사라진다.
- `Push(snapshot, zombies)`는 `RefreshAll` 성공 직후 UI 스레드에서 부른다.
  - 5초보다 짧은 간격으로 들어온 값은 마지막 표본을 덮어쓴다.
  - `PerfOk == false`이거나 시각이 거꾸로 가면 버린다.
- `Samples`, `Last`, `Since(시각)`은 그래프용이다. 필드: `PhysUsed`, `PhysTotal`, `CommitTotal`, `CommitLimit`, `KernelNonpaged`, `KernelPaged`, `UnknownCommit`, `Zombies`(-1이면 검사 전).
- `Trend(선택 함수, 기간)`은 최소제곱 기울기(바이트/시간), 변화량, 기간을 돌려준다.

## 5. 검증

- `tests\backend\run-tests.ps1 -FullCompile`: passed 55, failed 0, src 전체 컴파일 성공.
- 새 테스트 8개:
  - 설정 저장과 다시 읽기, 이스케이프
  - 깨진 파일과 잘못된 값
  - 창 위치 화면 맞춤
  - 인수 따옴표 처리
  - 진단 기준과 경계값
  - 디스크·제한 모드·수집 실패
  - 기록 간격·용량·기울기
  - 실제 수집으로 진단 실행
- 확인하지 못한 것: UAC를 통한 실제 재실행은 창이 떠서 자동 테스트에 넣지 않았다.

---

# 2단계 테마 백엔드 (2026-10-19)

새 파일: `src/AppTheme.cs`. 테스트 2개를 추가해 전체 57개가 됐다.

## AppTheme (AppTheme.cs)
- 설정 키는 `SettingKeys.Theme = "ui.theme"`이다. 값은 `"system"`(기본), `"light"`, `"dark"`이다.
- `AppTheme.Parse(string)`는 모르는 값을 System으로 처리한다. `ToSetting(ThemeMode)`은 그 반대로 바꾼다.
- `SystemPrefersDark()`는 Windows "앱 모드"가 어두움인지 알려 준다(레지스트리 `AppsUseLightTheme == 0`). 읽지 못하면 false이다.
  - 시스템 설정이 바뀌면 `Microsoft.Win32.SystemEvents.UserPreferenceChanged`(Category == General)가 온다. 프론트엔드에서 구독하고, 폼이 닫힐 때 반드시 해제한다.
- `HighContrast`: 고대비 모드 여부.
- `ResolveDark(mode, systemDark, highContrast)`는 실제로 어두운 모양을 쓸지 정한다. 고대비 모드에서는 항상 false이므로 그때는 SystemColors를 쓴다.
- 핸들이 만들어진 뒤 부르는 것들:
  - `ApplyTitleBar(hwnd, dark)`: 제목 표시줄 어둡게/밝게 (DWM 속성 20, 실패하면 19).
  - `ApplyCaptionColor(hwnd, colorRef, borderRef)`: Windows 11에서 제목 표시줄과 테두리 색을 바꾼다. Windows 10에서는 false를 반환한다.
  - `ApplyControlTheme(hwnd, dark)`: ListView, TreeView, 스크롤바를 `DarkMode_Explorer` 또는 `Explorer`로 바꾼다.
- `ToColorRef(Color)`: DWM에 넘기는 0x00BBGGRR 형식.
- 모든 메서드는 예외를 던지지 않고 실패하면 false를 반환한다.

## 스크린숏 모드 테마
- `MemDoctor.exe --screenshot <폴더> --theme light|dark`로 실행하면 `Program.ScreenshotTheme`에 값이 들어간다(그 외에는 null).
- 스크린숏 모드는 설정 파일을 읽지 않으므로, 프론트엔드는 이 값이 있으면 테마를 이것으로 강제한다.

---

# 3단계 백엔드 (2026-10-20)

새 파일: `src/AppAlerts.cs`, `src/AppHistory.cs`, `src/AppStartup.cs`, `tests/backend/Stage3Tests.cs`.
바꾼 파일:
- `HwStorageUsage.cs`: 정리 항목 2개 추가
- `Diagnosis.cs`: `MemoryHistory.Seed` 추가
- `AppSettings.cs`: 키 추가
- `Program.cs`: `--tray` 인수 추가
- 테스트는 65개다.

## 1. 트레이와 알림
- **`--tray` 인수:** `Program.StartInTray`가 true이면 창을 띄우지 않고 트레이 아이콘만 만든다. Windows 시작 시 자동 실행이 이 인수를 쓴다.
- **`AlertMonitor` 판정 규칙** (`Evaluate(snap, diagnosis, DateTime.Now)` → 새로 띄울 `AppAlert` 목록)
  - 기준: 커밋 ≥ `CommitPercent`(기본 90%), RAM ≥ `RamPercent`(기본 95%)
  - 진단의 위험(Critical) 항목과 증가 추세(`*.trend`) 항목도 알린다. 단, 진단의 `commit`, `ram`, `admin`, `devtools`, `top`은 제외한다.
  - 처음 알릴 때: 조건이 `Sustain`(15초) 동안 이어져야 한다.
  - 다시 알릴 때: 기준보다 5%p 내려가서 풀렸다가 다시 생겨야 하고, 마지막 알림 뒤 `Cooldown`(30분)이 지나야 한다. 진단 항목은 사라졌다가 다시 생기면 알린다.
  - `ApplySettings(settings)`로 기준을 반영하고, 기준이 바뀌면 `Reset()`을 부른다.
- **`AppAlert` 필드:** `Id`, `Level`, `Title`, `Message`, `Action`(FindingAction), `Time`. 풍선을 누르면 창을 띄우고 Action 화면으로 이동한다.
- **설정 키:**
  - `tray.closeToTray`, `tray.minimizeToTray` (기본 false)
  - `alerts.enabled` (true)
  - `alerts.commitPercent` (90), `alerts.ramPercent` (95) — 50~99 밖이면 기본값
  - `alerts.criticalFindings` (true)

## 2. 기록 저장 — `HistoryStore` (AppHistory.cs)
- **저장 위치:** `HistoryStore.DefaultFolder` = `%APPDATA%\MemDoctor\history`. 날짜별로 `mem-YYYYMMDD.csv` 파일 하나다.
- **`Append(MemorySample)`**
  - 1분이 지났을 때만 한 줄 쓴다. 시각이 거꾸로 가면 쓰지 않는다.
  - 가벼워서 UI 스레드에서 `memoryHistory.Push` 직후 `memoryHistory.Last`로 불러도 된다.
  - 실패해도 예외를 던지지 않고 이유를 `LastError`에 남긴다.
- **아래 메서드는 파일을 읽으므로 백그라운드에서 부른다.**
  - `Load(from, to, maxPoints)`: 시간순 목록. 깨진 줄은 건너뛴다. maxPoints를 넘으면 고르게 솎아 내고 처음과 끝은 유지한다.
  - `Prune(now)`: 보관 기간(`RetentionDays`, 설정 `history.retentionDays`, 기본 7일)이 지난 파일을 지운다.
  - `Export(from, to, 저장 경로, out error)`: GB/MB 단위 CSV(엑셀용 BOM 포함)로 저장하고 줄 수를 돌려준다. 실패하면 -1.
- **`MemoryHistory.Seed(store.Load(now - 2시간, now))`:** 앱을 켤 때 지난 기록을 앞에 채운다. 이렇게 하면 다시 켜도 추세 판정이 이어진다.
- **설정:** `history.enabled`가 false이면 Append를 부르지 않는다.

## 3. 시작 프로그램 관리 — `StartupManager` (AppStartup.cs)
- **`new StartupManager().List()`:** 읽기만 한다. 제조사 조회 때문에 백그라운드에서 부른다. 읽는 위치는 아래와 같다.
  - 레지스트리 Run: 현재 사용자 / 모든 사용자 / 모든 사용자 32비트
  - 시작프로그램 폴더: 현재 사용자 / 모든 사용자
- **`StartupItem` 필드:** `Id`, `Name`, `Command`, `ExePath`(아이콘용), `Source`, `Location`, `Enabled`, `DisabledAt`, `NeedsAdmin`, `Publisher`, `FileMissing`
- **`SetEnabled(id, enabled, out error)`**
  - 작업 관리자 "시작 앱"과 같은 방식이다. `Explorer\StartupApproved`에 켜짐/꺼짐만 기록하고 실행 항목 자체는 지우지 않는다. 그래서 언제든 되돌릴 수 있고, 작업 관리자에도 같은 상태로 보인다.
  - 모든 사용자 항목은 관리자 권한이 없으면 false와 이유를 돌려준다.
- 이 PC에서 읽은 결과: 26개, 꺼짐 0개, 파일 없음 1개.
- 작업 스케줄러의 로그온 작업과 서비스는 다루지 않는다.

## 4. 메모리 닥터 자동 시작 — `AppAutostart` (AppStartup.cs)
- 관리자 권한 exe라서 Run 레지스트리로 등록하면 로그온할 때마다 UAC 창이 뜬다. 그래서 작업 스케줄러에 작업 `MemDoctor`를 만든다(로그온 30초 뒤, 가장 높은 권한, `--tray`).
- `Query()`: 읽기만 한다(0.1~0.5초, 백그라운드에서 부를 것). 돌려주는 값:
  - `Registered`, `Enabled`
  - `PointsToThisExe`: false이면 exe를 옮긴 것이므로 다시 등록을 권한다.
  - `Command`, `Error`
- `Set(enabled, out error)`: 켜면 작업을 만들고(덮어씀), 끄면 작업을 지운다. 관리자 권한이 필요하다.
- 테스트에서는 실제 작업을 만들지 않았다. 인수 조립, XML 해석, 실제 조회만 확인했다.

## 5. 저장소 정리 항목 추가 (HwStorageUsage.cs)
- `app-cache` "앱 캐시":
  - Discord, Slack, VS Code, Teams(클래식), Notion의 Cache / Code Cache / GPUCache / DawnCache 폴더
  - VS Code CachedData, Spotify Data, Steam htmlcache
  - 실행 중인 앱은 건너뛴다. 로그인·설정·대화 기록 폴더는 대상에 넣지 않는다.
- `shader-cache` "그래픽 셰이더 캐시":
  - D3DSCache, NVIDIA DXCache/GLCache, AMD DxCache/DxcCache/VkCache/GLCache, Intel ShaderCache
  - 최근 7일 안에 쓴 파일은 건너뛴다. 이 PC 추정치는 8.01GB이다.
- `Estimate`·`Clean`의 사용법은 그대로다. 저장소 정리 화면에 행 2개가 자동으로 늘어난다.
- "실행 중이라 건너뜀" 안내에서 Edge 문구는 Edge가 실행 중일 때만 붙는다.

---

# 4단계 백엔드: 누수 추적·편의 기능 (2026-10-20)

새 파일: `src/AppTracking.cs`, `src/AppSnapshots.cs`, `src/AppReport.cs`, `src/AppPresets.cs`, `tests/backend/Stage4Tests.cs`.
바꾼 파일:
- `Data.cs`: 핸들·GDI·USER
- `Native.cs`: GetGuiResources
- `Diagnosis.cs`: 누수 카드
- `AppStartup.cs`: 작업 스케줄러
- `AppSettings.cs`: 키 추가
- 테스트는 74개다.

## 1. 핸들·GDI·USER 개수 (Data.cs)
- `ProcInfo.GdiObjects`, `UserObjects`: 열 수 없는 프로세스는 -1이다. `Collector.CollectGuiResources`(기본 true)로 끄고 켠다.
- `Row.Handles`, `GdiObjects`, `UserObjects`: 묶음 합계. `GuiPartial`은 일부 프로세스를 읽지 못했다는 뜻이다(합계가 실제보다 작을 수 있음).
- 이 PC에서 일반 권한으로 565개 중 409개를 읽었다. 나머지는 보호 프로세스다.

## 2. 증가 추적 (AppTracking.cs)
- MainForm에 `LeakTracker`를 하나 둔다. 일반 실행은 `new LeakTracker(LeakTracker.DefaultFolder, 보관 일수)`, 스크린숏 모드는 `new LeakTracker(null)`이다.
- `Add(snap, groups)`: RefreshAll이 성공할 때마다 UI 스레드에서 부른다. 1분마다 기록하고, 메모리에는 최근 6시간을 둔다.
  - 커널 풀: 상위 300개 태그
  - 프로그램 커밋과 핸들: 모든 묶음
  - 파일은 5분마다 남긴다(풀 태그 상위 100개, 프로그램 상위 60개). 위치는 `history\pool-*.csv`, `apps-*.csv`, `handles-*.csv`이다.
- 시작 시: 백그라운드에서 `ReadPast(now)`(지난 3시간)와 `Prune(now)`를 하고, UI 스레드에서 `Seed(past)`를 부른다.
- `Leaks()`: 최근 3시간 안에서 30분 이상 기록이 있고, 꾸준함(R²) 0.7 이상이며, 아래 기준을 넘는 항목만 돌려준다.
  - 풀 태그: 시간당 20MB 이상, 기간 내 50MB 이상 증가
  - 프로그램 커밋: 시간당 200MB 이상, 300MB 이상 증가
  - 핸들: 시간당 2000개 이상, 5000개 이상 증가
- 진단 연결: `DiagnosisInput.Leaks = leakTracker.Leaks()`로 넘기면 카드 `pooltag.trend` / `app.trend` / `handles.trend`(Warning)가 생긴다. `.trend`로 끝나므로 AlertMonitor 알림으로도 이어진다.
- 화면 표: `Top("pool"|"app"|"handles", n)`. 기준 미만이어도 늘고 있는 상위 n개를 돌려준다(10분 이상 기록).
  - `GrowthItem` 필드: `Kind`, `Key`, `Label`, `PerHour`, `Change`, `Current`, `Span`, `Samples`, `Fit`
- 그래프: `leakTracker.Pools.Series(tag)`, `Apps.Series(key)`, `Handles.Series(key)`
- 프로그램은 실행이 끊기면(종료) 기록도 끊긴다. 다시 시작하면 새로 쌓는다.

## 3. 스냅샷 저장·비교 (AppSnapshots.cs)
- `SavedSnapshot.From(snap, groups, zombies, 이름)`으로 만들고, `new SnapshotStore(SnapshotStore.DefaultFolder).Save(...)`로 저장한다(`%APPDATA%\MemDoctor\snapshots\snap-*.txt`).
- `List()`: 이름과 시각만, 최근 것이 먼저다.
- `SnapshotStore.Load(path, out error)`
- `Delete(path, out error)`: 스냅샷 폴더의 파일만 지운다.
- 파일 작업은 백그라운드에서 한다.
- `SnapshotDiff.Compare(a, b)`: 시각 순으로 정렬해서 비교한다. 결과 필드:
  - `Elapsed`, `Summary`(한 줄 요약)
  - `Totals`: RAM, 커밋, 출처 불명, 논페이지드, 페이지드, 좀비, 프로세스 수
  - `Apps`: Added / Removed / Changed. 커밋 변화가 큰 순이고, 1MB 미만이면서 핸들 100개 미만 변화는 뺀다.
  - `Pools`: 1MB 이상 변화, 상위 50개
- 관리자가 아니면 풀 태그가 비어 있을 수 있다.

## 4. 진단 보고서 (AppReport.cs)
- `DiagnosticReport.Build(new ReportInput { ... })`는 HTML 문자열을 돌려주고, `DiagnosticReport.Save(html, path, out error)`로 저장한다(UTF-8 BOM).
- 입력: Snap(필수), Groups, Diagnosis, Zombies, Pagefile, History(MemoryHistory.Samples 또는 HistoryStore.Load 결과), Leaks(LeakTracker), Drivers(`Zombies.ThirdPartyDrivers()`), Hardware(마지막 하드웨어 표본), PoolDescriptions, PoolCandidates, IsAdmin, MaskUser
- 섹션: 진단 요약, 시스템, 추세 그래프(SVG), 증가 추적, 상위 프로그램 20개, 커널 풀 상위 15개, 좀비 부모, 비 Microsoft 드라이버
- `MaskUser`(기본 true, 설정 `report.maskUser`)이면 사용자 폴더는 `%USERPROFILE%`, 사용자 이름은 `<사용자>`, PC 이름은 `<PC>`로 바꾼다.
- 드라이버 목록 조회가 수 초 걸리므로 Build 전체를 백그라운드에서 부른다.

## 5. 게임 전 정리 프리셋 (AppPresets.cs)
- 설정 키는 `presets.game`(실행 파일 이름을 `|`로 구분)이다. `KillPresets.Load(settings)`, `Save(settings, 목록)`으로 읽고 쓴다.
- `KillPresets.Suggestions`: 추천 목록과 주의 문구. `RunningSuggestions(groups)`: 지금 실행 중인 추천 항목.
  - Steam 같은 게임 런처는 일부러 넣지 않았다. 종료하면 게임도 꺼질 수 있다.
- `KillPresets.Resolve(groups, 프리셋)`는 `Plan`을 돌려준다.
  - `Targets`: 종료할 묶음
  - `NotRunning`, `Protected`
  - `Commit`: 종료하면 줄어들 것으로 예상되는 커밋
- 프론트엔드는 Targets의 Key를 체크해서 기존 `KillChecked` 확인 창 흐름으로 종료한다.

## 6. 작업 스케줄러 시작 항목 (AppStartup.cs)
- `StartupManager.List()`에 로그온·부팅 트리거가 있는 작업 스케줄러 작업이 포함된다. `\Microsoft\` 아래 Windows 작업은 제외한다.
  - Id는 `task|<경로>`, Source는 "작업 스케줄러 (로그온 시)" 또는 "(부팅 시)"이다.
  - 다른 계정 작업이나 "가장 높은 권한" 작업은 `NeedsAdmin = true`이다.
  - 이 PC에서는 4개를 읽었다(Codex 알림 봇, Edge 업데이트, 넷마블 런처, OneDrive).
- `SetEnabled("task|...")`는 `schtasks /Change /ENABLE|/DISABLE`로 켜고 끈다. 작업 자체는 지우지 않는다.
- schtasks 조회 때문에 List가 0.2~0.5초 정도 더 걸린다. 이미 백그라운드에서 부르고 있다.

# 크기 판정 추가 (2026-10-20)

증가 추적은 "지금 늘고 있는 것"만 잡는다. 예전에 쌓였다가 멈춘 누수(예: PCM1 935MB, nvcontainer 핸들 26만 개)는 놓치므로, 크기 자체로 판정하는 진단 항목 3개를 `Diagnosis.Evaluate`에 추가했다. 기준은 `Diagnosis`의 public 상수.

| Id | 대상 | 주의 | 위험 | 버튼 |
|---|---|---|---|---|
| `pooltag.large` | 풀 태그 하나의 `Total`(페이지드+논페이지드) | ≥ 768 MB (`LargePoolTag`) | ≥ 2 GB (`HugePoolTag`) | ShowKernelPool "드라이버 찾기" |
| `handles.large` | 프로세스 하나의 `HandleCount` (PID 0 제외) | ≥ 100,000 (`LargeHandles`) | ≥ 500,000 (`HugeHandles`) | ShowProcesses "프로그램 보기" |
| `gui.large` | 프로세스 하나의 GDI 또는 USER 개체 (한도 10,000) | ≥ 8,000 (`LargeGuiObjects`) | ≥ 9,500 (`HugeGuiObjects`) | ShowProcesses "프로그램 보기" |

- 가장 큰 것 하나가 카드가 되고, 나머지는 설명에 최대 3개까지 붙는다. 풀 태그 카드에는 미해제 할당 수와 `PoolCandidates`의 드라이버 후보가 들어간다.
- `pooltag.trend`로 이미 보고한 태그(`Leaks`의 pool Key)는 `pooltag.large`에서 뺀다.
- 핸들·GDI 카드 제목은 그 PID가 속한 묶음의 `Display`(없으면 실행 파일 이름), 설명에 PID가 들어간다.
- `.trend`가 아니므로 알림은 위험 수준일 때만 뜬다 (`AlertMonitor`의 기존 Critical 규칙).
- 테스트: Stage4Tests "크기 판정: 큰 풀 태그·핸들·GDI (증가 없이)".

# 테마 6종 (2026-10-21) — `ThemePalettes` (AppPalettes.cs)

UI 개선 시안(다크·라이트·미드나잇·그라파이트·노르딕·고대비)의 색을 그대로 옮긴 팔레트. 프론트엔드의 `Palette`는 이 값을 쓴다.

- 설정 `ui.theme`: `"system"`(기본) 또는 `ThemePalettes.Ids` = dark, light, midnight, graphite, nord, contrast. 예전 값 light/dark는 그대로 유효. `ThemePalettes.Normalize(setting)`은 모르는 값을 "system"으로.
- `ThemePalettes.Resolve(setting, AppTheme.SystemPrefersDark(), AppTheme.HighContrast)` → 실제로 쓸 `ThemePalette`. "system"이면 dark/light, Windows 고대비가 켜져 있으면 설정과 상관없이 contrast.
- `ThemePalettes.Choices()` → 설정 화면·팔레트 메뉴용 (Id, 이름) 7개 (맨 앞 "시스템 설정 따르기").
- `ThemePalette` 색 이름과 시안 CSS 변수의 대응은 필드 주석에 있다. `IsDark`는 제목 표시줄·스크롤바(`AppTheme.ApplyTitleBar` / `ApplyControlTheme`)에 쓴다. `Standby`/`Free`/`Stripe`/`Hover`는 시안에 없어 다른 색에서 만든다. `ForLevel(0/1/2)` = Ok/Warn/Bad.
- `ThemePalettes.Contrast(a, b)`: WCAG 대비. 테스트가 모든 테마에서 본문 ≥7, 보조 글자·주 버튼 글자·칩 ≥4.5, 큰 수치 ≥3을 확인한다.
- 스크린숏 모드: `--screenshot <dir> --theme <id>`. `Program.ScreenshotPalette` = Id(모르는 값이면 null). 기존 `Program.ScreenshotTheme`(light/dark)는 그대로 둔다.
- 테스트: Stage4Tests "테마 6종: 색·대비·설정값".

## 앱 실행 중 최댓값 (2026-10-22)

`src/AppPeaks.cs`의 `SessionPeaks`는 앱을 켠 뒤(또는 `Reset()` 뒤) 본 값 중 가장 큰 값을 항목별로 기억한다. 저장하지 않으므로 앱을 끄면 사라진다.

- 넣기: `Observe(Snapshot)`는 메모리 스냅샷을 받을 때마다, `Observe(HardwareSnapshot)`는 하드웨어 표본을 받을 때마다 부른다. 하드웨어 수집은 화면이 가려져 있어도 돌기 때문에, 다른 화면을 보던 동안의 최댓값도 잡힌다.
- 읽기: `Get(key)`는 `PeakValue?`(Value, Time)를 돌려주고, 아직 값이 없으면 null이다. `Since`는 기록을 시작한 시각이다.
- 키는 `PeakKeys`에 있다.

| 키 | 의미 | 단위 |
|---|---|---|
| RamUsed | RAM 사용 | 바이트 |
| CommitTotal | 커밋 | 바이트 |
| CommitPercent | 커밋 한도 대비 | % |
| Nonpaged, Paged | 커널 풀 | 바이트 |
| UnknownCommit | 출처 불명 커밋 | 바이트 |
| CpuUsage | CPU 사용률 | % |
| CpuMhz | 평균 실효 클럭 | MHz |
| CpuMaxCoreMhz | 가장 빠른 코어 클럭 | MHz |
| CpuTemp | CPU 온도 | °C |
| CpuPower | CPU 전력 | W |
| CpuCore(i) | 논리 프로세서 i 사용률 | % |
| Gpu(luid, field) | field = usage %, temp °C, clock/memclock MHz, fan RPM, fanpct %, power W, powerpct %, dedicated/shared 바이트 | 필드별 |
| NetSend, NetReceive | 전체 네트워크 | 바이트/초 |
| Adapter(id, send) | 어댑터별 | 바이트/초 |
| Disk(number, field) | field = read/write 바이트/초, active %, temp °C | 필드별 |

- 걸러 내는 값
  - 첫 하드웨어 표본(IntervalSeconds == 0)의 사용률·속도는 직전 값이 없어 믿을 수 없으므로 건너뛴다. 온도·클럭·메모리는 첫 표본부터 받는다.
  - null, NaN, 무한대, 음수는 무시한다.
  - 같은 값이 다시 나오면 처음 찍은 시각을 유지한다.
  - PerfOk가 false인 메모리 스냅샷은 버린다.
- 테스트: Stage4Tests "최댓값: 메모리·CPU·GPU·네트워크·디스크".
