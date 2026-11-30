# MiLMMT 추론 최적화 Phase 3 구현·검증 보고서 (커스텀 CUDA Fused `lm_head` + Target Active-Row)

작성일: 2026-11-30
대상 저장소: `IronworksTranslator` (`net10.0-windows`, `LLamaSharp 0.27.0`, `llama.cpp` `3f7c29d318e317b63f54c558bc69803963d7d88c`)
검증 환경: Windows 11 x64, NVIDIA GeForce RTX 4080 SUPER (16 GiB VRAM, Ada `sm_89`), CUDA Toolkit 12.8 (`nvcc 12.8.93`), Visual Studio 2022 (`MSVC 19.44`)
이전 보고서:
- 설계 연구: `docs/agent-log/2026-11-29/2026-11-29-milmmt-inference-and-cuda-optimization-study.md`
- Phase 0~2 구현 보고서: `docs/agent-log/2026-11-30/2026-11-30-milmmt-phase0-to-2-implementation-report.md`

---

## 1. 안정성·패리티 게이트 결과 (최우선)

모든 정량·속도 비교에 앞서, 번들된 멀티아키텍처 생산용 CUDA 팩(`NativeRuntimePacks/runtimes/win-x64/native/milmmt-cuda`) 및 Vulkan 폴백 팩(`milmmt-vulkan`)을 대상으로 **Step 0 고정 디코딩 계약**(`temperature=0.0, top_k=1, repeat_penalty=1.0, frequency_penalty=0.30, penalty_last_n=16`)에서 **12개 시나리오 × 153건 = 총 1,836건**을 전수 검증했다.

### 1.1 안정성 실패 집계 (총 1,836건)

| 시나리오 | 백엔드 | 모드 | fastDecodeEnabled | 평가 건수 | 빈 출력 | 태그 누수 | 반복 루프 | 제어문자 누수 | 합계 실패 |
|---|---|---|---:|---:|---:|---:|---:|---:|---:|
| `1B Q8_0` P2 | CUDA | `phase2` | `false` | 153 | 0 | 0 | 0 | 0 | **0 / 153** |
| `1B Q8_0` P3A | CUDA | `phase3_full` | `true` | 153 | 0 | 0 | 0 | 0 | **0 / 153** |
| `1B Q8_0` P3B | CUDA | `phase3_active` | `true` | 153 | 0 | 0 | 0 | 0 | **0 / 153** |
| `1B Q5_K_M` P2 | CUDA | `phase2` | `false` | 153 | 0 | 0 | 0 | 0 | **0 / 153** |
| `1B Q5_K_M` P3A | CUDA | `phase3_full` | `true` | 153 | 0 | 0 | 0 | 0 | **0 / 153** |
| `1B Q5_K_M` P3B | CUDA | `phase3_active` | `true` | 153 | 0 | 0 | 0 | 0 | **0 / 153** |
| `4B Q5_K_M` P2 | CUDA | `phase2` | `false` | 153 | 0 | 0 | 0 | 0 | **0 / 153** |
| `4B Q5_K_M` P3A | CUDA | `phase3_full` | `true` | 153 | 0 | 0 | 0 | 0 | **0 / 153** |
| `4B Q5_K_M` P3B | CUDA | `phase3_active` | `true` | 153 | 0 | 0 | 0 | 0 | **0 / 153** |
| `4B Q8_0` P2 | CUDA | `phase2` | `false` | 153 | 0 | 0 | 0 | 0 | **0 / 153** |
| `4B Q8_0` P3B | CUDA | `phase3_active` | `true` | 153 | 0 | 0 | 0 | 0 | **0 / 153** |
| `1B Q8_0` Vulkan 폴백 | Vulkan | `phase3_active` | `false` | 153 | 0 | 0 | 0 | 0 | **0 / 153** |
| **합계** | — | — | — | **1,836** | **0** | **0** | **0** | **0** | **0 / 1,836** |

### 1.2 출력 완전 일치율 (Exact Character-for-Character Parity)

| 비교 쌍 | 일치 건수 / 전체 | 일치율 | 비고 |
|---|---:|---:|---|
| `1B Q8_0`: P2 vs P3A (Fused Full-Vocab) | **153 / 153** | 100.0% | CUDA 커널 단독 검증 |
| `1B Q8_0`: P2 vs P3B (Fused + Active-Row) | **153 / 153** | 100.0% | 타깃 언어별 행 축소 포함 |
| `1B Q5_K_M`: P2 vs P3A (Fused Full-Vocab) | **153 / 153** | 100.0% | `token_embd` `Q8_0` |
| `1B Q5_K_M`: P2 vs P3B (Fused + Active-Row) | **153 / 153** | 100.0% | |
| `4B Q5_K_M`: P2 vs P3A (Fused Full-Vocab) | **153 / 153** | 100.0% | `token_embd` `Q6_K`, 패딩 `ne[1]=262208` |
| `4B Q5_K_M`: P2 vs P3B (Fused + Active-Row) | **153 / 153** | 100.0% | `々`/반각 가타카나 수정 반영 후 전수 일치 |
| `4B Q8_0`: P2 vs P3B (Fused + Active-Row) | **153 / 153** | 100.0% | `token_embd` `Q8_0` |
| `1B Q8_0` Vulkan: Phase 2 vs Phase 3 코드 | **153 / 153** | 100.0% | CUDA export 부재 시 무중단 폴백 검증 |

### 1.3 검증 중 발견·해결한 1건의 Active-Row 경계 결함

1차 `4B Q5_K_M P3B` 패리티 검증에서 일본어 타깃 1건(`152 / 153`)이 CJK 반복 부호 `々`(`U+3005`)를 누락해 다른 한자로 대체되는 불일치가 발견됐다.
- **원인**: `U+3005`는 유니코드 범주상 `ModifierLetter`라 `char.IsLetter('々') == true`에 걸려 공용 구두점/숫자 집합에서 제외됐고, 동시에 `isCjk` 범위(`U+4E00..U+9FFF`)에도 포함되지 않아 `JapaneseRows`에서 탈락했다.
- **전수 감사 및 수정**: 262,144개 전체 Gemma 3 어휘를 전수 감사해 동일 경계에 놓인 **69개 토큰**(`々` `U+3005`, `〆`/`〇` `U+3006..U+3007`, `U+3031..U+303F` CJK 반복·기호, `U+FF66..U+FF9F` 반각 가타카나)을 식별했다. `MiLMMTActiveVocabSets.ClassifyPiece`에서 이 범위를 `isCjk`/`isKana`에 포함하고 `isPunctSym`에서 제외하여 `JapaneseRows`에만 정확히 매핑되도록 수정했다(`KoreanRows`·`LatinRows` 오염 없음).
- **재검증**: 단위 테스트(`MiLMMTTranslatorTests`)에 회귀 케이스를 추가하고, `4B Q5_K_M P3B` 재실행에서 **153 / 153 (100.0%) 완전 일치**를 확인했다.

---

## 2. 구현 요약

### 2.1 네이티브 CUDA 커널 및 `llama.cpp` 통합

기반 커밋 `3f7c29d318e317b63f54c558bc69803963d7d88c` + 기존 Q5_K_M 최소 패치 위에 통합 Phase 3 패치(`llamasharp-0.27-milmmt-cuda-phase3.patch`, SHA-256 `2deecfc605508cc4997de12e04c15948779d584fe5046204cedfe23bc5b5eb0d`)를 적용했다.

1. **Fused GPU `lm_head` + Short-Window Frequency Penalty + Greedy Argmax (`ggml/src/ggml-cuda/milmmt-lmhead-sample.cu`)**
   - 기존 경로는 매 토큰마다 `262,144 × float32`(= 1.05 MiB) 로짓을 VRAM에 기록하고 PCIe로 호스트 RAM에 복사한 뒤 CPU에서 262,144개 로짓을 선형 스캔했다.
   - 새 커널은 `result_norm` 히든 벡터(`n_embd` float)를 공유 메모리에서 한 번 `Q8_1`로 양자화한 뒤, **Stage 1**(최대 512 블록, `NWARPS=8` grid-stride)에서 활성 행(`active_rows` 또는 전체 어휘)만 GEMV dot-product를 계산하고, 레지스터/상수 메모리의 단기 빈도 페널티 테이블(최대 32개 고유 토큰)을 즉시 차감한 뒤 워프·블록 단위 결정적 타이브레이킹(동점 시 낮은 토큰 ID 우선) argmax를 수행한다.
   - **Stage 2**(단일 블록 리덕션)에서 최종 승자 토큰 ID 1개(`int32`, **4바이트**)만 핀드 호스트 메모리로 D2H 복사한다.
   - 지원 가중치 타입: `Q8_0`, `Q6_K`, `Q5_K`, `Q4_K`, `Q5_0`, `Q5_1`. 특히 `4B Q5_K_M`의 `token_embd.weight` 타입인 `Q6_K`는 `qi / vdr = 64 > WARP_SIZE(32)`이므로 `sub_iters = threads_per_block_x / WARP_SIZE` 루프로 정확히 처리했다.
2. **조건부 `lm_head` 그래프 스킵 (`src/models/gemma3.cpp`, `src/llama-graph.h`, `src/llama-context.cpp`, `include/llama.h`)**
   - `llama_milmmt_enable_fast_decode`, `llama_milmmt_set_active_vocab`, `llama_milmmt_sample_greedy_freq_penalty` 3개 옵트인 C ABI 함수를 `llama.dll`에 노출했다(기존 `LLamaSharp 0.27.0` ABI와 100% 호환).
   - `params.skip_lm_head` 활성화 및 `f_final_logit_softcapping == 0.0f` 조건에서만 `gemma3.cpp`의 `build_lora_mm(model.output, cur)`를 생략하고, 최종 정규화 텐서 `res->t_embd`(`result_norm`)를 GPU에 유지한 채 동일 CUDA 스트림에서 커스텀 커널을 즉시 실행한다.
   - `4B` GGUF의 패딩된 출력 행 수(`weight->ne[1] = 262208`, `vocab.n_tokens() = 262144`)를 고려해 네이티브 샘플러가 `min(n_vocab, weight->ne[1])` 범위로 엄격히 클램프한다.
3. **엔진 격리 (`ggml/src/ggml-cuda/ggml-cuda.cu`)**
   - `ggml_backend_cuda_reg_get_proc_address`를 통해 4개 CUDA 백엔드 프로시저를 노출하므로, `milmmt-vulkan`이나 CPU 백엔드에는 영향이 없고 `llama.dll`이 해당 export를 못 찾으면 자동으로 Phase 2 경로로 폴백한다.

### 2.2 C# 관리 코드 통합

- `src/IronworksTranslator/Utils/Translator/MiLMMTActiveVocab.cs` (신규)
  - `MiLMMTFrequencyPenaltyWindow`: 16-토큰 순환 버퍼 기반 제로-할당 빈도 집계(`int[] penaltyIds`, `int[] penaltyCounts`).
  - `MiLMMTActiveVocabSets`: 모델 로드 시 1회(약 65 ms) 262,144개 어휘를 분류해 타깃 언어별 활성 행 집합을 생성한다.
    - **한국어 (`KoreanRows`)**: **30,218행 (11.5%, `lm_head` 읽기량 -88.5%)** — 특수 토큰 + 구두점/숫자/공백 + 한글 + ASCII 영문
    - **일본어 (`JapaneseRows`)**: **49,677행 (19.0%, `lm_head` 읽기량 -81.0%)** — 특수 토큰 + 구두점/숫자/공백 + 가나(반각 포함) + 한자/`々`/`〆`/`〇` + ASCII 영문
    - **영어·독일어·프랑스어 (`LatinRows`)**: **160,108행 (61.1%, `lm_head` 읽기량 -38.9%)** — 특수 토큰 + 구두점/숫자/공백 + 라틴/확장 라틴 문자
    - 원문 프롬프트에 포함된 비타깃 스크립트 토큰(고유명사 복사 등)을 동적으로 합집합 업로드하되, 동일 집합은 GPU 측 업로드 캐시로 재전송을 생략한다.
- `src/IronworksTranslator/Utils/Translator/MiLMMTInferenceSession.cs`
  - `GetModuleHandleW("llama.dll")` + `NativeLibrary.TryGetExport`로 3개 옵트인 함수를 바인딩(`unsafe` 블록 불필요).
  - `IsFastDecodeEnabled`가 참일 때 `Decode` 직후 커스텀 GPU 샘플러를 호출하고, 비활성(Vulkan/CPU 등)이면 기존 Phase 2 `SafeLLamaSamplerChainHandle` 경로를 그대로 사용한다.
- `src/IronworksTranslator/Utils/Translator/MiLMMTTranslator.cs`
  - `activeSession.Infer(prompt, maxTokens, timeout.Token, targetLanguage)`로 타깃 언어 코드를 전달한다.

---

## 3. 유휴 장비 153건 최종 벤치마크 (번들된 멀티아키텍처 CUDA 팩)

동일 153건 평가셋(한/일/영/독/불 다국어 + FFXIV 채팅·대사 혼합, 첫 1건 워밍업 제외 p50/p95 집계)에서 `Release` 빌드와 실제 배포용 `NativeRuntimePacks/runtimes/win-x64/native/milmmt-cuda/llama.dll`로 측정한 결과다.

### 3.1 단계별 누적 속도 비교 (`P0` → `P2` → `P3A` → `P3B`, CUDA RTX 4080 SUPER)

| 모델 | 단계 | 총 소요 시간 (153건) | p50 지연 | p95 지연 | 세션 초기화 | P2 대비 배속 | P0 대비 배속 |
|---|---|---:|---:|---:|---:|---:|---:|
| **`1B Q8_0`** | P0 Baseline (`StatelessExecutor`) | 11,008.6 ms | 61.2 ms | 81.8 ms | — | — | 1.00× |
| `1B Q8_0` | P2 (Persistent + Prefix KV + SWA) | 8,054.2 ms | 52.2 ms | 71.2 ms | 11.9 ms | 1.00× | 1.37× |
| `1B Q8_0` | P3A (Fused Full-Vocab CUDA) | 7,069.5 ms | 45.6 ms | 62.4 ms | 13.6 ms | 1.14× | 1.56× |
| **`1B Q8_0`** | **P3B (Fused + Active-Row CUDA)** | **6,103.0 ms** | **38.7 ms** | **53.4 ms** | 79.1 ms | **1.32×** | **1.80×** |
| **`1B Q5_K_M`** | P2 | 7,159.1 ms | 44.7 ms | 64.5 ms | 11.4 ms | 1.00× | — |
| `1B Q5_K_M` | P3A (Fused Full-Vocab CUDA) | 6,154.6 ms | 38.3 ms | 54.2 ms | 12.8 ms | 1.16× | — |
| **`1B Q5_K_M`** | **P3B (Fused + Active-Row CUDA)** | **5,288.2 ms** | **32.6 ms** | **46.9 ms** | 78.4 ms | **1.35×** | — |
| **`4B Q5_K_M`** | P0 Baseline (`StatelessExecutor`) | 19,576.7 ms | 115.4 ms | 145.8 ms | — | — | 1.00× |
| `4B Q5_K_M` | P2 (Persistent + Prefix KV + SWA) | 13,979.6 ms | 93.6 ms | 126.2 ms | 16.2 ms | 1.00× | 1.40× |
| `4B Q5_K_M` | P3A (Fused Full-Vocab CUDA) | 13,158.6 ms | 87.4 ms | 116.4 ms | 17.5 ms | 1.06× | 1.49× |
| **`4B Q5_K_M`** | **P3B (Fused + Active-Row CUDA)** | **11,617.4 ms** | **77.4 ms** | **104.0 ms** | 82.3 ms | **1.20×** | **1.69×** |
| **`4B Q8_0`** | P2 | 17,549.1 ms | 115.0 ms | 158.7 ms | 16.4 ms | 1.00× | — |
| **`4B Q8_0`** | **P3B (Fused + Active-Row CUDA)** | **14,828.5 ms** | **97.2 ms** | **131.9 ms** | 86.4 ms | **1.18×** | — |

- **`1B Q5_K_M` + P3B**는 문장당 p50 **32.6 ms** (p95 **46.9 ms**), **`1B Q8_0` + P3B**는 p50 **38.7 ms** (P0 대비 **1.80×**, P2 대비 **1.32×**)에 도달했다.
- **`4B Q5_K_M` + P3B**는 문장당 p50 **77.4 ms** (P0 대비 **1.69×**, P2 대비 **1.20×**)로 4B 모델도 100 ms 이하 체감 실시간 응답대에 안착했다.
- 세션 초기화 시 Active-Row 분류 비용(+65~70 ms)은 모델 로드당 1회만 발생하며 4~5문장 번역으로 즉시 상쇄된다.

### 3.2 타깃 언어별 평균 지연 단축 (워밍업 1건 제외)

| 모델 | 타깃 언어 그룹 | 활성 행 비율 | 건수 | P2 평균 | P3B 평균 | P2 대비 배속 |
|---|---|---:|---:|---:|---:|---:|
| `1B Q8_0` | 한국어 (`KO`) | 11.5% | 146 | 52.6 ms | **39.7 ms** | **1.32×** |
| `1B Q8_0` | 일본어 (`JA`) | 19.0% | 3 | 45.5 ms | **35.0 ms** | **1.30×** |
| `1B Q8_0` | 영·독·불 (`EN/DE/FR`) | 61.1% | 3 | 55.6 ms | **45.9 ms** | **1.21×** |
| `1B Q5_K_M` | 한국어 (`KO`) | 11.5% | 146 | 46.6 ms | **34.3 ms** | **1.36×** |
| `1B Q5_K_M` | 일본어 (`JA`) | 19.0% | 3 | 41.6 ms | **30.7 ms** | **1.36×** |
| `1B Q5_K_M` | 영·독·불 (`EN/DE/FR`) | 61.1% | 3 | 50.2 ms | **39.9 ms** | **1.26×** |
| `4B Q5_K_M` | 한국어 (`KO`) | 11.5% | 146 | 91.5 ms | **75.9 ms** | **1.21×** |
| `4B Q5_K_M` | 일본어 (`JA`) | 19.0% | 3 | 72.1 ms | **59.8 ms** | **1.21×** |
| `4B Q5_K_M` | 영·독·불 (`EN/DE/FR`) | 61.1% | 3 | 99.5 ms | **89.5 ms** | **1.11×** |
| `4B Q8_0` | 한국어 (`KO`) | 11.5% | 146 | 114.9 ms | **97.0 ms** | **1.18×** |
| `4B Q8_0` | 일본어 (`JA`) | 19.0% | 3 | 92.3 ms | **76.6 ms** | **1.21×** |
| `4B Q8_0` | 영·독·불 (`EN/DE/FR`) | 61.1% | 3 | 125.6 ms | **112.6 ms** | **1.12×** |

### 3.3 Vulkan 백엔드 무중단 폴백 확인

- `milmmt-vulkan/llama.dll`로 `--mode phase3_active` 실행 시 `fastDecodeEnabled: false`로 안전하게 폴백하며, p50 **46.7 ms** / p95 **69.5 ms**, Phase 2 Vulkan 기준 출력과 **153 / 153 (100.0%) 완전 일치**를 확인했다.

---

## 4. 배포 번들 무결성·네이티브 프로브·테스트 검증

### 4.1 멀티아키텍처 생산용 CUDA 팩 감사

- 아키텍처 스펙: `61-real;75-real;86-real;89-real;120a-real;120-virtual` (`-PreserveGeneric12x` 유지)
- `cuobjdump` fatbin 감사: **PASS** — 5개 네이티브 SASS 타깃(`sm_61`, `sm_75`, `sm_86`, `sm_89`, `sm_120a`) 및 `sm_120` forward PTX 모두 `count = 62`(기존 61 + 신규 `milmmt-lmhead-sample.cu` 1).
- `dumpbin` 의존성 감사: **PASS** (`driver-only`) — `nvcuda.dll` + 표준 MSVC/UCRT 런타임만 링크되며 `cublas64_12.dll`, `cublaslt64_12.dll`, `cudart64_12.dll` 의존성 **0건**.
- 바이너리 크기 변화: `ggml-cuda.dll` `31,887,360` → `32,044,032` bytes (**+156.7 KB**), `llama.dll` `2,053,632` → `2,062,336` bytes (**+8.7 KB**).
- `NativeRuntimePacks/Verify-IronworksTranslator-MiLMMT-RuntimePacks.ps1 -BundlePath .\NativeRuntimePacks -RequireRuntimePrerequisites`: **`integrityVerified: true`**, CUDA·Vulkan 양쪽 모두 `runtimePrerequisitesReady: true`.

### 4.2 빌드·네이티브 프로브·단위 테스트

- `dotnet build src\IronworksTranslator\IronworksTranslator.csproj -c Release --no-restore`: **성공 (경고 0, 오류 0)**, 출력 디렉터리의 `llama.dll` / `ggml-cuda.dll` SHA-256 일치 확인.
- `IronworksMiLMMTNativeProbe.exe --backend cuda`: **종료 코드 0**, `nativeBackendBufferTypes: ["CUDA0", "CPU"]`.
- `IronworksMiLMMTNativeProbe.exe --backend vulkan`: **종료 코드 0**, `nativeBackendBufferTypes: ["Vulkan0", "Vulkan1", "CPU"]`.
- `dotnet test tests\IronworksTranslator.Tests\IronworksTranslator.Tests.csproj -c Debug --no-restore`: **380 passed, 0 failed, 7 skipped** (신규 `MiLMMTFrequencyPenaltyWindow` 및 `MiLMMTActiveVocabSets.ClassifyPiece` 회귀 테스트 포함).

---

## 5. 다음 단계 후보 (Phase 4)

현재 단일 문장 지연은 `1B Q5_K_M` **32.6 ms**, `1B Q8_0` **38.7 ms**, `4B Q5_K_M` **77.4 ms**까지 단축되어 일반 채팅·NPC 대사에서는 충분한 여유를 확보했다. 추가 최적화가 필요할 경우 다음 옵션을 검토할 수 있다.

1. **Phase 4A — 다중 메시지 마이크로배칭 (`n_seq_max=2~4`)**: 레이드·대도시 버스트 채팅처럼 대기 큐에 2~4건이 동시에 쌓였을 때만 단일 `llama_decode` 배치로 묶어 처리해 처리량(msg/s)을 1.5~2.5× 확장(단일 요청 지연 패널티 0).
2. **Phase 4B — Vulkan 경로 동일 최적화 여부 검토**: 현재 Vulkan은 `fastDecodeEnabled=false`로 안정 폴백 중이다. Vulkan 사용자 비중과 shader 유지보수 비용을 고려해 별도 결정.
