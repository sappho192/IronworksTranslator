# MiLMMT 추론 최적화 Phase 0–2 구현 및 검증 리포트

- **작성일**: 2026-11-30
- **기반 설계 문서**: `docs/agent-log/2026-11-29/2026-11-29-milmmt-inference-and-cuda-optimization-study.md`
- **실행 범위**: Phase 0 (기준선 프로파일링 + `sm_61` 경로 확인), Phase 1 (영구 `LLamaContext` + 동기 `Decode` 루프 + Prefix KV 캐시), Phase 2 (`SwaFull = false`, `ContextSize` 검증, `Q8_0` KV 캐시 실측 판정)
- **검증 환경**: Windows x64, RTX 4080 SUPER (16 GiB VRAM), 자체 번들 `milmmt-cuda` / `milmmt-vulkan` (`llama.cpp` `3f7c29d318e317b63f54c558bc69803963d7d88c`, `LLamaSharp 0.27.0`), 실제 양자화 GGUF (`Ironworks Translator 1B v0.3 Q8_0`, `4B v0.3 Q5_K_M`) + Step 0 고정 디코딩(`temperature=0.0, top_k=1, repeat_penalty=1.0, frequency_penalty=0.30, penalty_last_n=16`)

---

## 0. 안정성·정합성 최우선 요약

모든 실기 검증은 실제 컴파일된 `IronworksTranslator.Utils.Translator.MiLMMTInferenceSession`을 기존 `StatelessExecutor` 베이스라인과 1:1 대조했다. `153`건 풀 스위트는 `eval_suite.py`의 `151`건(Distractor 25 + Counterfactual 16 + General 24 + Short loop 6 + 8화계 제어 80)에 `> 512` 토큰 SWA eviction 스트레스 프롬프트와 직후 프리픽스 공유 프롬프트 `2`건을 추가한 구성이다.

| 구성 (모델 / 백엔드) | 안정성 실패 (빈 출력·루프·태그 누수) | 베이스라인 대비 완전 일치 | 비고 |
| --- | :---: | :---: | --- |
| `1B v0.3 Q8_0` / CUDA (`153`건) | **0 / 153** | **153 / 153 (100.0%)** | SWA > 512 eviction + 취소 후 복구 통과 |
| `4B v0.3 Q5_K_M` / CUDA (`153`건) | **0 / 153** | **152 / 153 (99.3%)** | 1건(`gen_07`)은 FP 프리픽스 경계 반올림에 의한 조사/부사 1토큰 동률 변화(`또` 생략, 의미·안정성 무회귀) |
| `1B v0.3 Q8_0` / Vulkan (`153`건) | **0 / 153** | **153 / 153 (100.0%)** | SWA > 512 eviction + 취소 후 복구 통과 |
| `4B v0.3 Q5_K_M` / Vulkan (`20`건) | **0 / 20** | **20 / 20 (100.0%)** | 채팅/대사 혼합 20건 기준 |
| 단위 테스트 (`IronworksTranslator.Tests`) | **실패 0 / 367** (건너뜀 7) | — | 신규 Phase 1–2 단위 테스트 19건 포함, Debug/Release 빌드 경고 0 |

---

## 1. 구현 변경 사항 (대규모 리팩토링 이후 반영)

`0c540c6` 이후 최신 `MiLMMTTranslator`(비동기 백엔드 프로브 `startupNativeBackendTask`, `disposeCts`, `SanitizePromptText`, 안전한 `Dispose()` 락 대기) 계약을 그대로 유지한 채 아래 변경을 적용했다.

1. **`src/IronworksTranslator/Utils/Translator/MiLMMTInferenceSession.cs` (신규)**:
   - `StatelessExecutor`를 대체하는 영구 단일 시퀀스 추론 세션.
   - 모델 로드 수명 동안 `LLamaContext`, `LLamaBatch`, `StreamingTokenDecoder`, 네이티브 샘플러 체인(`AddPenalties(16, 1.0f, 0.30f, 0.0f)` + `AddGreedySampler()`), 사전 토크나이즈된 stop token ID 집합을 재사용한다.
   - 단일 백그라운드 스레드(`Task.Run` 1회) 안에서 동기 `context.Decode(batch)` 루프를 실행해 토큰별 `Task.Run` 스케줄링·클로저 할당을 제거했다.
   - **Prefix KV 캐시 재사용 + SWA 안전 가드**:
     - 직전 요청과 새 프롬프트의 공통 토큰 프리픽스를 계산하되, 완전 일치 프롬프트에서도 마지막 1토큰은 재평가해 로짓을 확보(`ComputeReusablePrefixLength`).
     - `MemorySequenceMinPosition`이 `0` 이하일 때만 부분 제거를 시도하고, `MemorySequenceRemove` 후 `MemorySequenceMaxPosition == prefixLength - 1`을 검증해 SWA 캐시에서 부분 롤백이 거부되면 자동으로 `MemoryClear(false)` 전체 초기화로 폴백한다.
   - 컨텍스트 초과 방지(`ComputeEffectiveMaxTokens`) 및 취소/예외 시 즉각적인 `InvalidateKvCache()`로 다음 요청 오염을 차단한다.
   - `Dispose()`에서 `sampler`와 `context`를 `weights` 해제 전에 명시적으로 정리해 네이티브 해제 순서를 보장한다.
2. **`src/IronworksTranslator/Utils/Translator/MiLMMTInferenceProfile.cs`**:
   - `SwaFull = false` 옵션 추가 (`GameSafe` 기본값 `false`, `ContextSize = 2048` 유지).
3. **`src/IronworksTranslator/Utils/Translator/MiLMMTTranslator.cs`**:
   - `StatelessExecutor` → `MiLMMTInferenceSession` 교체, `CreateModelParams` 추출, Step 0 샘플링 상수 단일화(`DefaultTemperature`, `DefaultTopK`, `DefaultRepeatPenalty`, `DefaultFrequencyPenalty`, `DefaultPresencePenalty`, `DefaultPenaltyCount`, `DefaultSeed`).
4. **단위 테스트 확장**:
   - `tests/IronworksTranslator.Tests/Utils/MiLMMTTranslatorTests.cs`
   - `tests/IronworksTranslator.Tests/Utils/BoundedTranslationCacheTests.cs`

---

## 2. 실측 성능 및 VRAM 결과

### 2.1 채팅·대사 혼합 20건 스위트 (TTFT · 디코딩 속도 · KV VRAM)

| 모델 / 백엔드 | 지표 | Baseline (`StatelessExecutor`, `SwaFull=true`) | Phase 1+2 (`MiLMMTInferenceSession`, `SwaFull=false`) | 변화 |
| --- | --- | ---: | ---: | ---: |
| **`1B Q8_0` / CUDA** | Cold TTFT / Warm TTFT p50 | 64.9 ms / 15.1 ms | **30.1 ms / 7.6 ms** | **-53.6% / -49.7%** |
| | Warm Total p50 / Decode tok/s | 69.5 ms / 228.4 tok/s | **57.5 ms / 245.1 tok/s** | **-17.3% / +7.3%** |
| | KV Cache VRAM (`full + swa`) | 52.00 MiB (`8.0 + 44.0`) | **24.50 MiB** (`8.0 + 16.5`) | **-27.5 MiB (-52.9%)** |
| **`4B Q5_K_M` / CUDA** | Cold TTFT / Warm TTFT p50 | 83.5 ms / 25.2 ms | **40.7 ms / 11.5 ms** | **-51.3% / -54.4%** |
| | Warm Total p50 / Decode tok/s | 127.4 ms / 127.5 tok/s | **107.5 ms / 136.7 tok/s** | **-15.6% / +7.2%** |
| | KV Cache VRAM (`full + swa`) | 272.00 MiB (`40.0 + 232.0`) | **185.00 MiB** (`40.0 + 145.0`) | **-87.0 MiB (-32.0%)** |
| **`1B Q8_0` / Vulkan** | Suite Total (20건) | 9,572.5 ms | **2,902.1 ms** | **3.30× 빠름 (-69.7%)** |
| | Warm TTFT p50 / p95 | 57.1 ms / 1,698.2 ms | **6.6 ms / 39.4 ms** | **8.65× / 43.1× 빠름** |
| | Warm Decode tok/s | 196.2 tok/s | **264.3 tok/s** | **+34.7%** |
| | KV Cache VRAM (`full + swa`) | 52.00 MiB (`8.0 + 44.0`) | **24.50 MiB** (`8.0 + 16.5`) | **-27.5 MiB (-52.9%)** |
| **`4B Q5_K_M` / Vulkan** | Suite Total (20건) | 16,831.3 ms | **5,299.4 ms** | **3.18× 빠름 (-68.5%)** |
| | Warm TTFT p50 / p95 | 132.3 ms / 3,499.3 ms | **13.7 ms / 156.4 ms** | **9.66× / 22.4× 빠름** |
| | Warm Total p50 / Decode tok/s | 247.2 ms / 111.1 tok/s | **111.6 ms / 141.1 tok/s** | **2.22× 빠름 / +27.0%** |
| | KV Cache VRAM (`full + swa`) | 272.00 MiB (`40.0 + 232.0`) | **185.00 MiB** (`40.0 + 145.0`) | **-87.0 MiB (-32.0%)** |

> **Vulkan 체감 개선이 특히 극적인 이유**: 기존 `StatelessExecutor`가 매 번역 요청마다 `llama_context`를 파괴·재생성하면서 Vulkan 디스크립터 풀·스테이징 버퍼·파이프라인 상태를 매번 재구축해 p50 TTFT가 57–132 ms(p95 1.7–3.5초)까지 치솟고 있었다. 영구 컨텍스트 전환으로 Vulkan이 CUDA와 동급의 6.6–13.7 ms TTFT로 안정화되었다.

### 2.2 153프롬프트 전수 스위트 (실제 `MiLMMTInferenceSession` vs `StatelessExecutor`)

| 모델 / 백엔드 | Baseline 총 시간 (p50 / p95) | Prod 총 시간 (p50 / p95) | 총 시간 개선 |
| --- | ---: | ---: | ---: |
| `1B Q8_0` / CUDA | 11,008.6 ms (61.2 / 81.8 ms) | **9,497.2 ms (51.8 / 71.1 ms)** | **-13.7%** (p50 -15.4%) |
| `4B Q5_K_M` / CUDA | 19,576.7 ms (115.4 / 145.8 ms) | **16,619.9 ms (93.8 / 126.2 ms)** | **-15.1%** (p50 -18.7%) |
| `1B Q8_0` / Vulkan | 30,159.3 ms (110.6 / 155.4 ms) | **10,205.3 ms (49.6 / 75.0 ms)** | **2.96× 빠름 (-66.2%)** |

---

## 3. Phase 2 설계 결정 근거 (`ContextSize` 및 `Q8_0` KV 캐시)

### 3.1 `ContextSize = 2048` 유지 + `SwaFull = false` 채택
- `SwaFull = false`를 적용하면 1B(22/26층)와 4B(29/34층)의 SWA 레이어 KV 캐시가 이미 윈도우 크기로 제한된다.
- 이 상태에서 `ContextSize`를 `2048 -> 1024`로 더 줄여도 추가 절감분은 full-attention 레이어뿐이라 **1B `4.0 MiB`, 4B `20.0 MiB`**에 불과하며 추론 속도 이득은 측정 오차 이내였다.
- 따라서 장문 수동 번역(`ManualMaxTokens = 512`)의 안전 여유를 해치지 않도록 `ContextSize = 2048`을 유지하고 `SwaFull = false`만 활성화했다.

### 3.2 `Q8_0` KV 캐시 (`TypeK = Q8_0, TypeV = Q8_0`) 기각(보류)
실측 검증 결과 현 단계에서는 `F16` KV 유지가 명백한 파레토 최적이다:
- **CUDA (`milmmt-cuda`)**: 현재 커스텀 패치(`artifacts/native-build-q5km/llamasharp-0.27-milmmt-cuda-minimal-q5km.patch`)가 `fattn-vec-instance-q8_0-q8_0.cu`를 제외했기 때문에 `Q8_0` KV 요청 시 FlashAttention이 비활성화되고 비-FA 경로가 제거된 `cuBLAS`를 호출해 즉시 `GGML_ABORT`가 발생한다.
- **Vulkan (`milmmt-vulkan`)**: KV VRAM은 `185.0 MiB -> 98.28 MiB` (`-86.7 MiB`)로 줄지만, 초기 파이프라인 컴파일 TTFT가 `25.1 ms -> 686.9 ms`로 급증하고 디코딩 속도가 `141.1 -> 127.1 tok/s` (`-10%`)로 하락하며 20건 총 시간이 `5.30s -> 9.19s` (`+73%`)로 악화되었다. 또한 `ja_chat_04`에서 출력 변형(`19/20`)이 관찰되었다.

---

## 4. Phase 0 점검에서 확인된 후속 주의사항 (`sm_61` Pascal CUDA 경로)

- `NativeRuntimePacks/runtimes/win-x64/native/milmmt-cuda/native-manifest.json`은 `61-real` (GTX 1060 등 Pascal)을 포함하지만, 커스텀 CUDA 패치가 `fattn-tile.cu`·`fattn-wmma-f16.cu`와 `cuBLAS`를 모두 제외하고 Tensor Core 세대용 `fattn-mma-f16`과 `fattn-vec`만 남겼다.
- 위 `Q8_0` KV 실험에서 확인되었듯 FlashAttention이 비-FA 경로로 폴백하면 제거된 `cuBLAS` 호출로 `GGML_ABORT`가 발생한다. 따라서 `sm_61` 실기에서 CUDA prefill 경로가 안전하게 통과하는지 별도 검증(또는 `sm_61`에서 `fattn-tile` 복원 / Vulkan 자동 우선 분기)을 Phase 3 착수 전에 함께 다루는 것이 안전하다.
