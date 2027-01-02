# Codex 사용량 위젯

`CodexUsageWidget.exe`를 실행하면 작은 사용량 창이 열립니다. Codex app-server에 현재 로그인된 계정의 한도를 조회해 남은 비율(100%에서 사용량만큼 감소), 현지 리셋 시각, 초기화까지 남은 시간을 표시합니다. `위젯 설정`에 OpenCode Go API 키를 저장하면 OpenCode Go 구독의 5시간·주간·월간 사용량도 같은 창에 함께 표시합니다. Google Antigravity 공식 CLI(`agy`)가 설치·로그인되어 있고 `Gemini (agy 사용)`을 체크한 경우에만 Gemini Models 그룹의 5시간·주간 사용량을 조회해 함께 표시합니다. 5시간 한도는 분 단위, 주간·월간 한도는 일·시간 단위로 보이며 3분마다 자동 갱신합니다. `새로고침` 버튼으로 즉시 갱신할 수도 있습니다. 헤더의 반투명 원형 버튼이나 트레이의 `위젯 설정`을 열면 투명도를 45~100%로 조절할 수 있습니다.

트레이의 `사용량 기록·그래프`에서 최근 24시간·7일·30일 사용량 추세를 볼 수 있습니다. 성공한 갱신 데이터를 로컬에 30일간 보관하며, 리셋 주기가 바뀌면 선을 끊어 이전 주기와 새 주기를 구분합니다. `알림 정책…`에서는 서비스별 구간의 알림 사용 여부, 경고·위험 임계값, 반복 간격과 방해 금지 시간을 설정합니다. `성능 진단…`에서는 WorkingSet·Private Bytes·GC 힙·스레드·핸들·갱신 시간·UIA 조회 시간·app-server PID를 최근 7일 기록과 함께 확인합니다.

최근 8일 기록으로 현재 리셋 주기의 소모 속도를 계산해, 리셋 전에 소진될 것으로 예상되면 창 아래에 `예상 소진 Codex 5시간 23:10`처럼 표시합니다. 주간 한도는 경과 시간과 사용률을 비교해 `주간 페이스 +12%p`로 알려주며, 10%p 이상 앞서면 해당 초기화 주기에 한 번 트레이 알림을 보냅니다. 트레이 아이콘에는 표시 중인 한도 중 가장 빠듯한 잔여량을 숫자로 표시하고(30% 미만 노랑, 10% 미만 빨강, 조회 실패 회색), 툴팁에는 서비스별 잔여량을 함께 적습니다.

OpenCode Go 목록은 API 키가 입력되어 있고 그 키로 사용량 조회가 인증될 때만 나타납니다. 키가 없거나 인증되지 않으면 나머지 목록만 표시하고, 인증에 실패한 경우 상태줄에 `Go 키 인증 실패`만 남깁니다. 키는 `위젯 설정`의 `OpenCode Go API 키` 입력란에서 저장하거나 지울 수 있으며, 저장 시 실제 조회로 키를 먼저 확인합니다. 사용률은 OpenCode Go가 알려주는 사용률을 그대로 뒤집어(100% − 사용률) 잔여량으로 표시하고, 월간 한도는 `월간 한도` 행으로 구분합니다.

Claude는 Claude Code가 저장한 OAuth 로그인 정보(`~/.claude/.credentials.json`, `CLAUDE_CONFIG_DIR` 우선, Windows 자격 증명 관리자의 `Claude Code-credentials`)를 읽어 Anthropic의 OAuth 사용량 엔드포인트에서 5시간·주간 한도와 모델별 주간 한도를 가져옵니다. claude.ai 웹이나 Claude 데스크톱 앱 로그인은 Claude Code 자격 증명이 아니므로 위젯에서 사용할 수 없습니다. 로그인 정보가 없거나 만료됐으면 상태줄에 `Claude Code 로그인 필요` 또는 `Claude Code 로그인 만료`만 표시하고 다른 서비스는 그대로 보여줍니다. 토큰은 화면·설정·로그에 남기지 않으며 사용량 조회에만 사용합니다. `표시 서비스`에서 Claude를 끌 수 있습니다.

Gemini는 Google Antigravity 공식 CLI(`agy`)의 `agy usage --json` 명령으로 Gemini Models 그룹의 5시간·주간 한도를 가져옵니다. 위젯은 토큰을 직접 읽거나 저장하지 않고 CLI의 로그인 상태를 그대로 사용하며, 자동 업데이트를 끄고 격리된 작업 폴더에서 사용량 명령만 실행합니다. `표시 서비스`의 `Gemini (agy 사용)`은 기본적으로 꺼져 있으며, 체크한 경우에만 3분 주기로 agy를 실행합니다. 체크하지 않으면 agy 프로세스를 전혀 실행하지 않습니다. CLI가 설치되지 않았으면 `Gemini (CLI 설치 필요)`로 비활성화되고, 로그인이 필요하면 상태줄에 `Gemini 로그인 필요`를 표시합니다.

위젯은 한 번에 하나만 실행됩니다. 이미 실행 중인 상태에서 실행 파일을 다시 실행하면 새 인스턴스는 종료되고, 숨겨져 있던 기존 위젯 창이 다시 나타납니다.

설정의 `항상 위` 체크박스로 다른 창 위에 고정할지 선택할 수 있습니다. 기본값은 켜짐이며, 변경 즉시 메인 창과 설정 창에 적용하고 재실행 후에도 복원합니다. `표시 서비스`의 `Codex`·`Claude`·`OpenCode Go`·`Gemini (agy 사용)` 체크박스로 목록에 표시할 서비스를 고를 수 있습니다. Codex·Claude·Antigravity CLI가 설치되지 않았거나 OpenCode Go API 키가 없으면 해당 서비스는 선택할 수 없고, 설정에 `(CLI 설치 필요)`·`(API 키 필요)`로 이유가 표시됩니다. 키를 저장하면 바로 선택할 수 있게 됩니다. 메인 창은 서비스마다 유리 카드 하나를 그리고 그 안에 모든 한도를 큰 잔여 비율·게이지바·초기화 시각과 함께 펼쳐 보여줍니다. 밝은 글라스모피즘 스타일의 그라데이션·광택 테두리와 둥근 모서리를 사용하며, 유리 느낌은 그라데이션과 창 투명도로 표현합니다. 투명도는 기존 슬라이더로 조절합니다.

헤더의 반투명 원형 버튼을 열고 `윈도우 시작 시 자동 실행`을 선택하면 현재 Windows 사용자 계정의 Run 레지스트리에 실행 파일 경로를 등록합니다. 다른 PC에서도 파일을 복사한 뒤 위젯을 실행하고 이 항목을 선택하면 해당 PC의 경로로 등록됩니다. 위젯을 실행하려면 .NET 8 Desktop Runtime과 Codex CLI가 설치되어 있고 ChatGPT 계정으로 로그인되어 있어야 합니다.

창을 드래그해서 옮긴 위치, 표시 모니터, 투명도를 저장하고 재실행 시 복원합니다. 설정은 `%LOCALAPPDATA%\CodexUsageWidget\settings.json`에 저장합니다. 사용량 기록은 `history-YYYYMMDD.jsonl`, 성능 진단은 `diagnostics-YYYYMMDD.jsonl`로 같은 폴더에 저장하며 외부 서버로 전송하지 않습니다. 진단 이벤트는 키·토큰·Authorization 형태의 민감한 값을 가립니다. OpenCode Go API 키는 평문으로 저장하지 않고 Windows DPAPI(현재 사용자)로 암호화한 값만 설정 파일에 남기며, 다른 사용자나 다른 PC에서는 복호화되지 않으므로 그때는 키가 없는 것으로 처리합니다. 선택한 모니터가 연결되어 있지 않으면 주 모니터의 화면 안으로 복원합니다.

잔여량이 30% 이상이면 초록색, 30% 미만이면 노란색, 10% 미만이면 빨간색으로 표시합니다. 기본적으로 Codex·Claude·OpenCode Go·Gemini의 각 한도가 30% 또는 10% 미만이 되면 트레이 알림을 보냅니다. `알림 정책…`에서 구간별 기준을 바꾸거나 반복 알림 간격을 지정할 수 있으며, 방해 금지 시간대의 알림은 시간대가 끝난 뒤 조건이 계속되면 전달합니다. 동일한 초기화 주기와 단계에는 재실행해도 반복해서 알리지 않으며, 한 번에 10% 미만으로 내려가면 10% 알림만 보냅니다. 알림 표시 여부는 Windows 알림 설정의 영향을 받습니다.

위젯과 설정 창은 작업표시줄에 표시되지 않습니다. 트레이 아이콘을 우클릭하면 숨기기/보이기, 새로고침, 위젯 설정(투명도·항상 위·자동 실행·표시 서비스·API 키), 표시 서비스, 표시 모니터 선택, 종료 메뉴를 사용할 수 있습니다. 트레이 아이콘을 더블클릭하면 위젯을 숨기거나 다시 표시합니다. 제목줄의 닫기 버튼은 위젯을 숨기며, 프로그램을 종료하려면 트레이 메뉴의 `종료`를 선택합니다. 설정 창은 한 번에 하나만 열리며, 이미 열려 있으면 새로 만들지 않고 기존 창을 앞으로 가져옵니다.

선택한 표시 모니터의 작업표시줄 왼쪽 빈 공간에는 **서비스 로고**(OpenAI·OpenCode·Claude·Gemini)를 표시하고, 현재 서비스의 한도를 텍스트와 얇은 게이지 바로 보여줍니다. 6초마다 Codex → Claude → OpenCode Go → Gemini 순서로 다음 서비스로 넘어가며, 각 한도는 `5H 73% 4h05m`, `W 54% 2d11h`, `M 28% 9d23h`처럼 짧게 적고 잔여 퍼센트만 굵게 표시하며, 그 아래에 남은 양은 녹색, 사용한 양은 빨간색으로 채운 얇은 바를 그립니다. 서비스가 바뀔 때는 페이드 없이 내용을 즉시 바꾸고, 너비가 달라질 때만 표시 영역을 한 번 조정합니다. 모든 서비스를 함께 표시하는 최소 모드에서는 순환하지 않습니다. 마우스를 올리면 말풍선에 표시 중인 모든 서비스의 모든 한도, 남은 비율, 초기화 시각이 정확히 나열됩니다. 배지 배경은 투명해 작업표시줄·배경이 그대로 비치며, 작업표시줄이나 배경화면 색을 따로 읽지 않습니다. 한국 시간 평일 10:00–13:00, 15:00–19:00(딥시크 피크)에는 OpenCode 로고가 무지개색으로 흐르며, 주말과 중국 공휴일에는 표시하지 않습니다. 신정·노동절·국경절은 연도와 무관하게 적용하고, 음력·연휴는 2026–2028년 목록을 사용합니다. 이후 연도는 목록 갱신이 필요합니다. 초기화까지 남은 시간은 60분이 넘으면 `4시간 5분`·`2h55m`처럼 시간·분으로, 24시간이 넘으면 `3일 5시간`·`2d11h`처럼 일·시간으로 적습니다. `표시 서비스`에서 한쪽을 끄면 남은 서비스만 순환합니다. 작업표시줄에 창이 많아 빈 공간이 좁으면 초기화 시간 → 구간 이름 순으로 덜어내고, 아주 좁으면 서비스별 최저 잔여량만(`C27%` / `G23%`) 표시하며 그래도 들어가지 않을 때만 표시를 생략합니다. 시작 메뉴를 여는 동안처럼 작업표시줄 구조를 잠시 읽지 못하면 배지를 숨기지 않고 마지막 배치를 유지합니다. `표시 모니터`를 바꾸면 바탕화면 위젯과 작업표시줄 표시가 함께 이동하며, 재실행 후에도 선택을 복원합니다. 누르면 숨겨진 기존 위젯 창을 엽니다. 기존 날씨·시작·앱·트레이 아이콘은 유지하며, 해당 모니터에 작업표시줄이 없거나 표시할 공간이 부족하거나 작업표시줄 구조를 확인할 수 없으면 이 표시만 숨깁니다. 위치와 탐색기 재연결은 30초마다 Win32 자식 창 열거로 확인하며, Explorer UIA 조회는 60초마다 또는 배지 데이터·작업표시줄 구조가 바뀔 때만 전용 STA 스레드에서 수행합니다. 125·150% 배율에서도 작업표시줄 DPI에 맞춰 가운데 정렬하고, 사용량은 기존 3분 갱신 결과를 함께 사용합니다. codex app-server는 하나만 유지해 재사용하며, 3분마다 강제 GC나 작업 집합 비우기를 하지 않습니다. 조회 실패 시 마지막 수치에 `!`를 붙입니다. 이 기능은 Windows 위젯 보드에 등록하는 방식이 아니라 작업표시줄 안의 별도 표시 창이며, Windows의 탐색기 구조 변경에 영향을 받을 수 있습니다.

작업표시줄 위젯이나 바탕화면 위젯 창을 우클릭하면 트레이 아이콘과 같은 메뉴를 엽니다. 숨기기·보이기, 새로고침, 위젯 설정과 하위 메뉴를 그대로 사용할 수 있습니다. 작업표시줄 메뉴는 앱 메뉴의 배율에 맞춰 위치를 계산하고, 열린 메뉴에 입력 포커스를 부여합니다.

트레이의 `Tibo 리셋 예고`에서 예고 알림을 켜고 끄거나 최근 예고의 X 원문을 열 수 있습니다. 알림은 기본으로 켜져 있으며, [Codex Resets](https://codex-resets.com/)의 [공개 API](https://codex-resets.com/api/docs)를 2분마다 확인합니다. X API 키나 별도 로그인이 필요하지 않습니다. 개인 계정의 사용량·인증 정보는 이 서비스로 전송하지 않습니다.

공개 API의 `scheduled_reset`과 `active_watch` 중 Tibo(`@thsottiaux`)의 X 원문 링크가 확인되는 예고·관찰을 알립니다. 확정 예고가 있으면 우선 표시하고, 확정 예고가 없을 때 유효한 `elevated`·`strong` 관찰을 알립니다. 관찰은 `리셋 가능성 관찰` 제목과 `확정 예고 아님` 문구로 구분하며, 서비스의 추정 확률(있을 경우)과 관찰 기한을 표시합니다. 완료된 리셋 기록만으로는 알리지 않습니다.

현재 등록된 유효한 예고·관찰은 첫 실행에서도 한 번 알리고, 유형·본문·참고 기한의 알림 이력을 설정 파일에 저장해 재실행이나 자료 재등장으로 반복 알림이 나오지 않게 합니다. 추정 확률만 바뀌면 다시 알리지 않고, 관찰이 확정 예고로 바뀌거나 본문·참고 기한이 바뀌면 새 알림으로 구분합니다. 기한이 지난 자료는 원문만 확인할 수 있고, 완료됐다고 표시하지 않습니다. 트레이의 `예고·관찰 알림 받기`로 두 유형의 알림을 함께 켜고 끌 수 있습니다.

리셋 예고·관찰 알람은 작업표시줄에 표시되는 별도 창으로 열리고 다른 창 위에 유지됩니다. 자동으로 사라지지 않으며, `확인` 버튼(또는 Enter)을 눌러야 닫힙니다. Esc나 Alt+F4로는 닫히지 않습니다. `X 원문 보기`로 원문을 열어도 알람 창은 유지됩니다. 앱이나 Windows를 종료할 때는 함께 닫힙니다.

데이터 제공: Codex Resets — OpenAI와 별개인 커뮤니티 서비스입니다. 공개 자료 반영 지연이나 분류 오류가 있을 수 있어 X 실시간 알림이나 개인 계정 리셋을 보장하지 않습니다. 자료가 15분 이상 오래됐거나 조회에 실패하면 트레이에 확인 실패·갱신 지연을 표시합니다.

Codex CLI의 app-server 프로토콜을 사용합니다. 앱이 실행되는 동안 codex app-server 프로세스 하나를 유지하고 3분마다 같은 프로세스에 요청합니다. Codex 쪽에는 별도의 비밀번호나 API 키를 저장하지 않습니다. OpenCode Go는 `https://opencode.ai/zen/go/v1/usage`를 위젯 설정에 저장한 API 키로 조회하며, 키는 DPAPI로 암호화해 보관합니다. Claude는 Claude Code가 저장한 OAuth 토큰으로 `https://api.anthropic.com/api/oauth/usage`를 조회하며 토큰을 별도로 저장하지 않습니다. Gemini는 `Gemini (agy 사용)`을 체크한 경우에만 Antigravity 공식 CLI(`agy`)의 `usage --json` 명령이 반환하는 Gemini Models 그룹 사용량을 사용하며 토큰을 직접 읽거나 저장하지 않습니다. Codex·OpenCode Go·Claude·Gemini 조회가 실패하면 5~30분 백오프로 재시도 빈도를 줄입니다. OpenCode Go 사용량·키와 Claude 토큰은 다른 서비스로 전송하지 않습니다.

앱 업데이트는 시작 시와 6시간마다 [GitHub 최신 정식 릴리스](https://github.com/murse2000/codex-usage-widget/releases/latest)를 확인합니다. 트레이의 `앱 업데이트 → 업데이트 확인`으로 직접 확인할 수도 있습니다. 새 버전이 있으면 릴리스 이름과 변경 내용을 함께 보여주고 설치 여부를 묻고, `예`를 선택했을 때만 다운로드합니다. `아니요`를 선택한 버전은 자동으로 다시 묻지 않으며, 수동 확인에서는 다시 선택할 수 있습니다. 확인 실패는 트레이에 표시하고, 수동 확인이나 동의 후 다운로드·설치가 실패하면 오류 안내를 표시합니다.

공개 GitHub 릴리스에서 업데이트 정보를 직접 조회하고 파일을 다운로드합니다. 업데이트에 GitHub CLI(`gh`) 설치, GitHub 로그인이나 토큰이 필요하지 않습니다.

업데이트 ZIP의 SHA-256을 GitHub 릴리스 메타데이터와 대조한 뒤, 압축 내부의 실행 파일 이름·버전을 확인합니다. 설치 준비가 끝나면 위젯을 종료하고 같은 경로의 실행 파일을 교체한 후 다시 실행합니다. 교체 또는 재실행 시작에 실패하면 기존 실행 파일을 유지하거나 백업에서 복구합니다. 설정 파일과 자동 실행 등록 경로는 유지됩니다. 실행 파일 폴더에 쓰기 권한이 있어야 하며, 관리자 권한이 필요한 폴더에서는 쓰기 가능한 폴더로 이동해 사용하세요. 이 복구는 설치 과정의 실패를 대상으로 하며 새 버전 실행 후 발생하는 기능 오류까지 자동 감지하지는 않습니다.

`v1.2.0` 이하에서 GitHub CLI 설치 안내 때문에 업데이트할 수 없다면 `v1.3.0` 이상의 실행 파일로 한 번 직접 교체하세요. 이후에는 GitHub CLI 없이 위젯에서 업데이트할 수 있습니다. 릴리스에는 바로 실행하는 `CodexUsageWidget.exe`와 자동 업데이트용 `CodexUsageWidget-win-x64.zip`을 제공합니다. 둘 다 .NET 8 Desktop Runtime이 필요합니다.

초기화 문구는 글자 크기와 길이에 맞춰 표시 영역을 확보합니다. 투명도 창은 슬라이더와 자동 실행 체크박스를 자동으로 세로 배치해 겹침을 방지합니다.

소스에서 실행 파일을 만들려면 .NET 8 SDK가 필요합니다.

```powershell
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -o obj/publish
Copy-Item obj/publish/CodexUsageWidget.exe . -Force
```

레이아웃 회귀 검증은 연결된 모니터, Codex·Claude·OpenCode Go·Gemini 목록 조합, 확대된 글꼴에서 카드와 상태줄의 크기·겹침, 서비스 표시를 끌 때 카드에서 빠지는지 확인합니다. 기본 검증은 `obj/verification-data` 격리 폴더를 사용해 실제 사용자 설정을 건드리지 않습니다.

```powershell
dotnet run --project tests/LayoutVerification.csproj -c Release
```

사용량 히스토리 보관·리셋 분할·다운샘플링·그래프 UI, 소진 예측·주간 페이스·트레이 아이콘, 구간별 알림 정책·방해 금지·저장 롤백, 성능 진단 보관·민감정보 가림·추세 UI 검증:

```powershell
dotnet run --project tests/LayoutVerification.csproj -c Release -- --history
dotnet run --project tests/LayoutVerification.csproj -c Release -- --forecast
dotnet run --project tests/LayoutVerification.csproj -c Release -- --alert-policy
dotnet run --project tests/LayoutVerification.csproj -c Release -- --diagnostics
```

Claude 자격 증명 읽기·OAuth 사용량 파싱·HTTP 상태 구분 검증:

```powershell
dotnet run --project tests/LayoutVerification.csproj -c Release -- --claude
```

Gemini(Antigravity CLI) JSON·텍스트 사용량 파싱·오류 구분·로고 검증:

```powershell
dotnet run --project tests/LayoutVerification.csproj -c Release -- --gemini
dotnet run --project tests/LayoutVerification.csproj -c Release -- --gemini --live
```

OpenCode Go 응답 파싱·0~100 제한·HTTP 상태 구분·DPAPI 저장·실제 조회 검증:

```powershell
dotnet run --project tests/LayoutVerification.csproj -c Release -- --go
$env:OPENCODE_GO_KEY = "oc_sk_..."
dotnet run --project tests/LayoutVerification.csproj -c Release -- --go --live
```

키가 없거나 인증되지 않으면 Go 목록을 표시하지 않는지, 키를 저장하면 세 구간이 나타나고 지우면 사라지는지 함께 확인합니다. 실제 조회 검증도 격리 폴더를 사용하며 키를 출력하지 않습니다.

Tibo 예고의 분류·원문 검증·중복 방지·요청 제한·설정 저장 검증과 공개 API 연결 확인:

```powershell
dotnet run --project tests/LayoutVerification.csproj -c Release -- --tibo --live
```

실제 Windows 알림 표시까지 확인하려면 `--tibo-delivery`를 사용합니다. 알림이 켜져 있고 아직 알리지 않은 유효한 실제 자료가 있을 때만 실행하며, 성공한 전송은 중복 방지 이력에 유지합니다.

업데이트 검증은 모의 HTTP 응답과 별도 임시 설치 경로를 사용합니다. 인증 없는 공개 URL 요청, 동의·거절 창, 버전·해시·ZIP 경로 검증, 잠긴 파일 교체·재실행, 설치 실패 시 복구를 검사하며 사용자 설정을 백업·복원합니다.

```powershell
dotnet build tests/fixtures/UpdateFixture.csproj -c Release
dotnet run --project tests/LayoutVerification.csproj -c Release -- --updates
```

다음 버전을 배포할 때는 프로젝트의 `Version`을 올리고 게시한 단일 EXE만 ZIP에 넣어야 합니다. `v{Version}` 태그의 정식 GitHub 릴리스에 고정 파일명 `CodexUsageWidget-win-x64.zip`으로 첨부하세요. 초안·시험판과 현재보다 낮거나 같은 버전은 업데이트 대상에서 제외합니다. GitHub가 제공하는 ZIP 자산의 `digest`가 없으면 설치하지 않습니다.

실제 작업표시줄 안의 배치·화면 표시·클릭·재생성과 메인 창 연동 검증:

```powershell
dotnet run --project tests/LayoutVerification.csproj -c Release -- --taskbar
```
