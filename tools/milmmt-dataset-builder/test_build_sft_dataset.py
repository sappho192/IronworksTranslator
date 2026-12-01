import json
import random
import tempfile
import unittest
from pathlib import Path

from build_sft_dataset import (
    EvalLeakageGuard,
    FastGlossaryMatcher,
    clean_dialogue_text,
    is_valid_parallel,
    render_prompt,
)
from eval_gguf import matches_glossary_target


class BuildSftDatasetTests(unittest.TestCase):
    def test_render_prompt_matches_verified_milmmt_format_without_leading_space(self):
        plain = render_prompt("ja", "ko", "  こんにちは  ")
        self.assertEqual(
            plain,
            "Translate this from Japanese to Korean:\nJapanese: こんにちは\nKorean:",
        )
        with_gl = render_prompt("en", "ko", "Welcome to Limsa Lominsa!", [("Limsa Lominsa", "림사 로민사")])
        self.assertEqual(
            with_gl,
            "Glossary:\nLimsa Lominsa => 림사 로민사\n\n"
            "Translate this from English to Korean:\nEnglish: Welcome to Limsa Lominsa!\nKorean:",
        )
        style_only = render_prompt("en", "ko", "We must depart at once.", style="하십시오체")
        self.assertEqual(
            style_only,
            "Style: 하십시오체\n\n"
            "Translate this from English to Korean:\nEnglish: We must depart at once.\nKorean:",
        )
        style_and_gl = render_prompt(
            "en",
            "ko",
            "Return to the Waking Sands.",
            [("Waking Sands", "모래의 집")],
            style="해요체",
        )
        self.assertEqual(
            style_and_gl,
            "Style: 해요체\nGlossary:\nWaking Sands => 모래의 집\n\n"
            "Translate this from English to Korean:\nEnglish: Return to the Waking Sands.\nKorean:",
        )

    def test_clean_dialogue_text_strips_benign_tags_and_rejects_complex_se_tags(self):
        self.assertEqual(clean_dialogue_text("(-???-)어서 와라."), "어서 와라.")
        self.assertEqual(clean_dialogue_text("<Emphasis>リムサ</Emphasis>へようこそ"), "リムサへようこそ")
        self.assertIsNone(clean_dialogue_text("<If(PlayerParameter(4))>A<Else/>B</If>"))
        self.assertIsNone(clean_dialogue_text("テスト用テキスト"))
        self.assertIsNone(clean_dialogue_text("ああああああ"))
        self.assertIsNone(clean_dialogue_text("はあくどそうな表情をした。"))
        self.assertIsNone(clean_dialogue_text("Player 씨가 모은 이빨은 'UNKNOWN개'"))

    def test_glossary_matcher_katakana_boundary_and_counterfactual_swap(self):
        with tempfile.TemporaryDirectory() as tmp:
            gl_path = Path(tmp) / "glossary.full.json"
            gl_path.write_text(
                json.dumps(
                    {
                        "version": "test",
                        "pairs": {
                            "Japanese->Korean": [
                                {"source": "踊り子", "target": "무도가", "tier": 1, "category": "class_job"},
                                {"source": "ステラ", "target": "스텔라", "tier": 4, "category": "action"},
                                {"source": "コンサポ", "target": "임무 지원", "tier": 2, "category": "system_abbrev"},
                            ]
                        },
                    },
                    ensure_ascii=False,
                ),
                encoding="utf-8",
            )
            curated_path = Path(tmp) / "curated.json"
            curated_path.write_text(
                json.dumps(
                    {
                        "pairs": {
                            "Japanese->Korean": [
                                {"source": "コンサポ", "target": "콘텐츠 서포터", "kr_official": "임무 지원"}
                            ]
                        }
                    },
                    ensure_ascii=False,
                ),
                encoding="utf-8",
            )
            matcher = FastGlossaryMatcher(gl_path)
            matcher.load_divergence_swaps(curated_path)

            # Katakana boundary check: 'ステラ' must NOT match inside 'カステラ'
            self.assertEqual(
                matcher.find_verified_matches("ja", "ko", "カステラと牛乳", "스텔라와 우유"),
                [],
            )

            # Verified match + counterfactual divergence swap (임무 지원 -> 콘텐츠 서포터)
            matches = matcher.find_verified_matches("ja", "ko", "コンサポで入ります", "임무 지원으로 들어갑니다")
            self.assertEqual(matches, [("コンサポ", "임무 지원", "system_abbrev")])
            swapped_tgt, swapped_terms, did_swap = matcher.apply_counterfactual_swap(
                "ja", "ko", "임무 지원으로 들어갑니다", matches, random.Random(1)
            )
            self.assertTrue(did_swap)
            self.assertEqual(swapped_tgt, "콘텐츠 서포터으로 들어갑니다")
            self.assertEqual(swapped_terms, [("コンサポ", "콘텐츠 서포터")])

    def test_eval_leakage_guard_blocks_exact_and_near_duplicates(self):
        with tempfile.TemporaryDirectory() as tmp:
            ev = Path(tmp) / "eval.jsonl"
            ev.write_text(
                json.dumps(
                    {
                        "source_language": "Japanese",
                        "target_language": "Korean",
                        "source_text": "ギアセット20「踊り子」に装備変更しました。",
                    },
                    ensure_ascii=False,
                )
                + "\n",
                encoding="utf-8",
            )
            guard = EvalLeakageGuard(ev, jaccard_threshold=0.70)
            self.assertTrue(guard.is_leaked("ja", "ko", "ギアセット20「踊り子」に装備変更しました。"))
            self.assertTrue(guard.is_leaked("ja", "ko", "ギアセット21「踊り子」に装備変更しました。"))
            self.assertFalse(guard.is_leaked("ja", "ko", "全く別の文章です。"))

    def test_is_valid_parallel(self):
        self.assertTrue(is_valid_parallel("ja", "ko", "こんにちは", "안녕하세요"))
        self.assertFalse(is_valid_parallel("ja", "ko", "攻略手帳", "攻略帳"))
        self.assertFalse(is_valid_parallel("en", "ko", "ゴールドソーサー", "골드 소서"))

    def test_eval_matches_glossary_target_preserves_word_space_boundaries(self):
        # Regression: stripping spaces previously turned "로민사 공중" into "로민사공중" and failed.
        self.assertTrue(
            matches_glossary_target(
                "꼭대기에는 제독이 지휘실을 두고 로민사 공중, 육지, 해양을 감시하고 있습니다.",
                "로민사",
            )
        )
        self.assertTrue(matches_glossary_target("골드소서에서 만나요.", "골드 소서"))
        self.assertTrue(matches_glossary_target("골드 소서에 도착했습니다.", "골드 소서"))
        self.assertFalse(matches_glossary_target("골드소서러를 만났습니다.", "골드 소서"))

    def test_korean_reverse_glossary_matcher_enforces_hangul_boundaries(self):
        with tempfile.TemporaryDirectory() as tmp:
            gl_path = Path(tmp) / "glossary.full.json"
            gl_path.write_text(
                json.dumps(
                    {
                        "version": "test",
                        "pairs": {
                            "English->Korean": [
                                {"source": "Dancer", "target": "무도가", "tier": 1, "category": "class_job"},
                                {"source": "Aetheryte", "target": "에테라이트", "tier": 1, "category": "place_name"},
                                {"source": "Illusion", "target": "환영", "tier": 1, "category": "status"},
                            ]
                        },
                    },
                    ensure_ascii=False,
                ),
                encoding="utf-8",
            )
            matcher = FastGlossaryMatcher(gl_path)
            # Valid Korean particle boundary passes
            self.assertEqual(
                matcher.find_verified_matches("ko", "en", "에테라이트에서 무도가로 만나요.", "Meet as Dancer at Aetheryte."),
                [("에테라이트", "Aetheryte", "place_name"), ("무도가", "Dancer", "class_job")],
            )
            # Compound verb "환영합니다" must NOT false-match "환영"
            self.assertEqual(
                matcher.find_verified_matches("ko", "en", "환영합니다!", "Welcome to Illusion!"),
                [],
            )

    def test_english_all_uppercase_acronyms_require_exact_case(self):
        with tempfile.TemporaryDirectory() as tmp:
            gl_path = Path(tmp) / "glossary.full.json"
            gl_path.write_text(
                json.dumps(
                    {
                        "version": "test",
                        "pairs": {
                            "English->Korean": [
                                {"source": "GATE", "target": "돌발 게임", "tier": 1, "category": "system_core"},
                                {"source": "FATE", "target": "돌발 임무", "tier": 1, "category": "system_core"},
                                {"source": "Aetheryte", "target": "에테라이트", "tier": 1, "category": "system_core"},
                            ]
                        },
                    },
                    ensure_ascii=False,
                ),
                encoding="utf-8",
            )
            matcher = FastGlossaryMatcher(gl_path)
            # Lowercase/title-case "Gate" and "fate" must NOT trigger all-caps acronyms
            self.assertEqual(
                matcher.find_verified_matches(
                    "en",
                    "ko",
                    "Walk to the Gate to face your fate at the aetheryte.",
                    "에테라이트에서 돌발 게임과 돌발 임무를 만나세요.",
                ),
                [("Aetheryte", "에테라이트", "system_core")],
            )
            # True all-caps GATE and plural FATEs match cleanly
            self.assertEqual(
                matcher.find_verified_matches(
                    "en",
                    "ko",
                    "Play the GATE and clear two FATEs!",
                    "돌발 게임을 즐기고 돌발 임무 두 개를 완료하세요!",
                ),
                [
                    ("GATE", "돌발 게임", "system_core"),
                    ("FATE", "돌발 임무", "system_core"),
                ],
            )


if __name__ == "__main__":
    unittest.main()
