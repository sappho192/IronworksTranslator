#!/usr/bin/env python3
"""Base <-> Full-FT Model Soup interpolator (uniform or layer-wise alpha) for MiLMMT-46.

Interpolates `W_merged(l) = (1 - alpha(l)) * W_base(l) + alpha(l) * W_ft(l)` in fp32 and casts back
to bf16. Intended for dense Full-FT checkpoints trained with frozen `embed_tokens` so both models
share an identical embedding space (`embed_tokens max_abs_diff == 0.0`).
"""

from __future__ import annotations

import argparse
import os
import re
import shutil
import time
from pathlib import Path

if "HF_HOME" not in os.environ:
    default_cache = Path("artifacts/hf_cache")
    if default_cache.exists():
        os.environ["HF_HOME"] = str(default_cache.resolve())
os.environ.setdefault("HF_HUB_OFFLINE", "1")

LAYER_RE = re.compile(r"model\.layers\.(\d+)\.")


def compute_soup_alpha(name: str, alpha_low: float, alpha_high: float, num_layers: int) -> float:
    """Return interpolation alpha for a given parameter tensor name."""
    if "embed_tokens" in name or "lm_head" in name:
        return 1.0
    m = LAYER_RE.search(name)
    if m:
        idx = int(m.group(1))
        if num_layers <= 1:
            return alpha_high
        frac = idx / (num_layers - 1)
        return alpha_low + (alpha_high - alpha_low) * frac
    return alpha_high


def parse_soup_spec(spec: str) -> tuple[str, float, float]:
    """Parse `<tag>:<alpha_low>:<alpha_high>` CLI spec."""
    parts = spec.split(":")
    if len(parts) != 3:
        raise ValueError(f"Invalid soup spec '{spec}'; expected '<tag>:<alpha_low>:<alpha_high>'")
    tag, lo_s, hi_s = parts
    lo, hi = float(lo_s), float(hi_s)
    if not (0.0 <= lo <= 1.0 and 0.0 <= hi <= 1.0):
        raise ValueError(f"Soup alphas must be in [0.0, 1.0], got {lo}, {hi}")
    return tag, lo, hi


def main() -> int:
    import torch
    from transformers import AutoModelForCausalLM, AutoTokenizer

    ap = argparse.ArgumentParser(description="Interpolate base and Full-FT checkpoints (Model Soup).")
    ap.add_argument("--base-model", default="xiaomi-research/MiLMMT-46-1B-v1.0")
    ap.add_argument("--ft-dir", required=True)
    ap.add_argument("--out-root", required=True)
    ap.add_argument(
        "--specs",
        nargs="+",
        default=["a80:0.80:0.80"],
        help="List of '<tag>:<alpha_low>:<alpha_high>' interpolation specs.",
    )
    args = ap.parse_args()

    t0 = time.time()
    print(f"[soup] loading base={args.base_model} and ft={args.ft_dir} in bf16 on CPU...")
    base_model = AutoModelForCausalLM.from_pretrained(
        args.base_model, dtype=torch.bfloat16, device_map="cpu", local_files_only=True
    )
    ft_model = AutoModelForCausalLM.from_pretrained(
        args.ft_dir, dtype=torch.bfloat16, device_map="cpu", local_files_only=True
    )
    tok = AutoTokenizer.from_pretrained(args.ft_dir, local_files_only=True)

    base_sd = {k: v.clone() for k, v in base_model.state_dict().items()}
    ft_sd = {k: v.clone() for k, v in ft_model.state_dict().items()}
    if set(base_sd.keys()) != set(ft_sd.keys()):
        raise RuntimeError("State dict key mismatch between base and Full-FT checkpoints.")

    num_layers = base_model.config.num_hidden_layers
    emb_diff = (base_sd["model.embed_tokens.weight"].float() - ft_sd["model.embed_tokens.weight"].float()).abs().max().item()
    print(f"[soup] num_layers={num_layers}, embed_tokens max_abs_diff={emb_diff:.6f} ({time.time() - t0:.1f}s)")

    out_root = Path(args.out_root)
    out_root.mkdir(parents=True, exist_ok=True)

    for spec in args.specs:
        tag, lo, hi = parse_soup_spec(spec)
        t1 = time.time()
        out_dir = out_root / tag
        if out_dir.exists():
            shutil.rmtree(out_dir)
        out_dir.mkdir(parents=True, exist_ok=True)

        merged_sd = {}
        for k in base_sd.keys():
            a = compute_soup_alpha(k, lo, hi, num_layers)
            if a == 1.0:
                merged_sd[k] = ft_sd[k].clone()
            elif a == 0.0:
                merged_sd[k] = base_sd[k].clone()
            else:
                w = (1.0 - a) * base_sd[k].float() + a * ft_sd[k].float()
                merged_sd[k] = w.to(torch.bfloat16)

        ft_model.load_state_dict(merged_sd, strict=True)
        ft_model.save_pretrained(out_dir, safe_serialization=True)
        tok.save_pretrained(out_dir)
        print(f"[soup] saved {tag} ({lo:.2f}->{hi:.2f}) -> {out_dir} ({time.time() - t1:.1f}s)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
