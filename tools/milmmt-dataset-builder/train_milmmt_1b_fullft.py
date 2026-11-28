#!/usr/bin/env python3
"""Full-FT 6-Direction Capacity Reallocation Trainer for MiLMMT-46-1B-v1.0.

Freezes `embed_tokens` / `lm_head` (302M tied embedding table) and trains ALL 26 Transformer
decoder layers + final norm (698M parameters = 53x more capacity than LoRA r=16) in bf16,
reallocating unused 40-language capacity exclusively into JA/EN/DE/FR <-> KO + FFXIV +
8-register style + glossary.

Uses `MaskedLMTrainer` to project `lm_head` strictly on unmasked target tokens (`labels != -100`),
cutting 262k-vocab fp32 logit memory by ~2.4 GiB/batch (peak ~6.80 GiB on RTX 4080 SUPER).
"""

from __future__ import annotations

import argparse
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


def load_jsonl(path: Path) -> list[dict[str, Any]]:
    return [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines() if line.strip()]


def is_frozen_embed_param(name: str) -> bool:
    """Return True for tied embedding / lm_head weights that stay frozen during Full-FT."""
    return "embed_tokens" in name or "lm_head" in name


def encode_sft_pair(tokenizer: Any, instruction: str, output: str, max_len: int = 384) -> tuple[list[int], list[int]] | None:
    """Encode (instruction, output) with strict MiLMMT no-BOS contract and prompt masking."""
    eos_id = tokenizer.eos_token_id
    assert eos_id is not None
    p_ids = tokenizer.encode(instruction, add_special_tokens=False)
    t_ids = tokenizer.encode(output, add_special_tokens=False) + [eos_id]
    ids = p_ids + t_ids
    if len(ids) > max_len or len(p_ids) == 0 or len(t_ids) < 2:
        return None
    return ids, [-100] * len(p_ids) + t_ids


def right_pad_batch(features: list[dict[str, list[int]]], pad_id: int) -> tuple[list[list[int]], list[list[int]], list[list[int]]]:
    """Right-pad input_ids, attention_mask, and labels to the next multiple of 8."""
    max_l = max(len(f["input_ids"]) for f in features)
    max_l = ((max_l + 7) // 8) * 8
    ids, mask, labs = [], [], []
    for f in features:
        pad_n = max_l - len(f["input_ids"])
        ids.append(f["input_ids"] + [pad_id] * pad_n)
        mask.append(f["attention_mask"] + [0] * pad_n)
        labs.append(f["labels"] + [-100] * pad_n)
    return ids, mask, labs


def main() -> int:
    import torch
    from torch.utils.data import Dataset
    from transformers import AutoModelForCausalLM, AutoTokenizer, Trainer, TrainingArguments

    class MiLMMTSftDataset(Dataset):
        def __init__(self, rows: list[dict[str, Any]], tokenizer: Any, max_len: int = 384) -> None:
            self.examples: list[tuple[list[int], list[int]]] = []
            skipped = 0
            for r in rows:
                encoded = encode_sft_pair(tokenizer, r["instruction"], r["output"], max_len=max_len)
                if encoded is None:
                    skipped += 1
                    continue
                self.examples.append(encoded)
            self.lengths = [len(x[0]) for x in self.examples]
            self.skipped = skipped

        def __len__(self) -> int:
            return len(self.examples)

        def __getitem__(self, idx: int) -> dict[str, list[int]]:
            ids, labs = self.examples[idx]
            return {"input_ids": ids, "attention_mask": [1] * len(ids), "labels": labs}

    class RightPadCollator:
        def __init__(self, pad_id: int) -> None:
            self.pad_id = pad_id

        def __call__(self, features: list[dict[str, list[int]]]) -> dict[str, torch.Tensor]:
            ids, mask, labs = right_pad_batch(features, self.pad_id)
            return {
                "input_ids": torch.tensor(ids, dtype=torch.long),
                "attention_mask": torch.tensor(mask, dtype=torch.long),
                "labels": torch.tensor(labs, dtype=torch.long),
            }

    class MaskedLMTrainer(Trainer):
        """Project lm_head strictly on unmasked target tokens (saves ~2.4 GiB VRAM on 262k vocab)."""

        def compute_loss(self, model, inputs, return_outputs=False, num_items_in_batch=None):
            labels = inputs["labels"]
            outputs = model.model(
                input_ids=inputs["input_ids"],
                attention_mask=inputs["attention_mask"],
                use_cache=False,
            )
            hidden = outputs[0][:, :-1, :]
            shift_labels = labels[:, 1:]
            mask = shift_labels != -100
            active_hidden = hidden[mask]
            active_labels = shift_labels[mask]
            logits = model.lm_head(active_hidden).float()
            loss = torch.nn.functional.cross_entropy(logits, active_labels)
            return (loss, outputs) if return_outputs else loss

    parser = argparse.ArgumentParser(description="Full-FT 698M transformer layers of MiLMMT-46-1B.")
    parser.add_argument("--model-id", default="xiaomi-research/MiLMMT-46-1B-v1.0")
    parser.add_argument("--train-jsonl", type=Path, required=True)
    parser.add_argument("--val-jsonl", type=Path, required=True)
    parser.add_argument("--out-dir", type=Path, required=True)
    parser.add_argument("--epochs", type=float, default=2.0)
    parser.add_argument("--lr", type=float, default=1.5e-5)
    parser.add_argument("--batch-size", type=int, default=4)
    parser.add_argument("--grad-accum", type=int, default=16)
    parser.add_argument("--max-len", type=int, default=384)
    parser.add_argument("--vram-fraction", type=float, default=0.84)
    parser.add_argument("--seed", type=int, default=42)
    args = parser.parse_args()

    t0 = time.time()
    random.seed(args.seed)
    torch.manual_seed(args.seed)
    assert torch.cuda.is_available()
    if 0.1 <= args.vram_fraction <= 0.95:
        torch.cuda.set_per_process_memory_fraction(args.vram_fraction, 0)

    tokenizer = AutoTokenizer.from_pretrained(args.model_id, trust_remote_code=True, local_files_only=True)
    if tokenizer.pad_token_id is None:
        tokenizer.pad_token_id = tokenizer.eos_token_id

    train_rows = load_jsonl(args.train_jsonl)
    val_rows = load_jsonl(args.val_jsonl)
    train_ds = MiLMMTSftDataset(train_rows, tokenizer, max_len=args.max_len)
    val_ds = MiLMMTSftDataset(val_rows, tokenizer, max_len=args.max_len)
    print(f"Dataset: train={len(train_ds):,} (skipped={train_ds.skipped}), val={len(val_ds):,}")

    model = AutoModelForCausalLM.from_pretrained(
        args.model_id,
        dtype=torch.bfloat16,
        device_map="auto",
        attn_implementation="sdpa",
        trust_remote_code=True,
        local_files_only=True,
    )
    model.config.use_cache = False
    model.gradient_checkpointing_enable(gradient_checkpointing_kwargs={"use_reentrant": False})

    trainable = 0
    frozen = 0
    for name, p in model.named_parameters():
        if is_frozen_embed_param(name):
            p.requires_grad = False
            frozen += p.numel()
        else:
            p.requires_grad = True
            trainable += p.numel()
    print(f"Full-FT 1B params: trainable={trainable:,} ({trainable/(trainable+frozen)*100:.1f}%), frozen_embed={frozen:,}")

    eff_bs = args.batch_size * args.grad_accum
    est_steps = max(1, int(math.ceil(len(train_ds) / eff_bs) * args.epochs))
    warmup = max(20, int(est_steps * 0.05))

    train_args = TrainingArguments(
        output_dir=str(args.out_dir / "checkpoints"),
        per_device_train_batch_size=args.batch_size,
        gradient_accumulation_steps=args.grad_accum,
        per_device_eval_batch_size=args.batch_size,
        learning_rate=args.lr,
        lr_scheduler_type="cosine",
        warmup_steps=warmup,
        num_train_epochs=args.epochs,
        bf16=True,
        weight_decay=0.01,
        max_grad_norm=1.0,
        logging_steps=25,
        eval_strategy="steps",
        eval_steps=300,
        save_strategy="steps",
        save_steps=600,
        save_total_limit=1,
        dataloader_num_workers=0,
        report_to="none",
        optim="adamw_torch_fused",
        seed=args.seed,
    )

    trainer = MaskedLMTrainer(
        model=model,
        args=train_args,
        train_dataset=train_ds,
        eval_dataset=val_ds,
        data_collator=RightPadCollator(tokenizer.pad_token_id),
    )

    train_res = trainer.train()
    eval_res = trainer.evaluate()

    final_dir = args.out_dir / "merged"
    final_dir.mkdir(parents=True, exist_ok=True)
    model.save_pretrained(str(final_dir), safe_serialization=True)
    tokenizer.save_pretrained(str(final_dir))

    peak_vram = torch.cuda.max_memory_allocated()
    summary = {
        "mode": "full_ft_transformer_only",
        "model_id": args.model_id,
        "trainable_params": trainable,
        "frozen_embed_params": frozen,
        "train_examples": len(train_ds),
        "skipped_over_max_len": train_ds.skipped,
        "val_examples": len(val_ds),
        "train_steps": int(train_res.global_step),
        "train_loss": float(train_res.training_loss),
        "eval_loss": float(eval_res["eval_loss"]),
        "lr": args.lr,
        "epochs": args.epochs,
        "peak_vram_bytes": peak_vram,
        "elapsed_seconds": round(time.time() - t0, 2),
    }
    (args.out_dir / "train_summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(summary, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
