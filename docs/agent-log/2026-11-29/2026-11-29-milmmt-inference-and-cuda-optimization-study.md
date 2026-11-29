# MiLMMT 커스텀 `llama.cpp` 추론 속도·메모리 효율 최적화 검토

- **작성일**: 2026-11-29
- **검토 대상**: IronworksTranslator MiLMMT 로컬 추론 파이프라인 (`LLamaSharp 0.27.0` + 자체 빌드 `llama.cpp` `3f7c29d318e317b63f54c558bc69803963d7d88c` CUDA/Vulkan runtime pack)
- **대상 모델**: `Ironworks Translator 1B / 4B v0.3` (Gemma 3 text-only 아키텍처, `Q5_K_M` / `Q8_0`)
- **목적**: CUDA 커널 최적화를 포함해 추론 지연시간(TTFT·토큰 생성 속도), 버스트 처리량, VRAM 효율, 게임(FFXIV) 동시 실행 안정성을 대폭 개선할 수 있는 레버와 우선순위를 정리한다.

---

## 0. 핵심 결론

1. **현재 커스터마이징의 실제 범위**:
   - `NativeRuntimePacks/runtimes/win-x64/native/milmmt-cuda/` 및 `artifacts/native-build-q5km/llamasharp-0.27-milmmt-cuda-minimal-q5km.patch`는 **추론 속도·메모리 최적화가 아니라 배포 바이너리 경량화와 `nvcuda.dll` driver-only 패키징**에 초점이 맞춰져 있다(`cuBLAS`/`cuBLASLt` 제거, 미사용 양자화·연산자·FA 인스턴스 제외, `cudart_static` 링크).
   - 실제 핵심 연산 커널(`mmq`, `mmvq`, `fattn-mma-f16`, `fattn-vec`)은 `llama.cpp` `3f7c29d` 업스트림 그대로다.
2. **순수 GEMV 커널 튜닝의 물리적 한계**:
   - `batch=1` 실시간 번역 디코딩은 **VRAM 메모리 대역폭 바운드**다. 업스트림 `ggml-cuda`의 `Q5_K`/`Q8_0` `mmvq` 커널은 이미 `dp4a`·warp shuffle·vectorized load 기반으로 높은 대역폭 효율(~70–82%)에 도달해 있어, 행렬곱 커널 자체만 새로 작성해 얻을 수 있는 상한은 **+10–15%** 수준이다.
3. **대폭적 개선(체감 1.5–3배+ 속도, VRAM 수백 MB 절감)을 여는 실제 레버**:
   - **1순위 (C# 호출 계층)**: `StatelessExecutor`의 매 요청 `LLamaContext` 파괴·재생성 제거 + 동기 `Decode` 루프 전환 + Prefix KV 캐시 재사용
   - **2순위 (KV/메모리 설정)**: Gemma 3 SWA(Sliding Window Attention) 비확장(`SwaFull = false`) + 적정 `ContextSize` + `Q8_0` KV 캐시
   - **3순위 (Gemma 3 특화 CUDA 커널)**: 고정 디코딩 계약을 활용한 **GPU-side Greedy+FreqPenalty 샘플러** + `262k` 어휘 병목을 줄이는 **Active-Row `lm_head` GEMV**
   - **4순위 (대역폭 벽 돌파 아키텍처)**: 채팅 버스트 마이크로배칭(`SeqMax = 2~4`) 및 `1B -> 4B` Speculative Decoding / Prompt-Lookup Draft

---

## 1. 현재 기준 상태 및 물리적 병목 분석

### 1.1 런타임 및 추론 프로필

- **Managed wrapper**: `LLamaSharp 0.27.0` (`src/IronworksTranslator/IronworksTranslator.csproj`)
- **Native pack**: `llama.cpp` `3f7c29d318e317b63f54c558bc69803963d7d88c`, CUDA Toolkit `12.8`, `sm_61/75/86/89/120a` native cubin + `compute_120` PTX fallback
- **추론 프로필 (`MiLMMTInferenceProfile.GameSafe`)**:
  - `ContextSize = 2048`, `GpuLayerCount = 99`, `BatchSize = 512`, `UBatchSize = 128`
  - `ChatMaxTokens = 64`, `DialogueMaxTokens = 256`, `ManualMaxTokens = 512`
  - 동시성: `SemaphoreSlim(1, 1)` 직렬 처리, `SeqMax = 1`
  - 디코딩 불변 계약: `temperature=0.0, top_k=1, repeat_penalty=1.0, frequency_penalty=0.30, penalty_last_n=16`
  - `ModelParams`에서 `FlashAttention = null` → LLamaSharp `ToLlamaContextParams`가 `LLAMA_FLASH_ATTN_TYPE_AUTO (-1)`로 전달하므로 CUDA/Vulkan에서 FlashAttention은 자동 활성화 상태.

### 1.2 Gemma 3 `1B` / `4B` 아키텍처와 `262k` 어휘 병목

| 항목 | Ironworks 1B (Gemma 3 1B) | Ironworks 4B (Gemma 3 4B) | 최적화 관점 의미 |
| --- | :---: | :---: | --- |
| Decoder 레이어 수 | 26 | 34 | 6층 중 5층이 SWA (`sliding_attention`), 1층만 `full_attention` |
| `hidden_size` / `intermediate_size` | 1152 / 6912 | 2560 / 10240 | 1B는 행렬이 작아 커널 런치·호스트 오버헤드 비중이 큼 |
| `head_dim` / `n_head` / `n_kv_head` | 256 / 4 / 1 | 256 / 8 / 4 | FA는 `dk=dv=256` 고정 |
| `sliding_window` | 512 | 1024 | `ContextSize=2048`에서 `SwaFull=true`이면 SWA KV가 2–4배 과할당됨 |
| `vocab_size` (`tie_word_embeddings=true`) | 262,144 | 262,208 | **1B 전체 가중치의 ~30%(~320 MB), 4B의 ~17–20%(~500+ MB)가 단일 `lm_head` 행렬** |
| 레이어당 RMSNorm 수 | 6회 (pre/post attn·FFN + QK-Norm) | 6회 | elementwise 커널 런치 및 중간 버퍼 메모리 왕복 빈도가 높음 |

---

## 2. 계층별 개선 기회 상세 분석

### 2.1 Layer A — C# / LLamaSharp 호출 경로 (최우선, 가장 높은 ROI)

#### A-1. `StatelessExecutor`의 매 요청 `LLamaContext` 파괴·재생성 제거
- `src/IronworksTranslator/Utils/Translator/MiLMMTTranslator.cs`는 `StatelessExecutor`를 사용한다.
- `LLamaSharp 0.27.0`의 `StatelessExecutor.InferAsync` 구현(IL 확인 기준)은 호출 시마다 기존 `Context`가 열려 있으면 `Dispose()`한 뒤 `_weights.CreateContext(_params, _logger)`를 새로 호출한다.
- 이로 인해 **채팅/대사 1줄마다** 다음 비용이 반복 발생한다:
  1. `2048` 토큰 분량 KV 캐시와 compute buffer의 GPU 메모리 할당·해제
  2. `llama.cpp` CUDA 백엔드가 캡처한 **CUDA Graph의 매 요청 폐기 및 재캡처**
  3. 요청 간 공통 프롬프트 프리픽스 KV 캐시 재사용 원천 차단
- **개선 방안**:
  - `MiLMMTTranslator`가 모델 수명 동안 영구 `LLamaContext` 1개를 직접 소유하고, 각 요청 시작 시 `MemoryClear()` 또는 공통 프리픽스 이후만 `MemorySequenceRemove`를 호출한다.
  - `UnloadModel()` 시 `LLamaContext`와 `LLamaWeights`를 명시적으로 `Dispose()`한다.
- **기대 효과**:
  - 짧은 채팅 기준 TTFT 대폭 감소(매 요청 컨텍스트 생성 비용 제거)
  - CUDA Graph 워밍업 유지로 특히 1B 모델의 디코딩 속도 +15–40% 개선 기대
  - 반복되는 GPU 메모리 alloc/free 제거로 게임 동시 실행 시 스터터링 완화

#### A-2. 토큰당 `Task.Run` / `IAsyncEnumerable` / 문자열 AntiPrompt 오버헤드 제거
- `LLamaContext.DecodeAsync`는 내부적으로 `Task.Run(() => Decode(batch))`를 호출하므로, 토큰 1개 생성할 때마다 ThreadPool 큐잉·클로저 할당·컨텍스트 스위칭이 발생한다.
- 현재 `TranslateAsync`는 스트리밍 UI 출력 없이 모든 청크를 `List<string>`에 모아 최종 문자열만 반환한다.
- **개선 방안**:
  - 전체 prefill + decode 루프를 **단일 `Task.Run` 안의 동기 `Decode()` 루프**로 실행한다.
  - stop 판정은 토큰 ID 기반(`IsEndOfGeneration` + `<end_of_turn>`/`<eos>`/`</s>` 토큰 ID 직접 비교)으로 먼저 종료하고, 디코딩은 최종 토큰 배열 1회 변환(또는 최소 버퍼)으로 처리한다.
- **기대 효과**: 초당 수백 토큰이 나오는 1B GPU 디코딩에서 호스트 측 CPU 오버헤드 및 GC 할당 대폭 절감.

#### A-3. 공통 프롬프트 Prefix KV 캐싱
- 일반 채팅 번역 프롬프트는 대부분 동일한 머리말(`Translate this from <Source> to <Target>:\n<Source>: `)을 공유한다.
- 영구 `LLamaContext`를 유지하면서 직전 요청과 토큰 단위 공통 프리픽스 길이(`n_common`)를 계산해 `MemorySequenceRemove(seq, n_common, -1)` 후 나머지 토큰만 prefill하면 반복되는 프롬프트 앞부분 연산을 생략할 수 있다.
- **주의**: `Glossary:`/`Style:` 블록이 앞에 붙는 요청은 프리픽스가 달라지므로 토큰 비교 기반 자동 fallback이 안전하다.

---

### 2.2 Layer B — KV 캐시 및 메모리 효율 최적화

#### B-1. `SwaFull = false` 및 작업별 `ContextSize` 적정화
- 현재 `ModelParams`에서 `SwaFull`이 미지정이라 llama.cpp 기본값(`swa_full = true`)이 적용되면 26층 중 22층(1B) / 34층 중 29층(4B)의 SWA 레이어가 `512`/`1024` 대신 `2048` 전체 크기로 KV 캐시를 할당한다.
- 인게임 채팅(`ChatMaxTokens=64`)과 대사(`DialogueMaxTokens=256`)는 프롬프트 포함 대다수가 `1024` 토큰 이내에 들어온다.
- **개선 방안**:
  - `SwaFull = false` 적용(동작 검증 필수 — Gemma 3 SWA KV 관리 정합성 확인)
  - 기본 프로필 `ContextSize`를 `1024`로 축소 검토(장문 수동 번역이 `1024`를 넘을 때만 분할 또는 확장 컨텍스트)

#### B-2. KV 캐시 `Q8_0` 양자화 (`TypeK = Q8_0, TypeV = Q8_0`)
- `F16` KV 캐시 대비 VRAM 사용량을 약 절반으로 줄이고, 긴 대사 디코딩 시 어텐션의 KV 읽기 대역폭을 줄인다.
- **선행 조건**: 현재 커스텀 CUDA 패치(`artifacts/native-build-q5km/llamasharp-0.27-milmmt-cuda-minimal-q5km.patch`)가 `fattn-vec-instance-q8_0-q8_0.cu`를 제외하고 있으므로, KV `Q8_0`을 쓰려면 CUDA 패치에 해당 인스턴스(및 Vulkan 셰이더 허용 목록 확인)를 복원해야 한다.
- **품질 게이트**: KV 양자화 적용 시 반드시 기존 6-게이트 평가(안정성 실패 0, 일반 다국어 24건, 화계·용어집 회귀 0)로 수치 검증 후 승격한다.

---

### 2.3 Layer C — 커스텀 CUDA 커널 최적화

#### C-1. GPU-side Greedy + Short-Window Frequency Penalty 샘플러 (커널 영역 최고 ROI)
- **현재 경로**: 매 토큰 생성마다 `262,144 × 4 bytes = 1.05 MB`의 float32 logits를 GPU→CPU로 복사(`cudaMemcpy` D2H)하고, CPU에서 262k 배열 전체를 순회해 `frequency_penalty=0.30 (last_n=16)`과 `top_k=1 (argmax)`를 계산한다.
- **최적화 아이디어**:
  - 디코딩 정책이 고정(`temperature=0.0, top_k=1, repeat_penalty=1.0, frequency_penalty=0.30, penalty_last_n=16`)이므로, GPU 상에서 최근 16개 토큰의 빈도만 상수/공유 메모리로 받아 해당 슬롯에 `-0.30 * count`를 적용하고 곧바로 **GPU block-reduce argmax**를 수행한다.
  - GPU→CPU로는 **4바이트 `int32` 토큰 ID 1개만** 전송한다.
- **기대 효과**:
  - 매 토큰 `1.05 MB` D2H 복사 및 CPU 262k 스캔 제거(특히 1B에서 토큰당 ~0.2–0.5 ms 절감 가능)
  - FFXIV 렌더링과의 PCIe 대역폭 경합 감소

#### C-2. Active-Row(5개 언어 부분 어휘) `lm_head` GEMV 커널 (또는 안전한 Vocab Pruning)
- **문제**: Gemma 3는 46+ 언어용 262k 어휘를 전부 보유하지만, IronworksTranslator는 5개 언어(`KO/EN/JA/DE/FR`) + 숫자·기호·특수토큰만 출력한다. 매 토큰마다 아랍어·태국어·히브리어 등 출력되지 않을 150k+ 행까지 VRAM에서 읽어 dot product를 수행하고 있다.
- **방안 1 — 런타임 Active-Row `lm_head` 커널 (GGUF 파일 변경 불필요)**:
  - 5개 언어 + 특수토큰 + ASCII/기호로 구성된 허용 토큰 인덱스 배열(예: 60k–100k개)을 GPU 상주 테이블로 두고, `lm_head` `mmvq` 커널이 `row_idx = active_rows[blockIdx]`만 계산하도록 특수화한다.
  - **기대 효과**: 가중치 읽기량 자체를 줄여 **1B 디코딩 +15–25%**, **4B +10–15%** 가속. 단, 출력이 5개 언어 범위를 벗어나는 일반 다국어/특수문자 회귀가 없도록 허용 테이블 설계와 6-게이트 검증 필수.
- **방안 2 — 모델 레벨 안전한 Vocab Pruning (장기)**:
  - 과거 `MiLMMT_1B_Compact`에서 130k 프루닝을 시도한 이력이 있으며, 5개 언어 전용 `v0.4+` 모델에서 안전하게 적용하면 속도와 함께 **VRAM도 1B ~150–200 MB, 4B ~300–450 MB** 영구 절감된다.

#### C-3. Gemma 3 고정 형상 Kernel Fusion
- Gemma 3의 반복 패턴에 대해 범용 `ggml-cuda` 그래프보다 한 단계 더 퓨전할 여지가 있다:
  1. `RMSNorm + Quantize(F32 -> Q8_1)` 융합: `mmvq` 직전 activation 양자화 커널 런치 및 중간 버퍼 VRAM 왕복 제거
  2. `QKV projection` 단일 GEMV 통합: 동일 입력 벡터 `x`를 3번 읽는 대신 1회 로딩
  3. `QK-Norm + RoPE + KV scatter write` 융합
- **기대 효과**: 1B에서 **+10–20%**, 4B에서 **+5–12%** 수준. 다만 업스트림 `llama.cpp` 추적 비용과 패치 유지보수 난이도가 높아 C-1/C-2 및 최신 업스트림 리베이스 이후로 우선순위를 두는 것이 합리적이다.

#### C-4. 게임 공존용 Low-Priority CUDA Stream & 호스트 메모리 튜닝
- FFXIV가 GPU를 점유하는 상태에서 번역 추론이 프레임 드랍을 유발하지 않도록, `ggml-cuda` 스트림 생성 시 `cudaStreamCreateWithPriority`로 낮은 우선순위 스트림을 사용하는 패치를 검토할 수 있다.
- Windows 환경에서 `UseMemorymap = true`로 전체 GPU offload 시 시스템 RAM 워킹셋 점유 및 초기 페이지 폴트 특성을 프로파일링해 최적 옵션을 확정한다.

---

### 2.4 Layer D — 메모리 대역폭 벽을 넘는 추론 아키텍처 (1.5–3배+ 구간)

#### D-1. 연속 채팅 마이크로배칭 (`SeqMax = 2~4`)
- 현재 `SemaphoreSlim(1, 1)` + `SeqMax = 1` 구조에서는 레이드·대도시 등 채팅이 동시에 여러 줄 유입될 때 1문장씩 순차 디코딩한다.
- GPU `batch=1` 디코딩은 대역폭에 막혀 SM 연산기가 대부분 유휴 상태이므로, 큐에 대기 중인 채팅 2–4건을 한 `llama_batch`에 묶어 동시 디코딩하면 **가중치를 VRAM에서 1번 읽어 2–4문장을 동시에 생성**할 수 있다.
- **기대 효과**: 채팅 버스트 시 총 처리량 **2.0–3.5배** 향상(개별 문장 지연 증가폭은 미미). 게임 프레임 영향을 고려해 `SeqMax` 상한을 보수적으로(예: 2–4) 제한한다.

#### D-2. Speculative Decoding (`1B -> 4B`) 및 Prompt-Lookup Draft
- **1B Draft → 4B Target Speculative Decoding**:
  - `Ironworks 1B v0.3`과 `4B v0.3`은 어휘(`262,145` 토큰, `eos_token_id=1`)가 100% 일치하고 동일 FFXIV·화계 데이터로 학습되어 토큰 분포 일치율이 높다.
  - `1B`가 4–6토큰을 초고속으로 제안하고 `4B`가 단일 배치 검증으로 일괄 확정하면, **그리디 출력을 수학적으로 100% 동일하게 유지하면서 `4B` 속도를 1.6–2.3배** 끌어올릴 수 있다.
  - 트레이드오프: `1B` 모델 VRAM(~0.85–1.07 GB)이 추가 필요하므로 8 GB+ VRAM 환경의 선택 옵션으로 적합하다.
- **Prompt-Lookup (n-gram) Speculative Decoding**:
  - 추가 모델 VRAM **0 MB**로, 프롬프트의 `Glossary:` 타깃 용어·고유명사·반복 구문을 그대로 draft로 제안해 검증하는 방식. 용어집 힌트가 자주 매칭되는 FFXIV 대사에서 저비용 가속 가능.

---

## 3. 현재 커스텀 패치 및 엔진 구조의 주의사항·리스크

### 3.1 `sm_61` (GTX 1060 등 Pascal) FlashAttention 경로 점검 필요
- `native-manifest.json`은 `61-real`을 포함하고 있고, 1B 모델은 GTX 1060(3GB/6GB) 등 저사양 GPU를 주요 타깃으로 삼고 있다.
- 그러나 `artifacts/native-build-q5km/llamasharp-0.27-milmmt-cuda-minimal-q5km.patch`는 `fattn-tile.cu`와 `fattn-wmma-f16.cu`를 제거하고 `fattn-mma-f16`과 `fattn-vec`만 남겼다(`BEST_FATTN_KERNEL_TILE` / `BEST_FATTN_KERNEL_WMMA_F16` 분기 시 `GGML_ABORT`).
- `fattn-mma-f16`은 Tensor Core 세대(`sm_75`/`sm_80`+)용이므로, `sm_61` 환경에서 `FlashAttention = AUTO`일 때 prefill 경로가 안전하게 동작하는지(비-FA 경로로 떨어지는지, 아니면 `BEST_FATTN_KERNEL_TILE` abort가 나는지, 그리고 비-FA 경로에서 `cuBLAS` 제거와 충돌하지 않는지) 실기 또는 `compute_61` 강제 경로 검증이 반드시 필요하다.

### 3.2 `LLamaSharp 0.27.0` ABI 고정(`3f7c29d`) 탈피 검토
- 현재 커스텀 `llama.cpp`가 `3f7c29d`에 고정된 유일한 이유는 `LLamaSharp 0.27.0`의 P/Invoke ABI 호환성 때문이다.
- 실제로 `MiLMMTTranslator`와 `IronworksMiLMMTNativeProbe`가 사용하는 `llama.cpp` C API는 ~20개 남짓(`llama_model_load_from_file`, `llama_init_from_model`, `llama_tokenize`, `llama_decode`, `llama_get_logits_ith`, `llama_sampler_*`, `llama_memory_*`, `ggml_backend_dev_*` 등)이다.
- 얇은 자체 C# P/Invoke 또는 소형 C 래퍼로 분리하면:
  1. 최신 업스트림 `llama.cpp`의 CUDA Graph·Gemma 3 fusion·Blackwell(`sm_120a`)·`Q5_K`/`Q8_0` 최적화를 지체 없이 흡수 가능
  2. `StatelessExecutor`/샘플러/배치의 호스트 오버헤드를 완전 통제 가능
  3. GPU-side Greedy 샘플러나 Active-Row `lm_head` 같은 커스텀 C API 확장 노출이 훨씬 깔끔해짐

---

## 4. 권장 실행 로드맵 (ROI 우선순위)

| 단계 | 작업 | 대상 레이어 | 기대 효과 | 난이도 | 비고 |
| :---: | --- | --- | --- | :---: | --- |
| **Phase 0** | 기준 프로파일링 하네스 구축 + `sm_61` FA 경로 점검 | 측정/안정성 | 병목 구간(컨텍스트 생성 / prefill / decode / lm_head / D2H) ms 단위 수치화 | 낮음 | RTX 4080 SUPER 및 저사양 타깃 기준선 확보 |
| **Phase 1** | `StatelessExecutor` 제거 → 영구 `LLamaContext` 재사용 + 단일 스레드 동기 `Decode` 루프 + Prefix KV 캐시 | C# 런타임 | TTFT 대폭 감소, CUDA Graph 유지(+15–40%), 할당 제거 | 낮음 | native DLL 변경 없이 즉시 적용 가능 |
| **Phase 2** | `SwaFull = false`, 적정 `ContextSize`, KV `Q8_0` 검증(+ CUDA 패치 `fattn-vec q8_0` 복원) | 메모리/패치 | KV 캐시 VRAM 50–65% 절감 | 낮음 | 6-게이트 무회귀 검증 필수 |
| **Phase 3** | **GPU-side Greedy+FreqPenalty 샘플러** + **Active-Row `lm_head` GEMV** | 커스텀 CUDA | 1B **+20–30%**, 4B **+12–20%**, 매 토큰 1.05 MB D2H 제거 | 중간 | 고정 디코딩 계약·5개 언어 범위 활용 |
| **Phase 4** | 채팅 버스트 마이크로배칭(`SeqMax 2–4`) / `1B->4B` Speculative Decoding(8GB+ 옵션) | 추론 아키텍처 | 버스트 처리량 **2–3.5배** / 4B 지연 **1.6–2.3배** | 중간 | 게임 GPU 점유율과 균형 조정 |
| **Phase 5** | 자체 P/Invoke로 `LLamaSharp` 탈피 + 최신 `llama.cpp` 리베이스 + Gemma 3 fusion / low-priority CUDA stream | 엔진/커널 | 추가 +10–20% 및 FFXIV 프레임 드랍 완화 | 높음 | 장기 유지보수 구조 전환 |

---

## 5. 검증 기준 (모든 단계 공통)

- **품질 무손실**: `AGENTS.md`의 MiLMMT 불변 규칙에 따라 실제 양자화 GGUF + Step 0 그리디 디코딩으로 안정성 실패 `0` 및 기존 6-게이트(일반 다국어 24건·hold-out 장문·용어집·8화계) 무회귀 확인.
- **성능 측정 지표**:
  - `TTFT (ms)` (짧은 채팅 ~30토큰 / NPC 대사 ~120토큰, cold 1회차 vs warm 2~50회차)
  - `Decode throughput (tok/s)` 및 문장당 총 지연시간 (`p50 / p95 ms`)
  - 채팅 4건 동시 유입 시 총 완료 시간
  - 모델 로드 후 유휴 VRAM 및 추론 피크 VRAM (`MiB`)
  - CUDA Graph 활성 여부 및 FFXIV 동시 실행 시 프레임 타임 스파이크
