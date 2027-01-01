# 하드웨어 모니터 백엔드 (2026-10-17)

담당: Claude (백엔드). 화면은 Codex가 이 문서와 `src/HwModels.cs`를 기준으로 만든다.

## 파일
| 파일 | 내용 |
|---|---|
| `src/HwModels.cs` | **프론트엔드와 공유하는 데이터 모델.** 필드마다 단위와 의미를 주석으로 적어 두었다 |
| `src/HwMonitor.cs` | `HardwareMonitor`(진입점), 성능 카운터 읽기, CPU·저장소·시스템 요약, `--hwtest` |
| `src/HwGpu.cs` | GPU: D3DKMT(온도·팬·클럭), 성능 카운터(사용률·메모리·프로세스), NVML(NVIDIA 보강) |
| `src/HwNetwork.cs` | 네트워크: 어댑터 속도, TCP 연결 수, ETW 프로세스별 송수신량 |

## 사용법
```csharp
var monitor = new HardwareMonitor();      // 폼 수명 동안 하나만 만든다 (생성자에서 ETW 세션을 연다)
HardwareSnapshot s = monitor.Sample();    // 백그라운드 스레드에서 1~3초 간격으로 호출
monitor.Dispose();                        // 폼을 닫을 때 반드시 호출 (ETW 세션 정리)
```
- `Sample()`은 스레드 안전하다. 동시에 불러도 내부에서 차례로 실행되지만, 같은 결과를 두 번 계산하게 되므로 실행 중이면 건너뛰는 편이 좋다.
- **UI 스레드에서 부르지 말 것.** 실측 기준으로 첫 호출은 약 0.8초(처음 실행 직후에는 최대 5초), 이후에는 20~50ms 걸린다.
- 사용률과 속도는 직전 `Sample()`과의 차이로 계산한다. 첫 결과(`IntervalSeconds == 0`)에서는 속도가 0이고 일부 사용률이 null이다.
- `Dispose()` 뒤에 `Sample()`을 부르면 `ObjectDisposedException`이 난다. `Dispose()`는 여러 번 불러도 안전하다.
- 섹션(시스템, CPU, GPU, 네트워크, 저장소) 하나가 실패해도 나머지는 채워진다. 실패 내용은 `s.Errors`에 들어간다.

## 값이 없을 때의 규칙
- 얻지 못한 숫자는 `null`(`double?`, `long?`)이다. **0과 null은 다른 의미이므로** 화면에서 null은 "-"나 "확인 불가"로 표시할 것.
- 값이 없는 이유는 `CpuInfo.TemperatureNote`, `GpuInfo.Note`, `NetworkInfo.PerProcessNote`, `StorageInfo.Note`에 한국어 문장으로 들어 있다. 툴팁이나 안내 문구로 그대로 보여 주면 된다.
- 단위: `*Bps`(SendBps, ReadBps 등)는 **바이트/초**다. 예외로 `NetAdapterInfo.LinkSpeedBps`만 **비트/초**다. 클럭은 MHz, 온도는 °C, 전력은 W다.

## 이 PC(비관리자)에서 실측한 값
| 항목 | 결과 |
|---|---|
| CPU | Ryzen 7 7800X3D, 사용률 19~29%, 실효 클럭 4.4~4.8GHz, 논리 프로세서 16개별 값 |
| CPU 온도 | **없음.** ACPI 온도 영역이 없고 LibreHardwareMonitor도 실행 중이 아님 → `TemperatureNote`로 이유를 표시 |
| GPU | RTX 4070 Ti SUPER: 온도 46°C(경고 84°C), 코어 705/3150MHz, 메모리 5001MHz, 팬 0rpm·0%(정지 모드), 전력 38.1/285W, VRAM 4.79/15.68GB, 엔진별 사용률, 프로세스별 사용률 |
| GPU (AMD 내장) | 장치 관리자에서 사용 안 함 상태라 목록에 없음 (정상) |
| 네트워크 | 어댑터별 송수신 속도. 프로세스별 송수신량은 **관리자 권한 필요** → 비관리자일 때는 연결 수만 표시 |
| 저장소 | NVMe 3개 (모델, 상태, 크기, 드라이브 문자, 읽기·쓰기 속도, 활성 %), C/D/E 사용량. 온도·수명은 관리자 권한 필요 |

## 출처와 한계
- **CPU 온도:** 커널 드라이버 없이는 실제 코어 온도를 읽을 수 없다. 다음 순서로 시도한다.
  1. LibreHardwareMonitor / OpenHardwareMonitor가 실행 중이면 그 WMI 센서
  2. ACPI 온도 영역(메인보드 값, 부정확할 수 있음)
  3. 둘 다 없으면 null과 이유

  WinRing0 같은 드라이버는 Defender가 취약 드라이버로 차단하는 경우가 있어 넣지 않았다.
- **GPU:** D3DKMT는 작업 관리자가 쓰는 출처라 제조사와 관계없이 동작한다(WDDM 2.4 이상). 전력(W), 팬 %, 전력 한도는 NVIDIA(NVML)만 제공한다.
- **네트워크 합계:** 연결된 어댑터를 모두 더한 값이다. 가상 스위치나 VPN 어댑터가 있으면 같은 트래픽이 중복으로 더해질 수 있다.
- **프로세스별 네트워크:** ETW(Microsoft-Windows-Kernel-Network)의 TCP/UDP 송수신 이벤트를 PID별로 누적한다. 관리자 권한이 필요하다. **이 경로는 관리자 권한이 없어 실제 이벤트 수신은 검증하지 못했다** (이벤트 해석 함수만 테스트로 검증).
- **창을 여러 개 띄울 때:** ETW 세션 이름은 시스템 전체에서 하나라서, 먼저 시작한 창만 프로세스별 송수신량을 수집한다. 나중 창은 첫 창의 세션을 멈추지 않고 연결 수만 표시하며 `PerProcessNote`에 이유를 적는다 (`EtwNetworkTrace.BusyError`). 일반 권한 창은 관리자 창이 만든 세션을 멈출 수 없으므로 "권한 부족"으로 기록한다.
- **디스크 온도·수명:** `MSFT_StorageReliabilityCounter`를 쓰며 관리자 권한이 필요하다. 관리자 환경에서는 검증하지 못했다.
- **네트워크 드라이브:** 응답이 느릴 수 있어 60초마다만 갱신한다.

## 검증
- `tests\backend\run-tests.ps1 -FullCompile`: 39개 통과 (기존 메모리 백엔드 24개 + 하드웨어 15개)
- 하드웨어 테스트 항목: 인스턴스 이름 해석, 온도 센서 선택, GPU 엔진·프로세스 집계(합산·100% 제한·메모리 연결), TCP 표 파서 경계, ETW 이벤트 해석, ETW 시작 실패 시 이유 기록과 재시작, 두 번째 창의 세션 탈취 방지, 실제 2회 측정, 4스레드 동시 `Sample()`, Dispose 후 거부, `--hwtest` 쓰기 실패
- 개발용 진단: `MemDoctor.exe --hwtest <출력 파일> [측정 초]`. 결과를 텍스트로 남기며 종료 코드는 0 = 섹션 오류 없음, 1 = 오류 있음, 3 = 파일 쓰기 실패.
