# Anyder 세대 교체형 전환 및 모델 라인업 설계안 (2026-12-02)

## 1. 배경 및 목표

- 기존 `Ironworks Translator 1B / 4B v0.3` (현재 `TranslatorEngine.MiLMMT` 하위)은 일시적(interim) 라인업으로 간주하고, 다음 업데이트·릴리스에서 **Anyder**로 로컬 번역 엔진을 세대 교체한다.
- 다음 릴리스 기준 사용자에게 노출되는 번역 엔진 선택지는 다음 **3종**으로 단순화한다.
  - `Papago`
  - `DeepL (API)`
  - `Anyder` (기본 추천 로컬 엔진)
- 현재 `AnyderModelProfiles`가 `MiLMMTModelProfile` 및 `MiLMMTModelSize.Ironworks_4B`를 임시 차용하고 있는 구조를 걷어내고, **공통 로컬 모델 프로파일 + 엔진별 카탈로그 + 티어 기반 설정**으로 재설계한다.

## 2. 모델 라인업 전략 및 E2B 검증 게이트

### 2.1 게이밍 GPU 메모리 현실

- FFXIV 클라이언트가 GPU VRAM을 통상 3~6 GB 이상 점유하므로, `Anyder E4B Q6_K` (파일 약 5.75 GiB, 런타임 약 6.8 GB)는 12~16 GB 이상 GPU 환경에 적합하다.
- 주류 8 GB 이하 게이밍 GPU와 내장 GPU 사용자를 포괄하기 위해 3단계 티어 라인업을 목표로 한다.

### 2.2 후보 라인업

1. **선호 구성 (Gemma 4 메인):** `1B (Gemma 3 1B PT)` / `E2B (Gemma 4 E2B PT)` / `E4B (Gemma 4 E4B PT)`
   - 선행 A/B 실험에서 Gemma 4 PT 베이스가 Gemma 3 PT 대비 번역 품질 우위를 보였으므로, 중형·고품질 티어는 Gemma 4 계열을 우선 검토한다.
   - Gemma 4에는 1B급 모델이 없으므로 초경량 티어(`~1.3–1.5 GB`)는 `Gemma 3 1B PT`로 채운다.
2. **대체 구성 (E2B VRAM 부담이 클 경우):** `1B (Gemma 3 1B PT)` / `4B (Gemma 3 4B PT)` / `E4B (Gemma 4 E4B PT)`
   - Gemma 4 E2B는 Per-Layer Embeddings(PLE) 포함 전체 파라미터가 약 5.1B급이므로, 양자화별 실제 GGUF 크기·GPU VRAM 점유·추론 속도가 `Gemma 3 4B Q5_K_M`(파일 2.83 GB / 런타임 3.6 GB) 대비 8 GB 게이밍 GPU에서 유리한지 **본격 학습 전 실측 검증(Option B)** 후 최종 확정한다.

### 2.3 버전 정책

- 초기 공개 모델 버전은 `v0.1` (`sappho192/anyder-e4b-v0.1` 등)로 시작한다.
- 인게임 실사용 검증과 번역 제보(Biggs) 피드백 루프를 거쳐 라인업·품질·양자화가 안정화된 시점에 `v1.0`으로 승격한다.

## 3. IronworksTranslator 코드 아키텍처 전환 계획

### 3.1 `LocalModelProfile` 공통화 및 카탈로그 분리

- `MiLMMTModelProfile`에 Anyder 모델을 추가하던 임시 구조를 해체한다.
- 로컬 GGUF 런타임에 필요한 공통 속성을 `LocalModelProfile`로 분리한다.
  - 식별자/티어, 양자화, HF 리포지토리, 파일명, 파일 크기, SHA-256, 예상 메모리(GB), 지원 언어, 로컬 디렉터리명, 설명 리소스 키, 표시명, `SupportsGlossaryPrompt`, `SupportsStylePrompt`, `AllowTemporaryFallback`
  - 필요 시 모델 계열별 프롬프트/디코딩 프로파일 메타데이터를 프로파일에 선언할 수 있도록 확장 여지를 둔다.
- 엔진/라인업 카탈로그를 별도 파일로 분리한다.
  - `AnyderModelProfiles`: 활성 3단계 티어(`Light`, `Balanced`, `Quality` 또는 `AnyderModelTier`) 중심의 데이터 주도 목록. 중간 티어가 `E2B`로 확정되든 `4B`로 확정되든 카탈로그 정의만 교체하면 설정 UI·다운로드·테스트가 일관되게 동작하도록 구성한다.
  - `RetiredLocalModelProfiles` (또는 `LegacyMiLMMTModelProfiles`): 기존 `ironworks-translator-1b/4b-v0.3` 및 이전 retired 모델들을 임시 fallback·정리(cleanup) 대상으로 유지한다.
- **단일 GPU 로더 수명주기 유지**: `LLamaWeights` 인스턴스는 한 시점에 1개 로컬 모델만 VRAM에 적재하여 모델/티어 전환 시 이중 점유를 방지한다.

### 3.2 번역 엔진 선택지 정리 및 기존 사용자 마이그레이션

- **UI 드롭다운**: `Papago`, `DeepL (API)`, `Anyder` 3개만 노출한다. 재번역 컨텍스트 메뉴와 설정 화면 설명(`ko-KR.yaml`, `en-US.yaml`)도 `Anyder` 기준으로 단일화한다.
- **설정 스키마 마이그레이션 (`settings.v6.yaml` → `settings.v7.yaml`)**:
  - 기존 `TranslatorEngine.MiLMMT` 선택 사용자는 자동으로 `TranslatorEngine.Anyder`로 매핑한다.
  - 기존 모델 크기 설정은 티어별로 자동 매핑한다(`Ironworks_1B` / `MiLMMT_1B` → `Light(1B)`, `Ironworks_4B` / `MiLMMT_4B` / `MiLMMT_12B` → `Balanced(E2B 또는 4B)`).
  - 하위 호환 YAML 변환기(`LegacyV1SettingsYamlTypeConverter`) 및 단위 테스트(`SettingsTests`, `TranslatorFallbackPolicyTests`, `StartupMiLMMTUpgradePromptTests`, `TranslationReportViewModelTests`)를 함께 갱신한다.
- **무중단 임시 Fallback 정책**:
  - 기존 사용자가 앱 업데이트 직후 Anyder 모델을 아직 내려받지 않은 경우, 로컬에 이미 존재하는 `ironworks-translator-1b/4b-v0.3` (및 기존 fallback 가능 모델)으로 즉시 번역을 이어가면서 시작 안내/설정 UI에서 Anyder 모델 다운로드를 유도한다.
  - Anyder 모델 다운로드가 완료되면 기존 `v0.3` 파일 정리 옵션을 제공한다.
- **로그 및 Biggs 제보 식별**:
  - 제보/진단 메타데이터에는 엔진 enum 이름만이 아니라 실제 활성화된 `LocalModelProfile`의 모델 파일/프로파일 식별자(예: `anyder-e4b-v0.1.Q6_K.gguf` 또는 fallback 시 `ironworks-translator-4b-v0.3.Q5_K_M.gguf`)를 기록한다.

## 4. Option B 실측 결과: Gemma 4 E2B vs Gemma 3 4B vs Gemma 4 E4B (2026-12-02)

### 4.1 측정 환경 및 조건

- **GPU / 런타임**: RTX 4080 SUPER (16 GB), 프로덕션 `NativeRuntimePacks` (`milmmt-cuda` / `milmmt-vulkan`), `GameSafe` 설정 (`ContextSize=2048`, `GpuLayerCount=99`, `BatchSize=512`, `UBatchSize=128`, `SwaFull=false`, `SeqMax=4`, `KVUnified=true`, CUDA Fused GPU `lm_head` + Active-Vocab 활성).
- **Gemma 4 E2B 텍스트 전용 파라미터 분해 (`google/gemma-4-E2B`, 오디오·비전 제거 후)**:
  - `token_embd`: `402.7M`
  - `per_layer_embd` (PLE): `2,390.2M` (**51.6%**)
  - `transformer`: `1,835.8M`
  - **합계**: `4,628.6M` (이 중 GPU 상주 대상은 `token_embd + transformer = 2,238.5M`)
  - **KV 캐시 구조**: `shared_kv_layers = 20` (35레이어 중), `head_count_kv = 1`, `sliding_window = 512` → `GameSafe` 전체 KV 버퍼 단 **`36 MiB`** (Gemma 3 4B의 `272 MiB` 대비 약 1/7.5).
- **중요 발견**: `llama.cpp` 로더가 Gemma 4의 `per_layer_token_embd` (PLE)를 GPU가 아닌 **`CPU_Mapped` (호스트 메모리 mmap)** 에 자동 배치하므로, 실제 GPU VRAM 점유량이 디스크 파일 크기보다 훨씬 작다.

### 4.2 CUDA 실측 비교표 (`GameSafe`, `SeqMax=4`)

> **속도 해석 주의**: `Gemma 4 E2B`는 파인튜닝 전 PT 모델이라 매 호출마다 48토큰을 끝까지 생성한 반면, `v0.3` / `E4B v0.1`은 파인튜닝 모델이라 자연 문장 끝(`<eos>`)에서 조기 종료(평균 ~22~24토큰)했다. 따라서 프리필 고정 비용 비중 차이로 E2B의 `tok/s` 특히 `B=4` 수치가 다소 유리하게 표시될 수 있다.

| 모델 / 양자화 | 파일 크기 | `CPU_Mapped` (호스트 mmap) | `CUDA0` 모델 | `CUDA0` KV (SWA+Global) | `CUDA0` Compute | **총 GPU VRAM 버퍼** | CUDA `B=1` (tok/s) | CUDA `B=4` 합산 (tok/s) |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Gemma 3 1B (`v0.3 Q5_K_M`) | 0.79 GiB | 306 MiB | 806 MiB | 52 MiB | 129 MiB | **0.96 GiB (986 MiB)** | 315.0 | 489.2 |
| Gemma 3 1B (`v0.3 Q8_0`) | 1.00 GiB | 306 MiB | 1,014 MiB | 52 MiB | 129 MiB | **1.17 GiB (1,194 MiB)** | 269.2 | 462.3 |
| **Gemma 4 E2B (`Q4_K_M`)** | 3.18 GiB | 2,153 MiB | 1,405 MiB | 36 MiB | 141 MiB | **1.54 GiB (1,582 MiB)** | 214.6 | 583.7 |
| **Gemma 4 E2B (`Q5_K_M + PLE Q4_0`)** | 2.80 GiB | 1,575 MiB | 1,597 MiB | 36 MiB | 141 MiB | **1.73 GiB (1,773 MiB)** | 200.8 | 576.3 |
| **Gemma 4 E2B (`Q5_K_M`)** | 3.37 GiB | 2,153 MiB | 1,597 MiB | 36 MiB | 141 MiB | **1.73 GiB (1,773 MiB)** | 200.3 | 571.9 |
| **Gemma 4 E2B (`Q6_K`)** | 3.57 GiB | 2,153 MiB | 1,800 MiB | 36 MiB | 141 MiB | **1.93 GiB (1,977 MiB)** | 188.1 | 556.8 |
| **Gemma 4 E2B (`Q8_0`)** | 4.61 GiB | 2,788 MiB | 2,323 MiB | 36 MiB | 141 MiB | **2.44 GiB (2,500 MiB)** | 165.3 | 506.3 |
| Gemma 3 4B (`v0.3 Q5_K_M`) | 2.64 GiB | 525 MiB | 2,692 MiB | 272 MiB | 129 MiB | **3.02 GiB (3,094 MiB)** | 144.6 | 252.0 |
| **Gemma 4 E4B (`v0.1 Q5_K_M`)** | 5.33 GiB | 2,730 MiB | 3,239 MiB | 112 MiB | 138 MiB | **3.41 GiB (3,489 MiB)** | 112.3 | 188.3 |
| **Gemma 4 E4B (`v0.1 Q6_K`)** | 5.75 GiB | 2,730 MiB | 3,666 MiB | 112 MiB | 138 MiB | **3.82 GiB (3,916 MiB)** | 101.5 | 174.4 |
| Gemma 3 4B (`v0.3 Q8_0`) | 3.85 GiB | 680 MiB | 3,933 MiB | 272 MiB | 129 MiB | **4.23 GiB (4,334 MiB)** | 111.0 | 209.4 |

### 4.3 Vulkan 실측 요약 (`GameSafe`, `SeqMax=4`)

- **Gemma 4 E2B (`Q5_K_M`)**: 총 GPU VRAM 버퍼 **1.72 GiB** (`1,762 MiB`), `B=1` **163.5 tok/s**, `B=4` **404.7 tok/s**
- **Gemma 4 E2B (`Q6_K`)**: 총 GPU VRAM 버퍼 **1.92 GiB** (`1,965 MiB`), `B=1` **159.1 tok/s**, `B=4` **404.6 tok/s**
- **Gemma 3 4B (`v0.3 Q5_K_M`)**: 총 GPU VRAM 버퍼 **3.02 GiB** (`3,094 MiB`), `B=1` **126.1 tok/s**, `B=4` **80.4 tok/s**
- **Gemma 4 E4B (`v0.1 Q6_K`)**: 총 GPU VRAM 버퍼 **3.82 GiB** (`3,907 MiB`), `B=1` **91.2 tok/s**, `B=4` **109.0 tok/s**

### 4.4 라인업 결정 결론

1. **`Anyder 1B / E2B / E4B` 3단계 구성 확정 권장**:
   - **Light (`1B`, Gemma 3 1B PT)**: GPU VRAM **~1.0–1.2 GiB**, 디스크 ~0.8–1.0 GiB (구형 4–6 GB GPU·내장 GPU·CPU 폴백용)
   - **Balanced (`E2B`, Gemma 4 E2B PT)**: GPU VRAM **~1.7–1.9 GiB** (`Q5_K_M` / `Q6_K`), 디스크 ~2.8–3.6 GiB — 기존 `Gemma 3 4B Q5_K_M` (`3.02 GiB`)보다 GPU VRAM을 **1.1–1.3 GiB 절약**하면서 추론 속도도 크게 빠름. 6–8 GB 주류 게이밍 GPU의 핵심 주력.
   - **Quality (`E4B`, Gemma 4 E4B PT)**: GPU VRAM **~3.4–3.8 GiB** (`Q5_K_M` / `Q6_K`), 디스크 ~5.3–5.8 GiB — `Gemma 3 4B Q8_0` (`4.23 GiB`)보다 GPU VRAM이 오히려 적음 (단, 디스크/호스트 RAM 여유는 추가 필요).
2. **`EstimatedMemoryGb` 표기 정밀화**: 현재 `AnyderModelProfiles`의 `6.8 GB`는 단순 파일 크기 기반 추정치였으나, 실측 기준 GPU VRAM과 호스트 RAM(mmap)이 분리되므로 UI 안내 시 GPU VRAM 요구량(예: E2B ~2.2 GB, E4B ~4.3 GB — CUDA/Vulkan 드라이버 컨텍스트 ~300–400 MiB 포함 기준)과 디스크 용량을 구분해 안내하는 것이 정확하다.
3. **E2B 파일 크기 최적화 검토**: `per_layer_token_embd`만 `q4_0`으로 양자화하면(`Q5_K_M-pleQ4_0`) GPU VRAM(1.73 GiB)·속도를 그대로 유지하면서 다운로드 크기를 `3.37 GiB → 2.80 GiB`로 `577 MiB` 줄일 수 있다. 실제 학습 완료 후 품질(6-게이트 + 8화계)에 손실이 없는지 검증해 채택 여부를 결정한다.

## 5. 향후 진행 순서

1. **E2B / 1B 학습 및 6-게이트 검증**: `anyder` 저장소 파이프라인으로 `Anyder E2B v0.1` (Gemma 4 E2B PT)과 `Anyder 1B v0.1` (Gemma 3 1B PT) 학습·양자화·품질 검증.
2. **앱 리팩터링 (Option A)**: `LocalModelProfile` 분리, `Papago` / `DeepL` / `Anyder` 3-엔진 전환, `v0.3` 임시 fallback 마이그레이션, GPU VRAM 실측치 반영.
3. **HF 배포 및 차기 릴리스**: `anyder-1b-v0.1` / `anyder-e2b-v0.1` / `anyder-e4b-v0.1` 게시 후 `IronworksTranslator` 릴리스 패키징 및 스모크 테스트.
