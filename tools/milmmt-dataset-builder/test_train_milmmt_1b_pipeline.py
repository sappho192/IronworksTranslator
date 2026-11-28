#!/usr/bin/env python3
"""Unit tests for pure helpers in the 1B Full-FT, Model Soup, and Online Top-K KD pipeline."""

from __future__ import annotations

import sys
import unittest
from pathlib import Path

import torch

sys.path.insert(0, str(Path(__file__).resolve().parent))
from soup_fullft_layerwise import compute_soup_alpha, parse_soup_spec  # noqa: E402
from train_milmmt_1b_fullft import encode_sft_pair, is_frozen_embed_param, right_pad_batch  # noqa: E402
from train_milmmt_online_kd import compute_topk_tail_jsd, encode_kd_row  # noqa: E402


class _DummyTokenizer:
    eos_token_id = 1
    bos_token_id = 2

    def encode(self, text: str, add_special_tokens: bool = True) -> list[int]:
        assert not add_special_tokens, "MiLMMT trainers must never add special tokens"
        return [10 + (ord(ch) % 90) for ch in text]


class TrainMilmmt1BPipelineTests(unittest.TestCase):
    def test_fullft_frozen_embed_predicate_and_encoding(self):
        self.assertTrue(is_frozen_embed_param("model.embed_tokens.weight"))
        self.assertTrue(is_frozen_embed_param("lm_head.weight"))
        self.assertFalse(is_frozen_embed_param("model.layers.0.self_attn.q_proj.weight"))
        self.assertFalse(is_frozen_embed_param("model.norm.weight"))

        tok = _DummyTokenizer()
        encoded = encode_sft_pair(tok, "PROMPT", "HI", max_len=64)
        self.assertIsNotNone(encoded)
        assert encoded is not None
        ids, labels = encoded
        self.assertEqual(len(ids), 6 + 2 + 1)
        self.assertEqual(labels[:6], [-100] * 6)
        self.assertEqual(labels[-1], tok.eos_token_id)
        self.assertIsNone(encode_sft_pair(tok, "PROMPT", "HI", max_len=5))

        ids_b, mask_b, lab_b = right_pad_batch(
            [
                {"input_ids": ids, "attention_mask": [1] * len(ids), "labels": labels},
                {"input_ids": [11, 12, 1], "attention_mask": [1, 1, 1], "labels": [-100, 12, 1]},
            ],
            pad_id=0,
        )
        self.assertEqual(len(ids_b[0]) % 8, 0)
        self.assertEqual(len(ids_b[0]), len(ids_b[1]))
        self.assertEqual(mask_b[1][-1], 0)
        self.assertEqual(lab_b[1][-1], -100)

    def test_model_soup_alpha_and_spec_parser(self):
        self.assertEqual(parse_soup_spec("a80:0.80:0.80"), ("a80", 0.80, 0.80))
        with self.assertRaises(ValueError):
            parse_soup_spec("bad-spec")
        with self.assertRaises(ValueError):
            parse_soup_spec("over:1.2:1.0")

        self.assertEqual(compute_soup_alpha("model.embed_tokens.weight", 0.7, 1.0, 26), 1.0)
        self.assertAlmostEqual(compute_soup_alpha("model.layers.0.mlp.up_proj.weight", 0.7, 1.0, 26), 0.7)
        self.assertAlmostEqual(compute_soup_alpha("model.layers.25.mlp.up_proj.weight", 0.7, 1.0, 26), 1.0)
        self.assertAlmostEqual(compute_soup_alpha("model.layers.12.self_attn.v_proj.weight", 0.8, 0.8, 26), 0.8)
        self.assertAlmostEqual(compute_soup_alpha("model.norm.weight", 0.7, 0.95, 26), 0.95)

    def test_online_kd_row_encoding_and_topk_tail_jsd(self):
        tok = _DummyTokenizer()
        tf = encode_kd_row(tok, {"instruction": "SRC", "output": "TGT", "mode": "tf"}, max_len=32)
        gkd = encode_kd_row(tok, {"instruction": "SRC", "output": "TGT", "mode": "gkd"}, max_len=32)
        self.assertIsNotNone(tf)
        self.assertIsNotNone(gkd)
        assert tf is not None and gkd is not None
        self.assertFalse(tf[2])
        self.assertTrue(gkd[2])
        self.assertEqual(tf[1][:3], [-100, -100, -100])
        self.assertEqual(tf[1][-1], tok.eos_token_id)

        # Identical distributions -> JSD ~= 0 even when teacher has extra padded vocab columns
        torch.manual_seed(0)
        student_vocab = 64
        s_logits = torch.randn(5, student_vocab, requires_grad=True)
        extra_pad = torch.full((5, 8), 50.0)  # Large logit in 4B multimodal padding region must be ignored!
        t_logits = torch.cat([s_logits.detach(), extra_pad], dim=-1)

        jsd_same, top1 = compute_topk_tail_jsd(t_logits, s_logits, student_vocab=student_vocab, top_k=16, temp=1.5)
        self.assertLess(jsd_same.item(), 1e-5)
        self.assertTrue(torch.equal(top1, s_logits.detach().argmax(dim=-1)))

        # Distinct distributions -> positive JSD with finite non-zero gradients
        s_other = (torch.randn(5, student_vocab) * 2.0).requires_grad_(True)
        jsd_diff, _ = compute_topk_tail_jsd(t_logits, s_other, student_vocab=student_vocab, top_k=16, temp=1.5)
        self.assertGreater(jsd_diff.item(), 1e-3)
        jsd_diff.backward()
        self.assertIsNotNone(s_other.grad)
        assert s_other.grad is not None
        self.assertTrue(torch.isfinite(s_other.grad).all().item())
        self.assertGreater(s_other.grad.abs().sum().item(), 0.0)


if __name__ == "__main__":
    unittest.main()
