#!/usr/bin/env python3
"""True Online Top-K Logit Distillation (Exact K+1 Bin Top-K + Tail Generalized JSD + GKD)
from frozen MiLMMT-46-4B teacher (bf16, vision tower stripped) -> MiLMMT-46-1B student (bf16 + LoRA).

Loss per target token (`shift_labels != -100`):
  - Slice teacher logits to `[:student_vocab]` (262,144) to drop 4B's 64 multimodal padding slots.
  - Extract teacher Top-K probabilities + 1 tail probability bin (`1 - sum(top_k)`).
  - Compute exact full-vocab `log_softmax(s_logits / T)` on student target positions only, gather
    at teacher's Top-K indices, and append student tail probability bin.
  - Minimize Generalized JSD (beta=0.5) scaled by `T^2`:
      * `mode == "tf"` (teacher-forced): `(1 - ce_alpha) * JSD + ce_alpha * CE`
      * `mode == "gkd"` (on-policy student rollout): `1.0 * JSD` (zero CE on student's own tokens)
"""

from __future__ import annotations

import argparse
import gc
import json
import math
import os
import random
import time
from pathlib import Path
from typing import Any

if "HF_HOME" not in os.environ:
    default_cache = Path("artifacts/hf_cache")
    if default_cache.exists():
        os.environ["HF_HOME"] = str(default_cache.resolve())
os.environ.setdefault("HF_HUB_OFFLINE", "1")


def load_jsonl(p: Path) -> list[dict[str, Any]]:
    return [json.loads(line) for line in p.read_text(encoding="utf-8").splitlines() if line.strip()]


def encode_kd_row(tok: Any, row: dict[str, Any], max_len: int) -> tuple[list[int], list[int], bool] | None:
    """Encode a distillation row under MiLMMT's strict no-BOS contract."""
    prompt_ids = tok.encode(row["instruction"], add_special_tokens=False)
    target_ids = tok.encode(row["output"], add_special_tokens=False) + [tok.eos_token_id]
    if not prompt_ids or not target_ids:
        return None
    full_ids = prompt_ids + target_ids
    if len(full_ids) > max_len:
        return None
    labels = [-100] * len(prompt_ids) + target_ids
    is_gkd = row.get("mode") == "gkd"
    return full_ids, labels, is_gkd


def compute_topk_tail_jsd(
    t_logits: Any,
    s_logits: Any,
    student_vocab: int,
    top_k: int = 64,
    temp: float = 1.5,
    eps: float = 1e-7,
) -> tuple[Any, Any]:
    """Compute exact (K+1)-bin Top-K + Tail Generalized JSD (scaled by T^2) and teacher top-1 IDs.

    Works safely even when `t_logits.shape[-1] > student_vocab` (e.g., 4B's 262,208 vs 1B's 262,144).
    """
    import torch
    import torch.nn.functional as F

    k_eff = min(top_k, student_vocab)
    t_vocab_logits = t_logits[:, :student_vocab].float()
    with torch.no_grad():
        t_probs_full = F.softmax(t_vocab_logits / temp, dim=-1)
        t_topk_p, topk_idx = torch.topk(t_probs_full, k=k_eff, dim=-1)
        t_tail_p = (1.0 - t_topk_p.sum(dim=-1, keepdim=True)).clamp(min=eps)
        p_t = torch.cat([t_topk_p.clamp(min=eps), t_tail_p], dim=-1)
        p_t = p_t / p_t.sum(dim=-1, keepdim=True)
        t_top1 = topk_idx[:, 0]

    s_log_p_full = F.log_softmax(s_logits.float() / temp, dim=-1)
    s_topk_p = s_log_p_full.gather(-1, topk_idx).exp()
    s_tail_p = (1.0 - s_topk_p.sum(dim=-1, keepdim=True)).clamp(min=eps)
    p_s = torch.cat([s_topk_p.clamp(min=eps), s_tail_p], dim=-1)
    p_s = p_s / p_s.sum(dim=-1, keepdim=True)

    m = (0.5 * (p_t + p_s)).clamp(min=eps)
    log_m = m.log()
    kl_t_m = (p_t * (p_t.log() - log_m)).sum(dim=-1)
    kl_s_m = (p_s * (p_s.log() - log_m)).sum(dim=-1)
    jsd_loss = (0.5 * (kl_t_m + kl_s_m)).mean() * (temp * temp)
    return jsd_loss, t_top1


def get_teacher_text_backbone_and_head(teacher: Any) -> tuple[Any, Any]:
    """Return `(text_backbone_module, lm_head_module)` for Gemma3ForConditionalGeneration or CausalLM."""
    lm_head = teacher.get_output_embeddings()
    if hasattr(teacher, "model") and hasattr(teacher.model, "language_model"):
        backbone = teacher.model.language_model
    elif hasattr(teacher, "language_model"):
        backbone = teacher.language_model
    else:
        backbone = teacher.model
    return backbone, lm_head


def main() -> int:
    import torch
    import torch.nn.functional as F
    from peft import LoraConfig, get_peft_model
    from transformers import AutoModelForCausalLM, AutoTokenizer, Gemma3ForConditionalGeneration, get_cosine_schedule_with_warmup

    ap = argparse.ArgumentParser(description="True Online Top-K Logit Distillation (4B -> 1B).")
    ap.add_argument("--teacher-dir", required=True)
    ap.add_argument("--student-dir", required=True)
    ap.add_argument("--data-jsonl", required=True)
    ap.add_argument("--out-dir", required=True)
    ap.add_argument("--lora-r", type=int, default=32)
    ap.add_argument("--lora-alpha", type=int, default=64)
    ap.add_argument("--top-k", type=int, default=64)
    ap.add_argument("--temp", type=float, default=1.5)
    ap.add_argument("--ce-alpha", type=float, default=0.20)
    ap.add_argument("--lr", type=float, default=4.0e-5)
    ap.add_argument("--epochs", type=float, default=1.0)
    ap.add_argument("--grad-accum", type=int, default=32)
    ap.add_argument("--max-len", type=int, default=384)
    ap.add_argument("--seed", type=int, default=20261131)
    args = ap.parse_args()

    random.seed(args.seed)
    torch.manual_seed(args.seed)
    torch.cuda.manual_seed_all(args.seed)
    device = torch.device("cuda")

    out_dir = Path(args.out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)

    tok = AutoTokenizer.from_pretrained(args.student_dir, local_files_only=True)
    raw_rows = load_jsonl(Path(args.data_jsonl))
    encoded = []
    skipped = 0
    for r in raw_rows:
        item = encode_kd_row(tok, r, args.max_len)
        if item is None:
            skipped += 1
        else:
            encoded.append(item)
    n_gkd = sum(1 for _, _, g in encoded if g)
    print(f"Encoded {len(encoded)} rows (tf={len(encoded)-n_gkd}, gkd={n_gkd}, skipped={skipped})", flush=True)

    print(f"Loading 4B Teacher (bf16) from {args.teacher_dir}...", flush=True)
    teacher = Gemma3ForConditionalGeneration.from_pretrained(
        args.teacher_dir, dtype=torch.bfloat16, device_map="cpu", local_files_only=True
    )
    if hasattr(teacher, "model"):
        if hasattr(teacher.model, "vision_tower"):
            teacher.model.vision_tower = None
        if hasattr(teacher.model, "multi_modal_projector"):
            teacher.model.multi_modal_projector = None
    gc.collect()
    teacher.to(device)
    teacher.eval()
    for p in teacher.parameters():
        p.requires_grad_(False)
    t_backbone, t_lm_head = get_teacher_text_backbone_and_head(teacher)
    print(f"Teacher loaded on CUDA: {torch.cuda.memory_allocated() / 1024**3:.2f} GiB", flush=True)

    print(f"Loading 1B Student (bf16) from {args.student_dir}...", flush=True)
    student = AutoModelForCausalLM.from_pretrained(
        args.student_dir, dtype=torch.bfloat16, device_map="cuda", local_files_only=True
    )
    student.config.use_cache = False
    student.gradient_checkpointing_enable(gradient_checkpointing_kwargs={"use_reentrant": False})
    lora_cfg = LoraConfig(
        r=args.lora_r,
        lora_alpha=args.lora_alpha,
        lora_dropout=0.05,
        bias="none",
        task_type="CAUSAL_LM",
        target_modules=["q_proj", "k_proj", "v_proj", "o_proj", "gate_proj", "up_proj", "down_proj"],
    )
    student = get_peft_model(student, lora_cfg)
    student.print_trainable_parameters()
    student_vocab = student.config.vocab_size
    print(f"Teacher+Student on CUDA: {torch.cuda.memory_allocated() / 1024**3:.2f} GiB (vocab={student_vocab})", flush=True)

    optimizer = torch.optim.AdamW(
        [p for p in student.parameters() if p.requires_grad],
        lr=args.lr,
        betas=(0.9, 0.95),
        weight_decay=0.01,
    )

    total_samples = int(len(encoded) * args.epochs)
    total_steps = math.ceil(total_samples / args.grad_accum)
    warmup_steps = max(1, int(total_steps * 0.05))
    scheduler = get_cosine_schedule_with_warmup(optimizer, warmup_steps, total_steps)

    schedule = []
    full_epochs = int(args.epochs)
    rem = args.epochs - full_epochs
    for _ in range(full_epochs):
        ep_items = list(encoded)
        random.shuffle(ep_items)
        schedule.extend(ep_items)
    if rem > 1e-6:
        ep_items = list(encoded)
        random.shuffle(ep_items)
        schedule.extend(ep_items[: int(len(ep_items) * rem)])

    student.train()
    optimizer.zero_grad(set_to_none=True)
    torch.cuda.reset_peak_memory_stats()

    t0 = time.time()
    step = 0
    acc_loss = acc_jsd = acc_ce = acc_top1_agree = 0.0
    acc_cnt = 0
    log_history = []

    s_backbone = student.base_model.model.model
    s_lm_head = student.base_model.model.lm_head

    for idx, (full_ids, labels, is_gkd) in enumerate(schedule, 1):
        input_ids = torch.tensor([full_ids], dtype=torch.long, device=device)
        lbl = torch.tensor([labels], dtype=torch.long, device=device)
        shift_labels = lbl[0, 1:]
        valid_mask = shift_labels != -100
        if not valid_mask.any():
            continue
        tgt_labels = shift_labels[valid_mask]

        with torch.no_grad():
            t_out = t_backbone(input_ids=input_ids, use_cache=False)
            t_hid = t_out.last_hidden_state[0, :-1][valid_mask]
            t_logits = t_lm_head(t_hid)
            del t_out, t_hid

        s_out = s_backbone(input_ids=input_ids, use_cache=False)
        s_hid = s_out.last_hidden_state[0, :-1][valid_mask]
        s_logits = s_lm_head(s_hid).float()

        jsd_loss, t_top1 = compute_topk_tail_jsd(
            t_logits, s_logits, student_vocab=student_vocab, top_k=args.top_k, temp=args.temp
        )
        del t_logits

        if is_gkd:
            ce_val = 0.0
            loss = jsd_loss
        else:
            ce_loss = F.cross_entropy(s_logits, tgt_labels)
            ce_val = ce_loss.item()
            loss = (1.0 - args.ce_alpha) * jsd_loss + args.ce_alpha * ce_loss

        (loss / args.grad_accum).backward()

        with torch.no_grad():
            agree = (s_logits.argmax(dim=-1) == t_top1).float().mean().item()

        acc_loss += loss.item()
        acc_jsd += jsd_loss.item()
        acc_ce += ce_val
        acc_top1_agree += agree
        acc_cnt += 1

        if idx % args.grad_accum == 0 or idx == len(schedule):
            torch.nn.utils.clip_grad_norm_(student.parameters(), 1.0)
            optimizer.step()
            scheduler.step()
            optimizer.zero_grad(set_to_none=True)
            step += 1

            if step == 1 or step % 20 == 0 or step == total_steps:
                rec = {
                    "step": step,
                    "total_steps": total_steps,
                    "lr": round(scheduler.get_last_lr()[0], 8),
                    "loss": round(acc_loss / max(acc_cnt, 1), 4),
                    "jsd": round(acc_jsd / max(acc_cnt, 1), 4),
                    "ce": round(acc_ce / max(acc_cnt, 1), 4),
                    "top1_agree": round(acc_top1_agree / max(acc_cnt, 1), 4),
                    "vram_gib": round(torch.cuda.max_memory_allocated() / 1024**3, 2),
                    "elapsed_s": round(time.time() - t0, 1),
                }
                log_history.append(rec)
                print(json.dumps(rec), flush=True)
                acc_loss = acc_jsd = acc_ce = acc_top1_agree = 0.0
                acc_cnt = 0

    adapter_dir = out_dir / "adapter"
    student.save_pretrained(adapter_dir)
    tok.save_pretrained(adapter_dir)

    summary = {
        "teacher_dir": args.teacher_dir,
        "student_dir": args.student_dir,
        "samples": len(encoded),
        "gkd_samples": n_gkd,
        "tf_samples": len(encoded) - n_gkd,
        "top_k": args.top_k,
        "temp": args.temp,
        "ce_alpha": args.ce_alpha,
        "lora_r": args.lora_r,
        "lora_alpha": args.lora_alpha,
        "lr": args.lr,
        "epochs": args.epochs,
        "steps": step,
        "peak_vram_bytes": int(torch.cuda.max_memory_allocated()),
        "elapsed_seconds": round(time.time() - t0, 2),
        "log_history": log_history,
    }
    (out_dir / "kd_summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print(f"Online Top-K KD complete in {summary['elapsed_seconds']}s, peak VRAM {summary['peak_vram_bytes']/1024**3:.2f} GiB -> {adapter_dir}", flush=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
