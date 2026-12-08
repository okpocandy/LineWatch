# LineWatch

**로봇 5대의 공급·분류·적재를 연결하고, 고장 이후에도 상품과 작업 상태를 보존하며 운전을 재개하는 Unity 관제 시뮬레이터**

Unity에서 로봇 기구학, 상품 추적, 병렬 공정, 설비 진단 UI를 구현하고 ASP.NET Core 서버로 상태 조회와 외부 운전 명령을 연결했습니다. 로봇이 움직이는 과정과 관제 화면의 기록이 일치하도록 설계하는 데 집중했습니다.

| 구분 | 내용 |
|---|---|
| 프로젝트 유형 | Windows 데스크톱 · 가상 공장 운영/장애 대응 시뮬레이터 |
| 핵심 기술 | C# · Unity 6000.3.21f1 · URP 17.3.0 · UI Toolkit · ASP.NET Core (.NET 11) |
| 구현 규모 | SCARA 4대 + FANUC 1대 · 상품 3종 · 초기 재고 18개 · 연속 입고/출하 |
| 개발 방식 | 사용자 요구·운영 정책·화면 방향 결정 + Codex 설계/구현/검증 지원 |
| 현재 상태 | 주요 기능 구현 및 포트폴리오 문서 정리 · 참고 시연 영상 포함 |

## 참고 시연 영상

[![LineWatch 실제 실행 영상 — 클릭해서 MP4 열기](Media/LineWatch_Demo_Poster.png)](Media/LineWatch_Demo.mp4)

**[▶ 실제 실행 영상 보기 / MP4 다운로드](Media/LineWatch_Demo.mp4)** · 1분 53초 · 약 13.8MB

2026-12-07 Unity Editor의 실제 Game View 녹화입니다. **1280×720 · H.264 · 24fps · 무음 · 실시간 속도**로 18개 공급·분류·적재·출하, 다음 묶음 보충과 A 분기 컨베이어의 자연 발생 고장 알림을 담았습니다. 촬영 중 버튼/입력 주입이나 고장 시점 조정은 하지 않았으며, 수리 조작·고장 해제·재개 시연은 이 영상에 포함하지 않았습니다. 저장소 뷰어에서 바로 재생되지 않으면 MP4를 내려받아 재생할 수 있습니다.

[핵심 구현](#핵심-구현) · [문제 해결 사례](#문제-해결-사례) · [시스템 구조](#시스템-구조)

## 프로젝트 목표

공정이 정상 동작할 때뿐 아니라 **상품을 잡은 상태에서 고장이 나거나 후단 공간이 부족할 때도 기록과 실물이 일치하는 시스템**을 목표로 했습니다.

이를 위해 로봇 제어와 상품의 소유권, 작업 단계, 물류 대기열을 함께 관리했습니다. 사용자는 설비 상태와 진단 그래프를 확인하고 원인에 맞는 조치를 수행한 뒤, 남은 작업을 이어서 실행할 수 있습니다.

## 핵심 구현

| 영역 | 구현 내용 | 주요 코드 |
|---|---|---|
| 로봇 제어 | SCARA 4축·FANUC 6축 FK/IK, 관절 제한·도달성·이동 경로 검사 | [SCARA IK](Assets/02.Scripts/LineWatch/ScaraInverseKinematics.cs) · [FANUC IK](Assets/02.Scripts/LineWatch/FanucInverseKinematics.cs) |
| 병렬 물류 | FIFO·레일 간격·적재 슬롯 예약과 역압으로 공급/분류/적재 작업 조정 | [공정 제어](Assets/02.Scripts/LineWatch/FactoryProcessController.cs) |
| 중단과 복구 | 상품 ID·보유·포즈·작업 단계를 보존하고 단독/복수 로봇 작업 재개 | [복구 검사](Assets/02.Scripts/LineWatch/FactoryProcessController.Recovery.cs) |
| 관제와 수리 | 설비 13개 상태, 전체 포함 14개 카메라, 진단 카드·게이지·30초 추이 | [관제 UI](Assets/02.Scripts/LineWatch/FactoryPreparationHud.cs) |
| 서버 연동 | 공장 상태 조회, 원격 Start/Pause/Resume/Stop, 명령 결과 기록 | [서버](Server/LineWatch.Server/Program.cs) |

### 하나의 공정으로 연결한 물류

```mermaid
flowchart LR
    R[외곽 입고 · 재고18개] --> S01[S01 공급 SCARA]
    S01 --> M[주 컨베이어 · 용량6]
    M --> F01[F01 분류 FANUC]
    F01 --> A[A 분기 · 용량4]
    F01 --> B[B 분기 · 용량4]
    F01 --> C[C 분기 · 용량4]
    A --> S02[S02 · 골판지 상자 · 팔레트]
    B --> S03[S03 · 플라스틱 박스 · 선반]
    C --> S04[S04 · 캔 · 트레이]
    S02 --> O[완료품 실제 출하]
    S03 --> O
    S04 --> O
    O --> R
```

공급→분류→품목별 적재가 겹쳐 진행되는 **단일 공정**이다. 기본 재고는 A/B/C 각6개이며, 한 묶음의 실제 출하 후 외곽 입고구에서 다음18개를 보충한다.

- **실물과 수량:** 입고품은 실제 매거진 도착 후 FIFO에 합류한다. 최종 SCARA의 실제 놓기에서 완료를 한 번 집계하고, 출하 끝점 도착 후 적재 슬롯을 반환한다.
- **역압:** FIFO·14cm 레일 간격·분기/적재 예약을 지키며 공간이 없으면 작업을 기다린다.
- **보존:** Pause/Stop/고장 때 상품 ID·보유·포즈·FIFO·슬롯·남은 작업 단계를 보존한다. Stop은 자동 물류 생성을 중단한다.
- **운전:** Start/Pause/Resume/Stop과 품목별 입고/출하를 제공한다. 수동 물류는 남은 자동 물류를 중단하고 현재 상품/작업을 보존한다.
- **이력:** 명시 손실·동일 ID 실물 재입고·시나리오 종료 API를 지원한다. 같은 실행 세션에서 누적 ID/이력을 보존하며 앱 재시작을 넘는 생산 이력 영구 저장은 구현하지 않았다.

### 관제와 장애 복구

전체+설비13개의 총14개 카메라 보기, 설비 상태·상품표·알람·운전 UI를 제공한다. 정상 운전 누적30~120초 사이에 가상 장애가 발생하며 미리 카운트다운을 표시하지 않는다.

| 대상 | 표시하는 모델값 | 조치 순서 |
|---|---|---|
| MAIN 광센서 | 렌즈 오염도·수신 신호·광축 | 진단 → 세척·광축 조정 → 신호80% 이상에서 복귀 시험 |
| S01/F01/S02/S03/S04 | 서보 온도·냉각 팬 | 진단 → 냉각 팬 가동 → 60°C 이하에서 복귀 시험 |
| BRANCH-A/B/C | 구동 차단·가이드·걸림 | 진단 → 구동 차단 → 가이드 개방 → 걸림 제거 → 가이드 닫기 → 복귀 시험 |

정상 상태에도 수치 카드·게이지·최근30초 추이를 표시한다. 값은 가상 진단 모델에서 읽고 별도 가짜 변동을 넣지 않는다. 복귀 시험 후 **조치 사유 입력 → 명시 해제/Paused → 별도 Resume**으로 운전한다. 읽기·창 열기·물체 반환만으로 고장을 해제하지 않는다.

![설비 진단 카드와 추이](Assets/Docs/Images/LineWatch_ConditionPanel.png)

*2026-12-04 Editor에서 세 종류의 수리 경로를 API로 확인한 뒤 읽은 MAIN 창. 위 영상과 다른 실행 상태이며, 현재 기본 UI의 카드·기준선·그래프를 보여준다.*

## 문제 해결 사례

### 1. IK 미수렴을 도달 불가와 구분하기

**문제:** FANUC의 도달 가능한 목표도 초기 관절값에 따라 반복 풀이가 실패했습니다. 한 초기값에서는 240회 후에도 위치 오차가 약 418mm 남았지만, 같은 목표가 홈 초기값에서는 5회 만에 수렴했습니다.

**해결:** 감쇠 최소제곱법, 관절 제한과 오차 감소 검사를 적용하고 여러 초기값이 하나의 반복/시간 예산을 공유하도록 했습니다. 실패 시 잔차와 이유를 남기고 실행 가능한 관절 해는 반환하지 않습니다.

**결과:** 해당 목표는 대체 초기값을 사용해 총 85회에 회복했습니다. 이후 고정한 목표·배치·도구 조합 1,200건이 통과했습니다. 이는 **2026-11-15 기구학 기준 집합의 결과**이며 실제 공장 운전 횟수나 모든 목표의 수렴 보장을 뜻하지 않습니다.

[구현 코드](Assets/02.Scripts/LineWatch/FanucInverseKinematics.cs) · [검증 코드](Tools/Verification/VerifyFanucIkConvergence.cs) · [당시 조건과 상세 결과](Assets/Docs/Development_History.md)

### 2. 상품을 잡은 채 고장 나도 남은 단계부터 이어가기

**문제:** 고장 해제 시 작업을 처음부터 시작하면 이미 잡은 상품을 다시 집거나, 보유 기록과 실물 위치가 어긋날 수 있습니다. 여러 로봇이 동시에 작업하는 경우 각각의 중단 지점도 다릅니다.

**해결:** 물리 보유 권한을 `GrippableItem.Owner` 하나로 두고 상품·보유·관절·작업 단계·FIFO·예약 슬롯을 대조합니다. 명시 해제는 `Faulted → Paused`만 수행하며, 집기/놓기는 별도 Resume 이후 기존 경로에서 처리합니다. 물체가 돌아왔다는 이유로 Owner를 강제 복원하지 않습니다.

**결과:** 2026-12-02 복수 작업 복구 검증에서 등록 4개가 각각 한 번씩 완료되고 잔류/미확정은 0개였습니다.

[복구 코드](Assets/02.Scripts/LineWatch/FactoryProcessController.Recovery.cs) · [보유 관리](Assets/02.Scripts/LineWatch/RobotGripper.cs)

### 3. 완료 집계와 슬롯 반환 시점을 분리하기

**문제:** 후단 로봇은 상품을 놓는 순간 완료 기록이 생깁니다. 이후 퇴피 중 복구에서 완료를 다시 처리하거나 슬롯을 미리 반환하면 중복 집계와 적재 위치 충돌이 발생할 수 있습니다.

**해결:** 최종 놓기, 로봇 퇴피, 실제 출하를 별도 시점으로 관리했습니다. 놓기에서 완료를 한 번 집계하고, 적재 슬롯은 상품이 출하 끝점에 도착할 때 반환합니다. 후단 퇴피에는 공급/분류 로봇의 레일 이송 인계 처리를 적용하지 않습니다.

**결과:** 2026-12-04 연속 물류 검증에서 등록 36개를 완료·출하 18개와 잔류 18개로 정산했고 미확정은 0개였습니다. 다음 묶음도 실제 매거진 도착 후 FIFO에 합류하는 것을 확인했습니다.

[상품 물류 코드](Assets/02.Scripts/LineWatch/CellProductTracker.Material.cs) · [공정 설계](Assets/Docs/Factory_Single_Process_Design.md)

### 4. 비동기 서버 명령과 로컬 운전 상태 맞추기

**문제:** 네트워크 요청이 늦게 도착하거나 서버가 재시작되면 이전 상태를 기준으로 보낸 운전 명령이 현재 공정에 적용될 수 있습니다.

**해결:** 서버 실행 ID·세션 ID·revision·중복 명령 ID·5초 명령 수명을 사용했습니다. 상태 전송과 명령 실행을 분리하고, Unity의 도메인 API가 현재 상태에서 실행 가능한지 최종 판단하도록 했습니다.

**결과:** 2026-12-03 Editor와 HTTP를 연결한 검증에서 원격 명령 7건 중 6건을 실행하고, 고장 중 Resume 1건은 거부했습니다. 서버와 연결이 끊겨도 현재 작업과 로컬 운전은 유지합니다.

[상태 전송](Assets/02.Scripts/LineWatch/CellStatePublisher.cs) · [명령 수신](Assets/02.Scripts/LineWatch/CellCommandClient.cs) · [서버](Server/LineWatch.Server/Program.cs)

## 시스템 구조

```mermaid
flowchart TB
    UI[관제 UI · 설비 점검 창] --> FC[FactoryProcessController · 운전/작업 조정]
    FC --> JOB[FactoryTransferJob · 남은 단계]
    JOB --> ROBOT[SCARA/FANUC FK·IK · 축 구동]
    JOB --> GRIP[RobotGripper · 집기/놓기]
    GRIP --> TRACK[CellProductTracker · ID/FIFO/슬롯/실물 대조]
    TRACK --> UI
    FC --> PUB[CellStatePublisher]
    TRACK --> PUB
    PUB --> SERVER[로컬 C# 서버 · 상태/명령/이벤트]
    SERVER --> CLIENT[CellCommandClient]
    CLIENT --> FC
    EXT[외부 API 사용자] --> SERVER
```

| 계층 | 책임과 주요 코드 |
|---|---|
| 공정 조정 | [FactoryProcessController](Assets/02.Scripts/LineWatch/FactoryProcessController.cs), [단계별 작업](Assets/02.Scripts/LineWatch/FactoryTransferJob.cs): 작업 배정·역압·운전 상태·중단/재개 |
| 상품·실물 | [CellProductTracker](Assets/02.Scripts/LineWatch/CellProductTracker.Factory.cs), [RobotGripper](Assets/02.Scripts/LineWatch/RobotGripper.cs), [GrippableItem](Assets/02.Scripts/LineWatch/GrippableItem.cs): 논리 기록과 실제 보유/포즈 대조 |
| 기구학 | [SCARA IK](Assets/02.Scripts/LineWatch/ScaraInverseKinematics.cs), [SCARA 경로](Assets/02.Scripts/LineWatch/ScaraMotionPlanner.cs), [FANUC IK](Assets/02.Scripts/LineWatch/FanucInverseKinematics.cs), [FANUC 기하](Assets/02.Scripts/LineWatch/FanucKinematicGeometry.cs) |
| 관제·수리 | [HUD](Assets/02.Scripts/LineWatch/FactoryPreparationHud.cs)와 카메라/설비/Telemetry partial, [수리 모델](Assets/02.Scripts/LineWatch/FactoryProcessController.Maintenance.cs) |
| 통신 | [상태 전송](Assets/02.Scripts/LineWatch/CellStatePublisher.cs), [명령 수신](Assets/02.Scripts/LineWatch/CellCommandClient.cs), [서버](Server/LineWatch.Server/Program.cs) |

물리 보유 권한은 **GrippableItem.Owner 하나**다. 상품 상태 변경은 CellProductTracker/RobotGripper 경로로 모으며, UI나 서버가 내부 ProductFlow를 직접 수정하지 않는다.

서버는 최근 상태를 메모리에 수신해 조회 API로 제공하고, Start/Pause/Resume/Stop을 중계하며 명령 요청/결과를 파일에 남긴다. 세션·서버 실행 ID·revision·중복 ID·5초 명령 수명을 사용한다. 최종 실행 허용 판정은 Unity에서 수행한다. 서버 단절 시 현재 작업과 로컬 운전을 유지한다.

## 개발 역할과 자산 활용

‘자체 구현’은 제공 제어 대신 프로젝트 C#으로 구현한 범위를 뜻한다. 코드·검증 도구·문서에는 **Codex의 설계/구현 지원**을 받았다.

| 구분 | 확인된 역할 |
|---|---|
| 사용자 | 공정·운영 정책·UI 방향 결정, 참고 이미지 제공, 단계별 의사결정, 직접 조작과 실행 결과 확인 |
| AI 지원 | 코드/씬·프리팹 연결 작성, 설계 선택 설명, 도메인 API/실행 관측·자동 검증, 문서·패키지 정리 |
| realvirtual Starter | 로봇·상품·작업장 모델과 재질 등 시각 자산. 원본 패키지는 수정하지 않음 |
| 프로젝트 코드 | 축 구동·FK/IK·경로·집기·상품 추적·운전/복구·UI·서버 어댑터 및 C# 서버 |

사용자가 직접 작성한 코드의 비율이나 AI 활용에 따른 시간 절감률은 측정하지 않았다. 세부 역할과 제공 자동 동작을 프로젝트 제어에서 분리한 과정은 보관 이력을 따른다.

## 검증 요약

| 확인한 동작 | 결과 |
|---|---|
| 연속 물류와 세 종류 수리 | 등록 36개 = 완료·출하 18개 + 잔류 18개, 미확정 0개 |
| 복수 작업 복구 | 등록 4개 = 완료 4개, 잔류/미확정 0개 |
| 원격 운전 명령 | 성공 6건 · 고장 중 Resume 거부 1건 |
| Windows 빌드/패키지 | 빌드 오류 0건·경고 6건. 서버 동반 20초 관측에서 상태 수신·종료 후 서버 정리 확인 |

각 행은 서로 다른 실행의 결과입니다. 세부 조건과 미검증 범위는 아래에 구분했습니다.

<details>
<summary>실행별 결과·근거·미검증 범위 보기</summary>

아래는 **서로 다른 날짜·실행 범위의 실제 기록**이다. 이번 문서 정리에서는 기능 검증을 재실행하지 않았다. 검증 코드와 단계별 문제/해결/역할은 [워크플랜](Assets/Docs/LineWatch_Work_Plan.md), 원본 설명은 [개발 이력](Assets/Docs/Development_History.md)에 있다.

| 실행 범위 | 실제 결과 | 로컬 근거 |
|---|---|---|
| 18개 연속 물류·세 수리 경로, Editor 2026-12-04 | 등록36 = 완료/출하18 + 잔류18, 미확정0. 다음18개의 실제 도착 후 Stop | `Logs/SingleProcess/maintenance-verification.json` |
| 복수 작업 복구, Editor 2026-12-02 | 등록4 = 완료4, 잔류/미확정0. 원래 단계·보유·FIFO·슬롯과 완료1회 보존 | `multi-recovery-verification.json` |
| 이력 보존형 시나리오 종료, Editor 2026-12-03 | 시나리오1 정산 후 #2의 A-000004 처리. 누적 등록4 = 완료3 + 공정 손실1 | `scenario-reset-verification.json` |
| 원격 명령 연결, Editor+HTTP 2026-12-03 | 5대/3품목·3개 완료, 명령7건 중 성공6/고장 중 Resume 거부1 | `server-verification.json` |
| 진단 카드·그래프, Editor 2026-12-04 | 세 종류 수치 전환 각1회,9개 설비 표본·입력칸 높이/고장 중 편집 가능 상태·게이지 겹침 수정 확인 | `condition-chart-verification.json` |
| 일반 Windows Player 시작, 2026-12-04 | 20초·등록18·동시 작업 최대2·미확정0·관리 코드 오류0. 완료품0 | `Player/20261204T133051Z-13dc03/player-check.json` |
| 서버 포함 패키지, Windows PowerShell 2026-12-04 | 5대/18개/3분기·revision36개 관측, 미확정/관리 코드 오류/native 타임아웃0. 종료 후5080 해제 | `package-verification.json` |

표의 짧은 파일명도 `Logs/SingleProcess/` 기준이다. 로그·빌드 결과는 Git에서 제외되므로 저장소에 검증 수치와 코드/한계를 함께 남긴다. 초기9개 전제의 과거 검증 스크립트를 현재 기본값에 일괄 재실행하지 않는다.

랜덤 장애 검증은 시간 경계 직전으로 설정한 fixture를 포함하며, 실제30~120초를 기다리는 장기 분포 시험은 하지 않았다. 단독 Player는 서버를 실행하지 않아 native Curl28 타임아웃9회가 있었고, 서버 동반 실행에서는0이었다.

사용자는 최신 화면의 일반 정상 동작과 서버 동반 실행·ONLINE 표시·Player/콘솔 종료를 확인했다고 보고했다. 모든 설비별 수리·사유 입력·외부 명령·독립 코드 리뷰를 확인한 것으로 확대하지 않는다. AI의 직접 버튼 클릭·콜백/입력 주입은 수행하지 않았다.

- 2026-12-04 일반 빌드는 오류0/경고6이었다. Editor 미컴파일 코드 알림1, 기존 panel 이름 숨김1, 커서/선택색 API obsolete2, 제공 HDRP 자산 스크립트 누락2를 기록했다. 무관한 제공 자산 정리는 하지 않았다.

</details>

## 한계와 향후 개선

- 실제 PLC/실물 로봇·비전 인식·이동 벨트 추종 집기·충돌 회피·동역학/산업 안전 검증을 구현한 시스템은 아니다. 현재 공정은 정지점 기반 집기를 사용한다.
- 정상 기준값·장애·냉각 수치는 가상 설비 모델이다. 실제 온도/힘 센서 해석으로 표현하지 않는다.
- 최신 공정의 장기/GPU 성능, 모든 고장/손실 조합·모든 화면비·다른 PC는 검증하지 않았다. 과거2대 셀3분 측정은 현재5대 공정의 성능으로 사용하지 않는다.
- 서버의 최신 상태는 메모리이며 앱 재시작을 넘는 생산 이력 DB·로그인·별도 외부 관제 웹 UI는 구현하지 않았다.
- 현재 참고 영상은 자동 운전과 고장 알림까지 담았습니다. 최종 포트폴리오 영상은 사용자가 별도로 촬영할 예정입니다.

## 문서 안내

| 문서 | 용도 |
|---|---|
| [공정 설계](Assets/Docs/Factory_Single_Process_Design.md) | 현재 공정·상품/보유 규칙·복구·코드 연결 |
| [기획과 범위](Assets/Docs/Starter_Portfolio_Plan.md) | 목표·완성 범위·기여·제출물과 미완료 항목 |
| [워크플랜](Assets/Docs/LineWatch_Work_Plan.md) | 최신 인수인계·단계별 실제 검증/사용자·AI 역할 |
| [개발 이력](Assets/Docs/Development_History.md) | 재편 전 README/계획/설계·기구학 사례와 과거 검증 원본 |

*문서 기준: 2026-12-08. 이번 정리는 README 구성과 링크를 확인했으며, 기능·빌드 검증 결과는 기존 실행 기록을 유지했습니다.*
