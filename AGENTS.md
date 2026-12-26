# AGENTS.md

이 문서는 IronworksTranslator 저장소에서 작업하는 에이전트를 위한 프로젝트 지침입니다.
루트에서 하위 전체 저장소에 적용됩니다.

## 프로젝트 개요

- IronworksTranslator는 Final Fantasy XIV 채팅과 NPC 대사를 실시간 번역하는 Windows WPF 데스크톱 앱입니다.
- 주 앱은 `src/IronworksTranslator/IronworksTranslator.csproj`이고 `net10.0-windows`, `UseWPF`, nullable, implicit usings를 사용합니다.
- 솔루션은 `src/IronworksTranslator/IronworksTranslator.sln`에 있으며 앱, `tests/IronworksTranslator.Tests`, `tools/IronworksLogDecryptor`를 포함합니다.
- .NET SDK는 `global.json` 기준 `10.0.100` 이상 최신 minor roll-forward를 사용합니다.
- 앱 릴리스와 업데이트는 GitVersion + Velopack 기반입니다. Visual Studio Publish 대신 `publish-release.ps1`를 사용합니다.

## 주요 명령

PowerShell 기준:

```powershell
dotnet restore src\IronworksTranslator\IronworksTranslator.sln
dotnet build src\IronworksTranslator\IronworksTranslator.sln -c Debug
dotnet test tests\IronworksTranslator.Tests\IronworksTranslator.Tests.csproj -c Debug
```

릴리스 패키징(`csproj`의 `Velopack` 패키지 버전과 일치하는 글로벌 `vpk` CLI 필요):

```powershell
.\publish-release.ps1
.\publish-release.ps1 -SkipVelopack
```

## 구조와 책임

- `App.xaml.cs`: Generic Host와 DI 구성, localization 등록, Serilog 초기화, 앱 시작/종료, WatchDog 실행.
- `Services/ApplicationHostService.cs`: 설정 로드, 앱 언어 적용, 메인 윈도우 활성화.
- `Services/FFXIV/`: Sharlayan 기반 FFXIV 프로세스/메모리 조회와 채팅/대사 폴링.
- `Models/ChatQueue.cs`: 채팅과 대사 큐. 큐 용량과 중복 방지 로직을 보존하세요.
- `Models/Settings/`: YAML로 저장되는 사용자 설정 모델. `IronworksSettings.Instance`가 런타임 전역 설정입니다.
- `ViewModels/`: CommunityToolkit.Mvvm 기반 WPF ViewModel. `[ObservableProperty]`, `[RelayCommand]`, Messenger, Dispatcher 패턴을 따릅니다.
- `Views/`: WPF XAML과 code-behind. WPF-UI 컨트롤과 기존 리소스 구조를 유지합니다.
- `Utils/Translator/`: Papago, DeepL API, MiLMMT 번역기 구현. 추상 기반 클래스는 `Utils/Translator/TranslatorBase.cs` 파일에 있지만 namespace는 `IronworksTranslator.Utils.Translators`입니다.
- `Resources/Strings/*.yaml`: UI 문자열 리소스. 사용자에게 보이는 문자열을 추가하거나 바꾸면 `ko-KR.yaml`과 `en-US.yaml`을 함께 갱신하세요.
- `Utils/AppPaths.cs`: 사용자 데이터 경로. 설정은 `%APPDATA%\IronworksTranslator`, 로그/모델/데이터는 `%LOCALAPPDATA%\IronworksTranslator` 아래에 둡니다.

## 코딩 규칙

- 기존 C# 스타일을 우선합니다. file-scoped namespace가 아니라 block-scoped namespace를 주로 사용합니다.
- nullable warning을 새로 늘리지 마세요. 기존 `#pragma warning disable` 범위는 필요한 경우에만 좁게 유지합니다.
- CommunityToolkit.Mvvm source generator 패턴을 따릅니다. 설정/화면 상태는 기존처럼 private backing field에 `[ObservableProperty]`를 붙이고 필요한 partial change hook을 추가합니다.
- 설정 모델에서 값 변경 후 즉시 저장되어야 하는 속성은 기존처럼 partial `On...Changed` 메서드에 `[SaveSettingsOnChange]`를 사용합니다.
- 컬렉션 설정을 추가할 때는 파일 저장 트리거가 누락되지 않도록 `TranslatorSettings.InitializeCollectionListeners()` 같은 기존 listener 패턴을 확인하세요.
- WPF UI 객체는 UI thread에서만 변경합니다. 백그라운드 작업, timer, queue 처리 중 UI 접근이 필요하면 `Application.Current.Dispatcher`를 사용합니다.
- 장시간 작업과 번역 호출은 UI thread를 막지 않게 유지합니다. 기존 semaphore/queue backpressure를 우회하지 마세요.
- 번역기는 실패하거나 지원하지 않는 언어를 받으면 로그를 남기고 원문을 반환하는 기존 동작을 유지합니다.
- 새 번역 엔진을 추가할 때는 enum, converter, 설정 UI, DI 등록, 재번역 메뉴, 테스트를 함께 검토합니다.
- 로컬 모델, tokenizer, 로그, 사용자 설정, API 키, `secrets/`, `bin/`, `obj/`, `publish/`, `Releases/` 산출물을 커밋하지 마세요.

## 테스트 지침

- 테스트는 xUnit v3를 사용하며 `tests/IronworksTranslator.Tests` 아래에 기능 영역별로 둡니다.
- FFXIV 프로세스, 실제 네트워크, 브라우저 렌더링, 대형 모델 파일이 필요한 테스트는 기본 단위 테스트에 넣지 마세요.
- 번역기나 외부 서비스 작업은 parsing, prompt rendering, fallback, error handling처럼 순수하거나 격리 가능한 로직을 우선 테스트합니다.
- 채팅 처리 변경은 `ChatWindowViewModelHelperTests`, `ChatQueueTests` 같은 기존 helper 중심 테스트를 확장하는 것을 선호합니다.
- 설정 변경은 기본값, YAML 호환성, 정규화, listener 저장 동작을 함께 고려합니다.

## 저장소 스킬 (절차의 단일 진실 원천)

반복되는 다단계 작업은 세부 절차를 임의로 추론하지 말고 반드시 아래 저장소 스킬을 먼저 읽고 따릅니다.

- 앱 릴리스 패키징·검증·게시: `skills/release-ironworks-translator/SKILL.md`
- 로컬 번역 모델(MiLMMT) 파인튜닝·병합·양자화·평가: `skills/train-eval-milmmt/SKILL.md`
- Cloudflare D1 번역 제보 검수 및 R2 런타임 용어집 배포: `skills/triage-translation-reports/SKILL.md`

## 릴리스 및 패키지 무결성 불변 규칙

- GitVersion 속성은 `Directory.Build.props`와 앱 csproj에 설정되어 있으므로 버전 스탬프를 우회하지 마세요.
- Velopack 업데이트 흐름을 바꾸는 경우 `UPDATE-TEST-CHECKLIST.md`와 `PUBLISH-README.md`를 함께 확인하고 갱신하세요.
- `WatchDogMain.exe`, native runtime packs, fonts, embedded string resources, encrypted log public key는 실행·배포 필수 자산이므로 csproj의 copy/resource 설정 변경 시 실제 publish 산출물을 검증합니다.
- **`Sharlayan.Lite` provenance 원칙:** 로컬 Sharlayan 피드나 소스 빌드를 시험할 때는 반드시 격리된 전용 `NUGET_PACKAGES` 캐시를 사용하고 그 캐시로 릴리스를 빌드하지 마세요. 정식/베타 릴리스는 반드시 `skills/release-ironworks-translator/SKILL.md`와 `tools/release-verification/Verify-SharlayanProvenance.ps1`에 따라 깨끗한 공식 `nuget.org` 전용 캐시 검증과 실제 Release 앱 라이브 스모크를 통과해야 합니다.

## 인게임 텍스트·용어집·로컬 모델 불변 규칙

- FFXIV 인게임 채팅·대사 유입 경로(`ChatLookupService`, `DialogueWindow` 등)는 반드시 `FfxivTextSanitizer`를 거쳐 SeString 제어 바이트 누수를 차단합니다.
- `MiLMMTGlossaryMatcher.cs`의 매칭 규칙(한국어 조사·어미 경계, 라틴어권 복수형/굴절, 가타카나 경계 등)을 수정할 때는 학습·데이터셋 파이프라인의 Python 매처(`tools/milmmt-dataset-builder/build_sft_dataset.py` 및 차세대 파이프라인 연동 시 `anyder` 저장소의 `src/anyder/controllable/glossary.py`)와 양쪽 단위 테스트를 함께 동기화합니다.
- 로컬 모델 품질과 승격 판정은 `eval_loss`나 비양자화 체크포인트가 아니라 **실제 배포용 양자화 GGUF + 그리디 디코딩** 결과로만 수행하며, 모든 평가 보고는 **안정성 실패(루프·언어 드리프트·빈 출력·잘림·태그 누수) 분자/분모와 정성 검수**를 내용 지표보다 먼저 표기합니다. 세대별 세부 학습·양자화·게이트 절차는 해당 스킬(`skills/train-eval-milmmt/SKILL.md`) 또는 모델 파이프라인 문서를 따릅니다.

## 작업 및 보안 규칙

- 작업 시작 시 `git status --short --branch`로 사용자 변경을 확인하고, 관련 없는 변경은 되돌리지 마세요.
- `docs/agent-log/` 등 커밋 대상 문서와 코드에는 로컬 절대 경로(`C:\`, `D:\`, `file:///`), 사용자 계정명, Cloudflare Account ID, 자격 증명, 플레이어 닉네임·원문 채팅·NPC 대사 원문을 남기지 마세요.
