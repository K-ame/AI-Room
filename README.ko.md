# AI Room

[English](README.md) | [简体中文](README.zh-CN.md) | [繁體中文](README.zh-TW.md) | [日本語](README.ja.md) | **한국어**

[![CI](https://github.com/K-ame/AI-Room/actions/workflows/ci.yml/badge.svg)](https://github.com/K-ame/AI-Room/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/license-Apache--2.0-blue.svg)](LICENSE)

**나만의 AI 에이전트가 사는 방을 만드는 에디터.**

당신이 방과 캐릭터를 만들고, 당신의 에이전트가 이사 와서 오늘 하루를 무엇으로 채울지 스스로 결정합니다. 당신은 조종자가 아니라 관찰자입니다.

AI Room은 Windows 데스크톱 애플리케이션입니다. 같은 애플리케이션이 방을 편집·저장·내보내고, 열고 가져오고 재생합니다. 별도의 런타임 제품은 없습니다. 방은 **프로젝트**(폴더)로 편집되고 **패키지**(`.airoom`, 코드가 없는 개방형 형식 데이터의 불변 zip)로 내보내집니다. 에디터가 내보낸 것은 플레이어가 여는 것과 정확히 같습니다.

> AI Room은 아직 초기 개발 중이지만, 방을 짓고 내보내고 설치한 뒤 AI가 그 안에서 사는 모습을 보는 흐름은 실제 프로젝트에서 동작합니다.

## 할 수 있는 것

**방을 짓습니다.** glTF/GLB 방과 VRM 캐릭터를 가져오고, 스냅이 있는 기즈모로 오브젝트를 배치·변형하고, 조명과 카메라를 추가하고, 퍼포먼스를 오브젝트와 앵커에 연결하고, 환경음과 효과음을 구성하며, 편집하면서 계속 검증합니다. 에디터에는 계층, 인스펙터, 콘솔, 실행 취소/다시 실행, 그리고 내장 Unity 플레이어가 프로젝트를 실시간으로 렌더링하는 뷰포트가 있습니다. 플레이어를 쓸 수 없으면 프록시 지오메트리로 대체합니다.

**캐릭터를 데려옵니다.** VRM 0.x 및 VRM 1.0 캐릭터는 제작자가 만든 MToon 머티리얼 그대로 로드되고, 방은 원래의 glTF PBR 셰이딩을 유지합니다. 제작자가 선언한 아바타 라이선스는 패키지 manifest에 복사됩니다. 신체는 월드 스냅샷에서 포즈를 잡고 방의 퍼포먼스 클립을 따릅니다.

**어떻게 보일지를 정합니다.** 최대 9대의 카메라를 감시 카메라 스타일의 모니터 월로 배치할 수 있습니다. 하나의 장면과 하나의 월드 상태를 공유합니다. 방은 누군가 보고 있을 때만 렌더링됩니다. 시선을 떼면 렌더링이 멈추고, 에이전트의 생활은 그대로 이어집니다.

**데스크톱에서 함께 삽니다.** 같은 방을 창으로, 테두리 없는 데스크톱 펫으로, 또는 탐색기 아래에 붙는 배경화면으로 재생할 수 있습니다. 트레이 아이콘과 전역 단축키도 제공됩니다. 표시 표면을 바꿔도 장면을 다시 불러오지 않으며, 월드 상태는 현재 순간부터 이어집니다.

**에이전트를 들입니다.** 에이전트에게 액션 메뉴가 주어지는 일은 없습니다. 에이전트는 방을 관찰하고 시간이 지정된 몇 개의 단계를 제출하며, 방과 신체와 카메라가 그것을 수행합니다. 로컬 Host 프로세스가 유일한 진실 — 캐릭터가 어디에 있고, 무엇을 하고 있고, 방이 어떻게 보이는지 — 을 보유하고 HTTP API로 공개합니다. `airoom-mcp`가 같은 API를 MCP로 적응시키고, `airoom-agent`는 계약의 클라이언트 절반을 구현한 참조 웨이크 클라이언트입니다. 아무도 보지 않아도 생활은 계속됩니다.

**터미널에서 전체 흐름을 돌립니다.** 제작자나 Agent에게 필요한 모든 단계를 UI 없이 실행할 수 있습니다:

```bash
airoom-edit export  --project <dir> --out <file-or-dir>
airoom-edit install <package> --library <dir>
airoom-edit play    <room-id> --surface window|pet|wallpaper --seconds 30
```

`export`는 에디터와 동일한 검증과 결정적 패키징을 수행합니다. `play`는 셸과 동일한 Host + Unity 플레이어 조합을 시작하고 표준 출력에 JSON 결과 하나를 반환합니다.

## 동작 방식

- **World Core**(`AIRoom.Core`)는 엔진 의존성이 없는 순수 로직입니다. 시간, 캐릭터 상태, 방 상태, 퍼포먼스의 유일한 진실입니다.
- 로컬 **Host** 프로세스가 HTTP API, 영속화, 이벤트 출구, 라이브러리를 제공하고, Agent는 HTTP 또는 MCP로 대화합니다.
- **Windows 셸**(WPF)이 Home/라이브러리, 설정, 장면 에디터를 제공합니다.
- **Unity**는 누군가 보고 있을 때만 방을 렌더링합니다. 재생은 프로세스 밖 Host의 읽기 전용 스냅샷으로 구동되며, 모든 카메라가 같은 장면과 월드 상태를 공유합니다.

다음 읽을거리: [`docs/architecture.md`](docs/architecture.md), 이어서 [`docs/spec/`](docs/spec/).

## 시작하기

.NET 10 SDK가 필요합니다. 그 밖에 아무것도 필요 없습니다 — Unity도, API 키도 필요 없습니다.

```bash
dotnet build AIRoom.sln -c Release
dotnet run --project tests/AIRoom.Tests -c Release -- --strict
```

데스크톱 애플리케이션 실행:

```bash
dotnet build src/AIRoom.Shell/AIRoom.Shell.csproj -c Release
dotnet run --project src/AIRoom.Shell/AIRoom.Shell.csproj
```

그다음 [`docs/quickstart.md`](docs/quickstart.md)를 따라가세요. 방을 새로 만들거나 가져와서 내보내고 재생합니다. 퀵스타트는 HTTP observe/plan API, MCP 어댑터, 참조 웨이크 클라이언트도 다룹니다.

배포용 Windows 앱에는 독립형 Unity 플레이어가 포함되며, 최종 사용자는 Unity나 .NET SDK를 설치할 필요가 없습니다. Unity 부분을 수정하는 기여자에게는 Unity **6000.3.28f1**, URP 17.3.0, glTFast 6.20.0이 필요합니다 — [`unity/AIRoom.Unity/README.md`](unity/AIRoom.Unity/README.md)를 참고하세요. `powershell -ExecutionPolicy Bypass -File tools\package-windows.ps1`이 Windows 앱 전체를 조립합니다.

## 프로젝트 상태

에디터의 전체 루프와 Agent 전체 흐름은 실제 프로젝트에서 동작합니다. 방을 열고, 편집하고, 내보내고, 설치하고, 모든 표시 표면에서 재생할 수 있습니다 — UI로도, `airoom-edit`만으로도.

- 실제 Agent 승인은 설치된 플레이어의 일시정지 레이어와 일반·런타임·룸 설정 페이지 3개를 검증했습니다.
- 설치된 패키지에서 전체 기기 인수를 완료해 `editor-ui.md` 9절 체크리스트를 모두 충족했습니다: 첫 실행의 Home과 라이브러리, 에디터 왕복, 세 가지 표시 표면, 네 계층 설정과 작성자 설정 페이지, 가져오기/내보내기 검증, 그리고 실제 Agent 엔드투엔드입니다.
- 런타임 라인, 장면 에디터, 세 가지 표시 표면, 모니터 월, 런타임 및 고급 그래픽 설정, Agent 저작 CLI, 전체 흐름 재생 CLI는 구현되었고 285개의 실행 가능한 스펙으로 검증됩니다.


## 저장소 구조

```
docs/                    아키텍처, 규범 스펙
schemas/                 도구 및 방 JSON 스키마
samples/                 예제 방, 프로젝트, 프롬프트, 웨이크 루프
src/AIRoom.Core          World Core (netstandard2.1, 의존성 없음)
src/AIRoom.Editing       문서, 명령, 실행 취소/다시 실행, 추론
src/AIRoom.Packaging     프로젝트와 패키지 형식, 검증기, 라이브러리
src/AIRoom.Presentation  퍼포먼스 선택, 큐, 카메라 연출
src/AIRoom.Settings      계층 설정, 프로젝트 재정의, 제작자 선언
src/AIRoom.Host          로컬 데몬 (HTTP API, 영속화, 이벤트 출구)
src/AIRoom.Mcp           stdio MCP 어댑터
src/AIRoom.Agent         참조 웨이크 클라이언트 (OpenAI 호환)
src/AIRoom.Edit          Agent용 저작 및 전체 흐름 CLI (airoom-edit)
src/AIRoom.Shell         Windows 셸 (WPF): Home/라이브러리와 장면 에디터
unity/AIRoom.Unity       Unity 6.3 런타임 슬라이스: 재생, MToon, 모니터 월
tests/                   실행 가능한 계약 테스트 (테스트 프레임워크 불필요)
tools/                   빌드 보조 (Unity 플러그인 동기화, 앱 아이콘, 패키징)
```

`AIRoom.Shell`은 Windows 전용이며 `AIRoom.sln`에 포함되지 않습니다. CI는 `windows-latest`에서 별도로 빌드합니다.

## 문서

- [`docs/architecture.md`](docs/architecture.md) — 구조와 경계.
- [`docs/spec/`](docs/spec/) — 규범적 동작.
- [`docs/quickstart.md`](docs/quickstart.md) — 첫 실행.

## 라이선스

코드: Apache-2.0 ([`LICENSE`](LICENSE) 참조). 에셋은 각자의 라이선스를 따릅니다. 서드파티 고지: [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md).
