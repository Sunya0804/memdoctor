# 백엔드 변경 사항 (2026-10-16)

담당: Claude (백엔드). 프론트엔드(`src/MainForm.cs`, `src/Controls.cs`)는 Codex 담당이라 수정하지 않았다.
`build.ps1`, `app.manifest`, `tools/`, `build/`, `dist/`도 건드리지 않았다.

## 1. 수정한 문제와 변경 파일

| 파일 | 문제 | 변경 |
|---|---|---|
| `src/Program.cs` | `SelfTest.Run()`이 예외가 나도 0을 반환 | 종료 코드를 0/1/2/3으로 구분. 필수 수집(성능 정보, 프로세스 목록)과 선택 기능(메모리 목록, 파일 캐시, 커널 풀, 페이지 파일, 드라이버, 좀비, 임시 파일)을 분리. 선택 기능은 구간별 try/catch로 경고만 남기고 계속 진행. 결과 파일 첫머리에 `RESULT`, `REQUIRED_FAIL`, `OPTIONAL_WARN`, `STATUS` 줄 추가 |
| `src/Native.cs` | `Query()` 버퍼 크기 상한이 없음(`ret + 65536` 오버플로 가능), 테스트 불가 | 최대 버퍼 256MB, long 계산, 최대 크기에 도달하면 중단. 가짜 조회 함수를 받는 `internal` 오버로드 추가. 상태 상수와 `Hex()`, `IsAccessDenied()` 추가 |
| `src/Data.cs` | 프로세스 목록 파서가 `next`나 이름 포인터를 검증하지 않음, 풀/메모리 목록 길이 미검증 | `ParseProcesses`, `ParsePools`, `ParseMemoryLists`를 `internal static`으로 분리하고 경계 검사. 깨진 데이터에서는 버퍼 밖을 읽지 않고 멈추며 `ProcsTruncated` 또는 `PoolsTruncated`로 표시 |
| `src/Data.cs` | 조회 실패와 0값을 구분할 수 없음 | `Snapshot`에 상태 필드 추가 (아래 2장) |
| `src/Data.cs` | `Collector.meta`와 `AppInfo` 캐시가 일반 `Dictionary`라 동시 호출 시 손상 가능 (`ThirdPartyDrivers`가 백그라운드에서 `AppInfo.Company`를 부름) | `ConcurrentDictionary`로 교체. 전역 잠금은 쓰지 않음 |
| `src/Data.cs` | `Cleaner.Kill`이 `GetProcessTimes` 실패나 `createTime == 0`이면 확인 없이 종료함 | `VerifyIdentity()`로 판정을 분리하고, 생성 시각을 확인할 수 없으면 종료하지 않음 |
| `src/Data.cs` | `OpenProcess` 뒤 예외 시 핸들 누수 가능, WMI 객체 미해제 | `try/finally`로 `CloseHandle`. `ManagementObjectCollection`과 `ManagementObject`를 `using`으로 해제 |
| `src/Data.cs` | `EnumDeviceDrivers`가 4096개를 넘으면 잘림 | 필요한 크기로 한 번 더 조회 |
| `src/Zombies.cs` | 검사 범위와 완전성 정보가 없음 | `ZombieReport`에 메타데이터 추가 (아래 2장) |
| `src/Zombies.cs` | 종료 코드가 우연히 259(STILL_ACTIVE)이면 좀비를 놓침 | `WaitForSingleObject(h, 0)`로 종료 여부를 판정. `SYNCHRONIZE` 권한이 없으면 종료 코드로 대체 |
| `src/Zombies.cs` | 부모 PID가 재사용되면 엉뚱한 프로세스를 부모로 표시 | 부모의 생성 시각이 가장 이른 자식(좀비)보다 늦으면 `PidReused = true`로 두고, `Image`는 `"?"`, `Running`은 `false` 유지 |
| `src/Zombies.cs` | `ImagePath`가 `UNICODE_STRING` 포인터를 검증하지 않음 | `ReadUnicodeStringInBuffer()`로 포인터가 버퍼 안을 가리킬 때만 읽음 |
| `src/Zombies.cs` | `LeakTest`가 PID 재사용 시 다른 프로세스를 셀 수 있음 | 실행 직후 생성 시각을 기록하고, 다시 열었을 때 시각이 다르면 집계에서 제외 |
| `src/Zombies.cs` | 부모 조회와 `LeakTest`에서 예외 시 핸들 누수 가능 | `try/finally` |

새 파일: `tests/backend/BackendTests.cs`, `tests/backend/MainFormStub.cs`, `tests/backend/run-tests.ps1`, `docs/backend-changes.md`.

기존 클래스, 메서드, 필드의 이름·타입·접근성·시그니처는 바꾸지 않았다. 바뀐 부분은 이렇다.
- `Collector.meta`: 내부 `private` 필드. 타입만 `ConcurrentDictionary`로 바뀌었다.
- `ReadPools`: 내부 `private` 메서드. `out` 매개변수가 하나 늘었다.
- `Cleaner.Kill`: 시그니처는 같다. 동작이 더 보수적으로 바뀌었다. 생성 시각을 확인할 수 없으면 `false`를 반환한다.

## 2. 추가한 상태 정보

### `Snapshot` (Data.cs)
| 이름 | 타입 | 의미 | 기본값 |
|---|---|---|---|
| `PerfOk` | bool | `GetPerformanceInfo` 성공 여부. false면 PhysTotal, Commit 등이 0 | false |
| `PerfError` | int | 위 실패 시 Win32 오류 코드 | 0 |
| `ProcsOk` | bool | 프로세스 목록 조회 성공 여부 | false |
| `ProcStatus` | int | 프로세스 목록 조회 NTSTATUS | 0 |
| `ProcsTruncated` | bool | 프로세스 목록 데이터가 깨져 일부만 읽음 | false |
| `PoolsTruncated` | bool | 풀 태그 항목 수가 버퍼보다 많다고 보고되어 일부만 읽음 | false |
| `FileCacheOk` | bool | 파일 캐시 조회 성공 여부. false면 `FileCacheWS = -1` | false |
| `FileCacheStatus` | int | 파일 캐시 조회 NTSTATUS | 0 |
| `PathFailures` | int | 실행 파일 경로를 확인하지 못한 프로세스 수 (PID 0, 4 제외) | 0 |

기존 `HasLists/ListStatus`, `Pools(null)/PoolStatus`는 그대로 쓴다. 조회는 성공했지만 데이터가 예상보다 짧은 경우에는 상태가 `Native.StatusMalformedData`(0xE0000001)로 설정된다.

### `ZombieReport` (Zombies.cs)
| 이름 | 타입 | 의미 | 기본값 |
|---|---|---|---|
| `ScanPidStart` | int | 검사한 첫 PID | 8 |
| `ScanPidEnd` | int | 검사한 마지막 PID (포함). max(2,000,000, 스냅샷 최대 PID + 500,000) | 0 (Scan 후 설정) |
| `PidsProbed` | int | `OpenProcess`를 시도한 PID 수 | 0 |
| `AccessDenied` | int | 존재하지만 권한 부족으로 열지 못한 PID 수. 이 PID들은 좀비인지 판정하지 못함 | 0 |
| `HighestZombiePid` | int | 발견한 좀비 중 가장 큰 PID (없으면 0) | 0 |
| `HadSnapshot` | bool | 스냅샷으로 검사 범위를 정했는지 | false |
| `Complete` | bool | `IncompleteReasons`가 비어 있으면 true | false |
| `IncompleteReasons` | List&lt;string&gt; | 결과가 불완전한 이유 (한국어 문장). 스냅샷 없음, 권한 부족 PID, 범위 끝 100,000 이내의 좀비 | 빈 목록 |

### `ZombieParent` (Zombies.cs)
| 이름 | 타입 | 의미 | 기본값 |
|---|---|---|---|
| `PidReused` | bool | 그 PID에 지금 있는 프로세스가 좀비보다 늦게 생성됨. `Image="?"`, `Running=false`이며 실제 부모가 아님 | false |

### 기타 (테스트와 진단용)
- `Native.StatusRetriesExhausted`(-1), `Native.StatusMalformedData`, `Native.Hex(int)`, `Native.IsAccessDenied(int)`
- `SelfTest.ExitOk/ExitRequiredFailed/ExitUnexpected/ExitWriteFailed` = 0/1/2/3

## 3. 프론트엔드 후속 적용 사항 (Codex 담당, 백엔드에서는 수정하지 않음)

1. **실패를 0으로 표시하지 않기**: `UpdateOverview`가 `Math.Max(0, s.FileCacheWS)`를 쓰기 때문에, 파일 캐시 조회 실패도 "0 GB"로 보인다. `FileCacheOk`가 false면 "확인 불가"로 표시하고 출처 불명 계산에서 빼는 것이 좋다. `PerfOk`나 `ProcsOk`가 false면 카드와 차트를 갱신하지 말고 상태 표시줄에 오류를 띄우는 것을 권장한다.
2. **좀비 결과의 한계 표시**: `Complete == false`이면 좀비 수 옆에 "일부 PID 미확인" 같은 단서를 달고, `IncompleteReasons`를 툴팁 등으로 보여 줄 것. 관리자 권한이 없으면 보호 프로세스 때문에 `AccessDenied > 0`이 되어 거의 항상 불완전으로 나온다(실측 176개).
3. **부모 PID 재사용 표시**: 현재 좀비 탭은 `!Running && Pid > 0`이면 "종료됨"으로 표시한다. `PidReused`가 true면 "PID 재사용됨(원래 부모 종료)"처럼 따로 표시할 것.
4. **종료 실패 메시지**: `Cleaner.Kill`이 반환하는 새 오류 문구("생성 시각 조회 실패 …", "생성 시각 정보가 없어 …")가 기존 "일부 종료 실패" 대화상자에 그대로 나온다. 별도 처리는 필요 없다.
5. **Collector 동시 호출**: 같은 `Collector` 인스턴스의 `Take()`를 여러 스레드에서 동시에 불러도 이제 컬렉션이 손상되지 않는다(테스트로 확인). 다만 각 호출이 네이티브 조회를 따로 수행하므로 부하를 줄이려면 중복 호출은 계속 피하는 것이 좋다.
6. **좀비 검사 비용**: 실측 결과 좀비 12개일 때 PID 50만 개를 훑는 데 0.11초 걸렸다. 비용은 대부분 좀비 1개당 추가 조회(이미지 경로, 시각, 부모) 3~4회에서 나오므로 좀비 수에 비례해 늘어난다. `Seconds`를 기준으로 주기를 정하는 프론트엔드 방식이 적절하다.

## 4. 실행한 검증과 결과

실행: `powershell -NoProfile -ExecutionPolicy Bypass -File tests\backend\run-tests.ps1 -FullCompile`
- 백엔드 4개 파일과 테스트 파일을 `%TEMP%\memdoctor-backend-tests\<시각>\`에 컴파일한다. `MainForm`은 대체 클래스로 바꿔 프론트엔드 상태와 무관하게 검증한다.
- `-FullCompile`: `src` 전체(그 시점의 Codex 작업 포함)를 같은 임시 폴더에 컴파일한다. **성공.**
- 결과: **24개 통과, 0개 실패** (관리자 권한 없이 실행)

| 분류 | 검증 내용 |
|---|---|
| Native.Query | 재시도 8회 한도, 거대한 반환 길이를 최대 버퍼로 제한, 성공 시 길이를 버퍼 크기로 제한, 재시도할 수 없는 오류는 즉시 실패 + 권한 부족으로 분류 |
| 프로세스 파서 | 정상 2개, 다음 항목이 버퍼 밖, 버퍼가 항목보다 짧음 / 0바이트, 이름 포인터가 버퍼 밖·엉뚱한 주소·홀수 길이, next 값이 음수·8·1 (무한 반복 없이 멈추고 잘림으로 표시) |
| 풀 / 메모리 목록 | 정상 파싱과 0바이트 태그 제외, 항목 수 과대 보고 시 버퍼에 있는 만큼만 읽음, 음수 항목 수·8바이트 미만이면 null, 메모리 목록 103바이트 거부 |
| UNICODE_STRING | 정상, 버퍼 밖, 헤더와 겹침, 널 포인터, 짧은 버퍼 |
| PID 재사용 | `VerifyIdentity` 4가지 경우(일치·불일치·조회 실패·기대값 없음), `ParentPidReused` 4가지 경우, 좀비 완전성 판정 4가지 경우와 `ScanEnd` 범위 |
| SelfTest | 가짜 스냅샷으로 필수 실패 시 코드 1, 선택 기능만 실패하면 코드 0과 "권한 부족" 경고, 예기치 못한 예외 시 코드 2, 쓸 수 없는 경로면 코드 3, 실제 실행은 코드 0 |
| 동시성 | `AppInfo.Describe/Company` 16스레드×400회 값 일치, 같은 `Collector`로 `Take()` 8작업×4회 동시 실행 |
| 실제 환경 | 스냅샷 상태 필드(실패 항목에는 상태 코드가 남는지), 좀비 검사 메타데이터(`PidsProbed`가 범위와 일치, `Complete`와 `IncompleteReasons` 일관성) |

추가 확인: `-FullCompile`로 만든 exe에 `--selftest`를 실행하면 종료 코드 0이고, 결과 파일 첫 줄은 `RESULT OK exit=0 admin=False`이다.

테스트에서 하지 않은 것: 실제 프로세스 강제 종료, 임시 파일 삭제, 페이지 파일 변경, 메모리 목록 비우기, 드라이버 조작. `Cleaner.Kill`은 판정 함수 `VerifyIdentity`만 검증했다.

## 5. 미해결 한계

- **PID 범위 밖 좀비**: 스냅샷 최대 PID + 500,000을 넘는 PID의 좀비는 여전히 놓칠 수 있다. 범위 끝 100,000 이내에서 좀비가 발견될 때만 불완전으로 표시한다(휴리스틱).
- **검사 도중 종료된 프로세스**: 검사 중에 막 종료된 프로세스는 우리 핸들이 잡고 있는 동안 좀비로 한 번 집계될 수 있다(일시적 오차).
- **부모 재사용 판정의 한계**: 부모 PID 재사용은 부모의 생성 시각을 조회할 수 있을 때만 판정한다. 조회에 실패하면 이전처럼 현재 그 PID의 프로세스를 표시한다.
- **LeakTest 분모**: PID 재사용으로 제외한 항목이 있어도 반환값 `[leaked, count]`의 count는 실행한 개수 그대로다(기존 반환 형식 유지).
- **error 87 처리**: `Cleaner.Kill`에서 `OpenProcess`가 오류 87(이미 종료)을 내면 기존처럼 성공으로 센다.
- **관리자 환경 미검증**: 실제 환경 테스트는 관리자 권한 없이만 실행했다. 관리자 + SeDebugPrivilege 환경(AccessDenied가 거의 0이어야 함)에서는 확인하지 못했다.
- **x64 전용**: 구조체 오프셋은 x64 기준이다(빌드가 `/platform:x64`).
- **캐시 중복 조회**: `ConcurrentDictionary.GetOrAdd`는 같은 키를 동시에 처음 조회하면 버전 정보를 두 번 읽을 수 있다. 결과는 같아서 문제는 없다.
- **find-leak.ps1 (범위 밖)**: `tools/find-leak.ps1`이 `sc stop` 결과를 영어 키워드(`STATE|FAILED`)로만 걸러서 한국어 Windows에서는 드라이버가 실제로 멈췄는지 확인되지 않는다. 이번 작업에서 `tools/`가 동결되어 고치지 않았다.
