# 저장소 분석·정리 백엔드 (2026-10-19)

담당: Claude (백엔드). 화면은 Codex가 이 문서와 `src/HwStorageUsage.cs` 상단의 모델을 기준으로 하드웨어 "저장소" 탭 안에 만든다.

## 파일
| 파일 | 내용 |
|---|---|
| `src/HwStorageUsage.cs` | 모델(`DiskUsage*`, `Cleanup*`, `Delete*`), `DiskUsageScanner`(폴더 용량 스캔), `StorageCleaner`(안전한 정리, 선택 삭제, 보호 위치), `--diskscan` |
| `tests/backend/StorageTests.cs` | 저장소 테스트 8개 |

## 1. 폴더 용량 스캔
```csharp
var cts = new CancellationTokenSource();
DiskUsageResult r = await Task.Run(() => DiskUsageScanner.Scan(@"C:\", cts.Token, p => /* UI 스레드로 넘겨 표시 */));
```
- **반드시 백그라운드에서.** 이 PC의 C 드라이브(파일 144만 개, 폴더 31만 개)는 일반 권한으로 **43초** 걸렸다.
- 진행률 콜백은 스캔 스레드에서 약 0.2초마다 불린다. 마지막에 `CurrentPath == ""`로 한 번 더 불린다.
- 취소하면 예외 없이 그때까지의 결과를 돌려준다 (`Cancelled = true`, 열어 보지 못한 폴더는 `NotScanned = true`).
- 경로가 상대 경로이거나 없으면 `ArgumentException` / `DirectoryNotFoundException`.
- 결과 트리는 폴더만 담는다. 폴더 바로 아래 파일 목록은 `DiskUsageScanner.ListFiles(path, out error)`로 그때 읽는다 (빠름).

### 크기 두 가지
- `Size`: 파일 크기 합 (탐색기의 "크기").
- `Allocated`: 실제 디스크 사용량 (탐색기의 "디스크 할당 크기"). 압축·희소 파일은 실제 값, PC에 내려받지 않은 클라우드 파일은 0.
- **화면의 기본 값과 정렬은 `Allocated`로 할 것.** 백엔드 정렬(`Children`, `LargestFiles`, `Categories`, `Extensions`)도 `Allocated` 기준이다. 이 PC에는 파일 크기 512GB인 가상 디스크(Google Play Games `userdata.img`)가 있다. 그래서 C 드라이브의 크기 합은 1328GB인데, 실제 사용량은 801GB다.

### 정확도
- 정션·심볼릭 링크 폴더(`IsLink`)는 따라가지 않는다. 크기는 0이고 삭제할 수 없다.
- 읽지 못한 폴더(`ReadFailed`, 대부분 권한 부족)는 크기에 들어가지 않는다. 상위 폴더의 `Inaccessible`에 합산된다. 일반 권한으로 C 드라이브를 스캔하면 486개가 나온다 (대부분 `C:\Windows` 아래).
- 하드 링크는 중복으로 센다 (`C:\Windows\WinSxS`).
- 이런 내용은 `DiskUsageResult.Note`에 문장으로 들어 있으니 결과 아래에 그대로 보여 주면 된다.

## 2. 안전한 정리
```csharp
List<CleanupTarget> targets = StorageCleaner.Estimate();            // 읽기만 한다. 이 PC에서 약 2.5초
List<CleanupResult> done = StorageCleaner.Clean(new[] { "temp", "recycle-bin" });
```
| Id | 대상 | 조건 |
|---|---|---|
| `temp` | 사용자 임시 폴더 | 24시간 넘은 파일만 |
| `windows-temp` | `C:\Windows\Temp` | 관리자. 24시간 넘은 파일만 |
| `windows-update` | `SoftwareDistribution\Download` | 관리자. 24시간 넘은 파일만 |
| `error-reports` | CrashDumps, WER 보고서, Minidump, MEMORY.DMP | 시스템 위치는 관리자. 24시간 넘은 파일만 |
| `browser-cache` | Chrome·Edge·Whale·Brave·Vivaldi의 Cache, Code Cache, GPUCache, Firefox의 cache2 | 실행 중인 브라우저는 건너뜀 |
| `recycle-bin` | 모든 드라이브의 휴지통 | 되돌릴 수 없음 |

- `Available == false`면 체크 상자를 끄고 `Note`를 보여 줄 것. 예: "관리자 권한으로 실행해야 정리할 수 있습니다", "Chrome, Edge 실행 중이라 건너뜀".
- `Clean`은 정리 직전에 조건(브라우저 실행 여부, 파일 나이, 권한)을 다시 확인한다.
- `CleanupResult.Message`는 기존 정리 기록과 같은 `[완료]/[일부]/[실패]/[취소]` 한 줄이다.
- 모든 정리는 링크 폴더를 따라 들어가지 않는다.
- 기존 메모리 탭의 "임시 파일 정리"(`Cleaner.CleanTemp`)는 그대로 두었다.

## 3. 사용자가 고른 항목 삭제
```csharp
var reqs = checkedItems.Select(x => new DeleteRequest { Path = x.FullPath, IsDirectory = x is folder, ExpectedSize = x.Allocated or Size, ExpectedLastWrite = file ? x.LastWrite : null }).ToList();
List<DeleteResult> res = await Task.Run(() => StorageCleaner.DeleteItems(reqs, toRecycleBin: true, cts.Token, (done, total) => ...));
```
- **기본은 휴지통으로 보내기**(`toRecycleBin = true`)다. 휴지통에 들어가지 않는 큰 항목은 Windows가 영구 삭제 여부를 직접 묻는다. 영구 삭제는 사용자가 따로 고른 경우에만 쓸 것.
- 보호 위치(`ProtectedReason != null`)는 넘겨도 지우지 않는다. 결과에 "보호된 위치: ..."로 남는다. 화면에서도 미리 체크를 막을 것.
- 파일은 스캔 때와 크기나 수정 시각이 다르면 건너뛴다. 폴더 안 파일 하나만 바뀌어도 폴더 수정 시각이 바뀌므로, 폴더는 확인하지 않는다.
- 상위 폴더와 그 안 항목을 함께 고르면 상위 폴더만 지운다. 하위 항목은 `Ok = true`, `Note = "선택한 상위 폴더와 함께 삭제됨"`이 된다.
- 결과는 요청과 같은 순서다. `Bytes`는 확보한 크기다 (폴더는 `ExpectedSize` 값).
- 삭제 후에는 다시 스캔하거나 트리에서 해당 항목을 빼고 상위 합계를 줄여서 표시할 것.

### 보호 위치 (`StorageCleaner.ProtectedReason`)
- **아래 전체를 지울 수 없음:**
  - 드라이브 최상위
  - `C:\$...`, System Volume Information, Recovery, Boot, EFI
  - pagefile.sys, hiberfil.sys 같은 루트 시스템 파일
  - Windows 폴더, Program Files 두 곳, ProgramData
  - 기본 사용자 프로필(Default)
  - 링크 폴더
- **폴더 자체만 지울 수 없음** (안의 파일과 하위 폴더는 지울 수 있다):
  - Users
  - 각 사용자 프로필
  - 프로필 아래 기본 폴더(바탕 화면, 문서, 다운로드 등)
  - AppData와 그 아래 Local, Roaming, LocalLow
  - OneDrive 폴더
  - 메모리 닥터 실행 파일과 그 폴더
- 상대 경로, "C:abc" 같은 드라이브 상대 경로, 와일드카드는 거부한다.

## 검증
- `tests\backend\run-tests.ps1 -FullCompile`: 47개 통과 (기존 39개 + 저장소 8개).
- 저장소 테스트는 결과 폴더 안에 만든 임시 파일로만 검증한다:
  - 합계, 정렬, 링크 제외
  - 권한 거부 폴더 (ACL로 만듦)
  - 취소, 상위 500개 정확성, 보호 위치 판정
  - 오래된 파일만 정리 (읽기 전용 파일 포함, 링크 너머 유지)
  - 영구 삭제의 각 경우
  - 실제 정리 대상 추정 (읽기만)
- **검증하지 못한 것:**
  - 휴지통으로 보내기와 휴지통 비우기: 사용자 휴지통에 영향을 주므로 테스트하지 않았다.
  - 관리자 권한에서의 정리.
- 개발용: `MemDoctor.exe --diskscan <출력 파일> <경로>`는 스캔 요약과 정리 대상 추정을 텍스트로 남긴다. 아무것도 지우지 않는다.
