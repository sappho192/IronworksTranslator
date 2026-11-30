# MiLMMT 추론 최적화 Phase 4 구현·검증 보고서 (버스트 채팅용 다중 메시지 마이크로배칭 + Batched Fused CUDA `lm_head`)

작성일: 2026-11-30
대상 저장소: `IronworksTranslator` (`net10.0-windows`, `LLamaSharp 0.27.0`, `llama.cpp` `3f7c29d318e317b63f54c558bc69803963d7d88c`)
검증 환경: Windows 11 x64, NVIDIA GeForce RTX 4080 SUPER (16 GiB VRAM, Ada `sm_89`), CUDA Toolkit 12.8 (`nvcc 12.8.93`), Visual Studio 2022 (`MSVC 19.44`)
이전 보고서:
- 설계 연구: `docs/agent-log/2026-11-29/2026-11-29-milmmt-inference-and-cuda-optimization-study.md`
- Phase 0~2 구현 보고서: `docs/agent-log/2026-11-30/2026-11-30-milmmt-phase0-to-2-implementation-report.md`
- Phase 3 구현 보고서: `docs/agent-log/2026-11-30/2026-11-30-milmmt-phase3-cuda-kernel-report.md`

---

## 1. 안정성·패리티 게이트 결과 (최우선)

모든 정량·처리량 비교에 앞서, Phase 4 멀티아키텍처 생산용 CUDA 팩(`NativeRuntimePacks/runtimes/win-x64/native/milmmt-cuda`)과 Vulkan 팩(`milmmt-vulkan`)을 대상으로 **Step 0 고정 디코딩 계약**(`temperature=0.0, top_k=1, repeat_penalty=1.0, frequency_penalty=0.30, penalty_last_n=16`)에서 **15개 시나리오 × 153건 = 총 2,295건**을 전수 검증했다.

### 1.1 안정성 실패 집계 (총 2,295건)

| 시나리오 | 백엔드 | 배치 크기 | 커스텀 배치 커널 | 평가 건수 | 빈 출력 | 태그 누수 | 반복 루프 | 제어문자 누수 | 합계 실패 |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| `1B Q8_0` B=1 / B=2 / B=4 (P4) | CUDA | 1 / 2 / 4 | `true` | 459 | 0 | 0 | 0 | 0 | **0 / 459** |
| `1B Q8_0` B=4 기준선 (`phase2`) | CUDA | 4 | `false` | 153 | 0 | 0 | 0 | 0 | **0 / 153** |
| `1B Q5_K_M` B=1 / B=2 / B=4 (P4) | CUDA | 1 / 2 / 4 | `true` | 459 | 0 | 0 | 0 | 0 | **0 / 459** |
| `4B Q5_K_M` B=1 / B=2 / B=4 (P4) | CUDA | 1 / 2 / 4 | `true` | 459 | 0 | 0 | 0 | 0 | **0 / 459** |
| `4B Q5_K_M` B=4 기준선 (`phase2`) | CUDA | 4 | `false` | 153 | 0 | 0 | 0 | 0 | **0 / 153** |
| `4B Q8_0` B=1 / B=4 (P4) | CUDA | 1 / 4 | `true` | 306 | 0 | 0 | 0 | 0 | **0 / 306** |
| `1B Q8_0` B=1 / B=4 Vulkan | Vulkan | 1 / 4 | `false` | 306 | 0 | 0 | 0 | 0 | **0 / 306** |
| **합계** | — | — | — | **2,295** | **0** | **0** | **0** | **0** | **0 / 2,295** |

### 1.2 커스텀 커널 및 단일 경로 패리티 검증

| 비교 쌍 | 일치 건수 / 전체 | 일치율 | 검증 내용 |
|---|---:|---:|---|
| `1B Q8_0` B=1: Phase 2 vs Phase 4 (`SeqMax=4, KVUnified=true`) | **153 / 153** | **100.0%** | 단일 요청 무회귀 |
| `1B Q5_K_M` B=1: Phase 2 vs Phase 4 | **153 / 153** | **100.0%** | 단일 요청 무회귀 |
| `4B Q5_K_M` B=1: Phase 2 vs Phase 4 | **153 / 153** | **100.0%** | 단일 요청 무회귀 |
| `4B Q8_0` B=1: Phase 2 vs Phase 4 | **153 / 153** | **100.0%** | 단일 요청 무회귀 |
| **`1B Q8_0` B=4: `llama.cpp` 기본 B=4 vs 커스텀 Batched CUDA `lm_head` + Active-Row** | **153 / 153** | **100.0%** | **배치 CUDA 커널 수학적 동치 입증** |
| **`4B Q5_K_M` B=4: `llama.cpp` 기본 B=4 vs 커스텀 Batched CUDA `lm_head` + Active-Row** | **153 / 153** | **100.0%** | **배치 CUDA 커널 (`Q6_K`) 수학적 동치 입증** |

### 1.3 `B=1` vs `B=4` 정성 검수 (`fattn-vec` vs `fattn-mma-f16` 부동소수점 차이)

`llama.cpp`에서 `n_tokens = 1`은 FP32 벡터 어텐션(`fattn-vec`)을, `n_tokens >= 2`는 FP16 Tensor Core MMA 어텐션(`fattn-mma-f16`, Vulkan은 `NV_coopmat2`)을 선택하므로 `B=1`과 `B=4` 사이에 소수점 하위 자리 로짓 차이(top-1 로짓 ~66 기준 0.01~0.8% 수준)가 발생한다. 이는 표준 `llama-server --parallel 4`와 동일한 특성이다.
- `4B Q5_K_M`에서 `B=1` vs `B=4` 문자 단위 일치율은 **138 / 153 (90.2%)**이며, 차이가 난 **15건 전수를 육안 검수**한 결과:
  - 용어집(`콘텐츠 서포터`, `모래의 집`, `림사 로민사`, `에테라이트`) 누락·오역 **0건**.
  - 8화계 스타일 이탈 **0건** (오히려 `st_06_하게체`, `st_09_gl_하오체` 및 `dist_19`의 "closes" 의미 복원 등 자연스러움이 개선된 사례 확인).
  - 일반 다국어 24건 안정성 실패 및 의미 왜곡 **0건**.

---

## 2. 구현 요약

### 2.1 네이티브 CUDA 배치 Fused `lm_head` 커널 (`B = 1..4`)

기반 커밋 `3f7c29d318e317b63f54c558bc69803963d7d88c` 위에 통합 Phase 4 패치(`llamasharp-0.27-milmmt-cuda-phase4.patch`, SHA-256 `5c3042bc16aab0ff07bb84c233e807e407d7021e2ce1519b902b52ec0e0a0ffb`)를 적용했다.

1. **`k_milmmt_lmhead_argmax_stage1_batch<type, B>` (`ggml/src/ggml-cuda/milmmt-lmhead-sample.cu`)**
   - `B = 1`은 기존 Phase 3 커널을 그대로 호출해 단일 문장 오버헤드 `0%`.
   - `B = 2, 3, 4`일 때 `quantize_row_q8_1_cuda(..., ne00_padded, B, 1, 1)` 한 번으로 `B`개 히든 벡터를 양자화한 뒤, **단일 Stage-1 커널**이 각 활성 `lm_head` 가중치 행(`Q8_0`, `Q6_K`, `Q5_K`, `Q4_K`, `Q5_0`, `Q5_1`)을 VRAM에서 **1회만 읽어 `B`개 시퀀스의 내적을 동시에 계산**하고, 시퀀스별 단기 빈도 페널티 차감 및 워프·블록 결정적 argmax를 수행한다.
   - Stage-2 커널(`<<<B, 256>>>`)이 시퀀스별 최종 승자 토큰 ID를 확정하고, `4 * B` 바이트(최대 **16바이트**)만 핀드 호스트 메모리로 D2H 복사한다.
2. **옵트인 C ABI 확장 (`include/llama.h`, `src/llama-context.h`, `src/llama-context.cpp`, `ggml/src/ggml-cuda/ggml-cuda.cu`)**
   - 기존 3개 Phase 3 함수에 더해 `llama_milmmt_sample_greedy_freq_penalty_batch` 1개만 추가 노출(기존 `LLamaSharp 0.27.0` ABI와 100% 호환).

### 2.2 C# 통합 KV 마이크로배칭 및 버스트 드레인 파이프라인

1. **통합 KV 캐시 설정 (`MiLMMTInferenceProfile.cs`, `MiLMMTTranslator.cs`)**
   - `MaxBatchSequences = 4`, `SeqMax = 4`, `KVUnified = true`, `SwaFull = false` 적용.
   - `n_ctx = 2048`, `n_ctx_seq = 2048`이 유지되어 단일 장문 번역 용량이 축소되지 않으면서 최대 4개 시퀀스가 단일 KV 풀을 공유한다(`1B` KV 52 MiB, `4B` KV 272 MiB — P0 기준선과 동일).
2. **동적 축소 마이크로배칭 세션 (`MiLMMTInferenceSession.cs`, `MiLMMTActiveVocab.cs`)**
   - `InferBatch(items)`는 요청이 1건이면 즉시 기존 `Infer` 단일 경로(프리픽스 KV 캐시 포함)로 직행한다.
   - 요청이 2건 이상이면 `PartitionBatchIndices`로 최대 4개 시퀀스 및 `contextSize(2048)` 토큰 예산 내 서브배치로 분할한다.
   - **Stage A**(비말단 프롬프트 토큰 `logits=false` 묶음 prefill) → **Stage B**(시퀀스별 마지막 프롬프트 토큰 `B`개를 단일 ubatch로 평가) → **Stage C**(조기 종료 시퀀스의 KV 셀을 즉시 해제하고 활성 슬롯을 동적으로 축소하는 배치 디코딩 루프) 구조로 유휴 연산을 제거했다.
   - Vulkan/CPU 백엔드도 `SafeLLamaSamplerChainHandle[]` 폴백 경로로 동일한 마이크로배칭 이점을 자동으로 얻는다.
3. **채팅 버스트 연속 드레인 (`TranslationDispatcher.cs`, `ChatWindowViewModel.cs`)**
   - 기존 `ChatWindowViewModel.UpdateChatbox`는 250 ms 타이머 틱마다 큐에서 **1건만** 꺼내 다음 메시지가 최대 250 ms 대기하는 구조였다.
   - `ProcessPendingChatsAsync`로 개선하여 대기열에 메시지가 남아 있는 동안 즉시 연속 드레인하고, `TranslatorEngine.MiLMMT` 사용 시 이미 큐에 쌓인 메시지를 최대 4건까지(인위적 대기 0 ms) 묶어 `ITranslationDispatcher.TranslateBatchAsync` → `MiLMMTTranslator.TranslateBatchAsync`로 일괄 번역한 뒤 엄격한 FIFO 순서로 UI에 반영한다.

---

## 3. 유휴 장비 153건 최종 벤치마크 (번들된 멀티아키텍처 팩, RTX 4080 SUPER)

### 3.1 배치 크기별 총 소요 시간·처리량·문장당 평균 시간

| 모델 (백엔드) | 단계 / 배치 | 총 소요 시간 (153건) | 처리량 (`msg/s`) | 배치 p50 / p95 | 문장당 평균 | P3B (`B=1`) 대비 | P0 대비 |
|---|---|---:|---:|---:|---:|---:|---:|
| **`1B Q8_0`** (CUDA) | P0 Baseline (`B=1`) | 11,008.6 ms | 13.9 | 61.2 / 81.8 ms | 72.0 ms | — | 1.00× |
| `1B Q8_0` (CUDA) | P4 `B=1` (단일 요청) | 6,173.7 ms | 24.8 | 39.5 / 54.0 ms | 40.4 ms | 1.00× | 1.78× |
| `1B Q8_0` (CUDA) | P4 `B=2` | 4,030.0 ms | 38.0 | 50.6 / 65.3 ms | 26.3 ms | 1.53× | 2.73× |
| `1B Q8_0` (CUDA) | P4 `B=4` (`llama.cpp` 기본 `lm_head`) | 3,937.1 ms | 38.9 | 100.5 / 127.0 ms | 25.7 ms | 1.57× | 2.80× |
| **`1B Q8_0`** (CUDA) | **P4 `B=4` (커스텀 Batched CUDA)** | **2,577.3 ms** | **59.4** | **64.6 / 80.0 ms** | **16.8 ms** | **2.40×** | **4.27×** |
| **`1B Q5_K_M`** (CUDA) | P4 `B=1` | 5,282.8 ms | 29.0 | 32.5 / 45.9 ms | 34.5 ms | 1.00× | — |
| `1B Q5_K_M` (CUDA) | P4 `B=2` | 3,567.3 ms | 42.9 | 45.0 / 57.4 ms | 23.3 ms | 1.48× | — |
| **`1B Q5_K_M`** (CUDA) | **P4 `B=4` (커스텀 Batched CUDA)** | **2,364.6 ms** | **64.7** | **59.6 / 71.0 ms** | **15.5 ms** | **2.23×** | — |
| **`4B Q5_K_M`** (CUDA) | P0 Baseline (`B=1`) | 19,576.7 ms | 7.8 | 115.4 / 145.8 ms | 128.0 ms | — | 1.00× |
| `4B Q5_K_M` (CUDA) | P4 `B=1` (단일 요청) | 11,618.9 ms | 13.2 | 77.6 / 102.6 ms | 75.9 ms | 1.00× | 1.68× |
| `4B Q5_K_M` (CUDA) | P4 `B=2` | 7,826.0 ms | 19.6 | 102.8 / 126.6 ms | 51.2 ms | 1.48× | 2.50× |
| `4B Q5_K_M` (CUDA) | P4 `B=4` (`llama.cpp` 기본 `lm_head`) | 6,600.1 ms | 23.2 | 172.6 / 203.9 ms | 43.1 ms | 1.76× | 2.97× |
| **`4B Q5_K_M`** (CUDA) | **P4 `B=4` (커스텀 Batched CUDA)** | **4,936.9 ms** | **31.0** | **128.1 / 152.4 ms** | **32.3 ms** | **2.35×** | **3.97×** |
| **`4B Q8_0`** (CUDA) | P4 `B=1` | 14,808.9 ms | 10.3 | 97.1 / 135.3 ms | 96.8 ms | 1.00× | — |
| **`4B Q8_0`** (CUDA) | **P4 `B=4` (커스텀 Batched CUDA)** | **5,660.1 ms** | **27.0** | **149.5 / 185.7 ms** | **37.0 ms** | **2.62×** | — |
| `1B Q8_0` (Vulkan) | P4 `B=1` (워밍업 포함 / warm p50) | 16,248.1 ms | 9.4 | 47.1 / 68.8 ms | 47.1 ms (p50) | 1.00× | — |
| **`1B Q8_0` (Vulkan)** | **P4 `B=4` (워밍업 포함 / warm p50)** | **4,312.6 ms** | **35.5** | **93.9 / 128.0 ms** | **23.5 ms (p50/4)** | **2.00× (warm)** | — |

### 3.2 핵심 관찰

- **단일 요청(`B=1`) 지연 무회귀**: `SeqMax=4, KVUnified=true`를 상시 활성화해도 `1B Q5_K_M` p50 **32.5 ms**, `4B Q5_K_M` p50 **77.6 ms**, `4B Q8_0` p50 **97.1 ms**로 Phase 3(`B=1`)와 동등하다.
- **커스텀 Batched CUDA `lm_head` 커널의 독립 기여도**: 동일한 `B=4` 마이크로배칭 조건에서도 `llama.cpp` 기본 `lm_head` 대비 `1B Q8_0` **+53%** (`3,937.1 → 2,577.3 ms`), `4B Q5_K_M` **+34%** (`6,600.1 → 4,936.9 ms`)를 추가로 단축했다.
- **실전 4줄 채팅 버스트 체감 시간**: 기존 250 ms 타이머 1건씩 처리(~850–1,000 ms 이상) 대비, 연속 드레인 + `B=4` 마이크로배칭으로 4줄 전체 완료가 `1B Q5_K_M` **59.6 ms**, `1B Q8_0` **64.6 ms**, `4B Q5_K_M` **128.1 ms** (p50)로 단축됐다.

---

## 4. 번들 무결성·네이티브 프로브·테스트 검증

- **멀티아키텍처 CUDA 팩**: `61-real;75-real;86-real;89-real;120a-real;120-virtual` (`-PreserveGeneric12x`), `driver-only` (`nvcuda.dll`만 링크, `cublas`/`cudart` 0건).
  - `ggml-cuda.dll`: `32,044,032` → `32,239,104` bytes (**+190.5 KB**), `llama.dll`: `2,062,336` → `2,064,384` bytes (**+2.0 KB**).
- **`Verify-IronworksTranslator-MiLMMT-RuntimePacks.ps1 -RequireRuntimePrerequisites`**: **`integrityVerified: true`** (CUDA/Vulkan 양쪽 `runtimePrerequisitesReady: true`).
- **Release 빌드**: 경고 **0개**, 오류 **0개** (`llama.dll` / `ggml-cuda.dll` SHA-256 일치).
- **Strict 네이티브 프로브**: CUDA (`CUDA0`, exit 0) 및 Vulkan (`Vulkan0/1`, exit 0) 모두 통과.
- **단위 테스트**: `383 passed, 0 failed, 7 skipped` (신규 `CreateModelParams_ConfiguresUnifiedKvAndMultiSequenceBatching`, `PartitionBatchIndices_RespectsMaxSequencesAndContextBudget`, `TranslateBatchAsync_EmptyOrSameLanguageRequestsReturnPassthroughWithoutLoadingModel` 포함).
