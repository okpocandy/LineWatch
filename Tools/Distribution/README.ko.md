# LineWatch Windows 실행 패키지

안내 기준: 2026-12-07. 실행/서버 구성은 기존 검증 상태를 유지합니다. 실제 운전 시연 영상은 프로젝트 README에 연결했으며 이 실행 ZIP에는 포함하지 않습니다.

## 시작과 종료

1. ZIP 전체를 쓰기 가능한 폴더에 압축 해제합니다.
2. **Start-LineWatch.cmd**를 실행합니다. 서버 준비 후 공장 화면이 열립니다.
3. Player 창을 닫으면 이번 실행에서 시작한 서버도 종료됩니다. 실행 안내 콘솔은 Player를 닫을 때까지 유지하세요.

Unity Editor와 .NET SDK/별도 .NET 런타임 설치는 필요하지 않습니다. Windows x64용 Unity Player와 자체 실행형 .NET 서버가 함께 들어 있습니다. 다른 PC의 OS·그래픽 드라이버 환경은 별도 확인이 필요합니다.

## 실행 콘솔과 서버의 역할

실행 콘솔은 서버 준비를 확인해 Player를 열고, Player 종료를 기다려 이번 서버를 정리하는 런처 안내창입니다. `Server ready. Opening LineWatch.` 메시지 이후 출력이 계속 늘지 않아도 정상입니다. 여기에 명령을 입력할 필요는 없으며 최소화해둘 수 있습니다. 현재 런처 창은 표시되며 자동으로 숨기는 기능은 추가하지 않았습니다.

실제 연결 상태는 공장 화면 왼쪽 설비 목록을 아래로 스크롤해 **DATA CONNECTION → ONLINE · 서버 연결**로 확인합니다. 일반 실행은 Player 창을 닫아 종료합니다.

- **Unity:** 로봇 FK/IK·관절 이동·집기/놓기·상품 상태와 운전 허용 여부를 판정합니다.
- **서버:** 5대/3품목 공정의 최근 상태를 메모리에 수신해 API로 제공하고, 외부 운전 명령을 Unity에 전달합니다. 서버 재시작 후에는 새 상태 수신이 필요합니다.
- **기록:** 명령 요청/결과는 이벤트 파일에 남깁니다. 서버가 모든 공장 상태를 데이터베이스에 영구 저장하는 구성은 아닙니다.

사용자가 동반 실행·ONLINE 표시·게임 종료 후 콘솔 종료를 확인했습니다. 이 보고를 모든 고장/원격 명령/다른 PC 검증 완료로 확대하지 않습니다.

## 기본 동작

- 재고18개(A/B/C 각6개)를 공급·분류·적재하고, 실제 출하·다음18개 입고를 반복합니다.
- 정상 운전 누적30~120초 사이에 가상 장애가 발생합니다. 왼쪽 해당 설비를 선택해 진단하고 안내된 조작·복귀 시험을 수행합니다.
- 복귀 시험 후 조치 내용을 직접 입력하고 **고장 해제 → 일시정지 → 운전 재개** 순서로 진행합니다.
- 일시정지/정지는 현재 물건과 로봇 작업을 보존합니다. 정지는 자동 물류 생성을 중단합니다.
- 설비 창에는 진단 수치·기준·최근30초 그래프가 표시됩니다. 수치는 가상 설비 모델이며 실제 PLC 측정값은 아닙니다.

## 연결과 기록

- 로컬 서버: `http://127.0.0.1:5080`, 공정 ID: `LineWatchFactory`.
- 서버 상태 확인: `http://127.0.0.1:5080/health`.
- 최신 공정 상태: `http://127.0.0.1:5080/api/cells/LineWatchFactory/state`.
- 실행별 `Logs/<시각-ID>/`에 Player/서버 로그와 명령 이벤트 파일이 남습니다. 명령 이벤트 파일은 명령이 발생했을 때 생성됩니다.
- 5080 포트가 사용 중이면 실행을 중단합니다. 기존 서비스를 직접 확인하고 종료한 뒤 다시 실행하세요. 런처가 기존 서버를 종료하거나 재사용하지 않습니다.
- 서버가 중단되더라도 Player는 현재 작업을 유지하며 로컬 모드로 동작합니다. 콘솔을 먼저 중단하면 서버가 종료되고 Player가 로컬 모드로 남을 수 있습니다.
- `LineWatch.exe`만 직접 실행하면 서버는 시작되지 않습니다. 모든 파일과 하위 폴더를 함께 유지하세요.

## 외부 상태 조회와 운전 명령

실행 콘솔은 유지하고 **새 PowerShell 창**에서 아래 API를 호출합니다. 별도의 외부 관제 화면은 포함되어 있지 않습니다. 상태는 위 `/state` 주소를 브라우저로 열어 조회할 수도 있습니다.

현재 운전 상태 조회:

```powershell
$base = 'http://127.0.0.1:5080/api/cells/LineWatchFactory'
$state = Invoke-RestMethod "$base/state"
$state.snapshot.state
```

아래 예시는 실제 **일시정지**를 요청합니다. 명령마다 최신 서버/세션 ID를 조회하고 새 명령 ID를 만듭니다.

```powershell
$state = Invoke-RestMethod "$base/state"
$id = [guid]::NewGuid().ToString()
$body = @{
    commandId        = $id
    action           = 'Pause'
    serverInstanceId = $state.serverInstanceId
    sessionId        = $state.snapshot.sessionId
} | ConvertTo-Json
Invoke-RestMethod "$base/commands" -Method Post `
    -ContentType 'application/json' -Body $body
```

처리 결과 조회:

```powershell
Invoke-RestMethod "$base/commands/$id" |
    Select-Object action, status, resultReason
```

`Pending`은 처리 대기, `Succeeded`는 실행 성공, `Rejected`는 실행 거부입니다. 거부 이유는 `resultReason`에서 확인합니다. 처리 대기이면 잠시 뒤 같은 결과 조회를 다시 실행합니다. 명령 수명은5초이며 현재 상태에서의 실행 가능 여부를 Unity가 다시 확인합니다.

요청의 `action`은 `Start` / `Pause` / `Resume` / `Stop`만 지원합니다. 동작을 바꿀 때는 요청 블록 전체를 다시 실행해 최신 연결 정보와 새 ID를 사용합니다. 고장 수리·명시 해제와 입고·출하는 Unity UI에서 진행합니다. 고장 해제 후에는 별도로 `Resume`을 요청합니다. 이 문서 정리에서는 외부 운전 명령을 보내지 않았습니다.

## 포함 범위와 확인 한계

서버 상태 수신·세션/revision·명령 중복/수명 계약은 기존 구현을 사용합니다. 이번 배포 점검은 정상 시작과5대/3분기/18개 상태 전송만 확인합니다. 원격 운전 명령·전체 출하/고장 복구·장기 성능·다른 PC에서의 동작을 모두 다시 검증한 패키지는 아닙니다.

개발용 시작 점검은 PowerShell에서 `./Launch-LineWatch.ps1 -Check`로 실행합니다. 기존 자동 운전을 관측하고20초 후 종료하며 UI 입력이나 원격 명령을 보내지 않습니다. 일반 실행에는 이 자동 종료가 없습니다.
