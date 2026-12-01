#!/usr/bin/env python3
"""Automated tests for tools/bawsaq-restoration/b1-graph-patch-manifest.json and verify_b1_manifest.py."""
import copy
import json
import sys
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO_ROOT = HERE.parents[1]
TOOLS_DIR = REPO_ROOT / "tools"
for p in (str(HERE), str(TOOLS_DIR)):
    if p not in sys.path:
        sys.path.insert(0, p)

from ysc_tool import YSC  # noqa: E402
from ysc_disasm import Disassembler  # noqa: E402
from verify_b1_manifest import verify_manifest  # noqa: E402


class TestB1Manifest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.manifest = json.loads((HERE / "b1-graph-patch-manifest.json").read_text(encoding="utf-8"))
        cls.ysc = YSC(str(REPO_ROOT / cls.manifest["source_ysc"]["path"]))
        cls.disasm = Disassembler(cls.ysc, opcode_table=cls.manifest["source_ysc"]["opcode_table"])

    def test_valid_manifest_passes(self):
        summary = verify_manifest(self.manifest, ysc=self.ysc, disasm=self.disasm)
        self.assertEqual(summary["page_index"], 191)
        self.assertEqual(summary["patch_count"], 2)
        self.assertEqual(summary["signatures"]["b1_sig_func9487"], "0x2fe367")
        self.assertEqual(summary["signatures"]["b1_sig_func9491"], "0x2fee4a")
        self.assertEqual(summary["functions"]["func_9487"]["blocks_verified"], 24)
        self.assertEqual(summary["functions"]["func_9491"]["blocks_verified"], 24)
        for fn_info in summary["functions"].values():
            for _, depth in fn_info["leave_depths"]:
                self.assertEqual(depth, 0)

    def test_rejects_wrong_sha256(self):
        m = copy.deepcopy(self.manifest)
        m["source_ysc"]["sha256"] = "0" * 64
        with self.assertRaises(AssertionError):
            verify_manifest(m, ysc=self.ysc, disasm=self.disasm)

    def test_rejects_wrong_original_bytes(self):
        m = copy.deepcopy(self.manifest)
        m["patches"][0]["original_hex"] = "000000"
        m["patches"][0]["original_spaced"] = "00 00 00"
        with self.assertRaises(AssertionError):
            verify_manifest(m, ysc=self.ysc, disasm=self.disasm)

    def test_rejects_non_unique_signature(self):
        m = copy.deepcopy(self.manifest)
        m["signatures"][0]["hex"] = "3800"
        m["signatures"][0]["spaced_hex"] = "38 00"
        m["signatures"][0]["length"] = 2
        m["signatures"][0]["end_pc"] = hex(int(m["signatures"][0]["start_pc"], 16) + 2)
        with self.assertRaises(AssertionError):
            verify_manifest(m, ysc=self.ysc, disasm=self.disasm)

    def test_rejects_wrong_page(self):
        m = copy.deepcopy(self.manifest)
        m["expected_page"]["page_index"] = 190
        with self.assertRaises(AssertionError):
            verify_manifest(m, ysc=self.ysc, disasm=self.disasm)

    def test_rejects_neighbor_boundary_corruption(self):
        m = copy.deepcopy(self.manifest)
        # Replace 2-byte IOFFSET_U8_LOAD at 0x2FEE56 with 3-byte GLOBAL_U16 (0x52) truncated to 2 bytes,
        # which consumes the following JZ opcode and corrupts instruction boundaries.
        m["patches"][1]["patched_hex"] = "5200"
        m["patches"][1]["patched_spaced"] = "52 00"
        m["patches"][1]["patched_ops"] = ["GLOBAL_U16"]
        with self.assertRaises((AssertionError, ValueError)):
            verify_manifest(m, ysc=self.ysc, disasm=self.disasm)

    def test_rejects_unbalanced_jz_to_j_at_func9491(self):
        m = copy.deepcopy(self.manifest)
        # Naive Variant-A style JZ->J at 0x2FEE58 leaves .f_8 on the stack (depth 1 instead of 0)
        m["patches"][1] = {
            "id": "bad_jz_to_j_func9491",
            "func_index": 9491,
            "pc": "0x2FEE58",
            "page_index": 191,
            "in_page_offset": "0x2E58",
            "sys_offset": "0x306E58",
            "length": 3,
            "original_hex": "560f00",
            "original_spaced": "56 0F 00",
            "original_op": "JZ",
            "original_desc": "JZ -> 0x2FEE6A",
            "patched_hex": "550f00",
            "patched_spaced": "55 0F 00",
            "patched_ops": ["J"],
            "stack_delta_original": -1,
            "stack_delta_patched": -1,
            "prev_insn": {"pc": "0x2FEE56", "length": 2, "op": "IOFFSET_U8_LOAD"},
            "next_insn": {"pc": "0x2FEE5B", "length": 2, "op": "LOCAL_U8_LOAD"},
        }
        with self.assertRaisesRegex(AssertionError, "non-zero LEAVE stack depths|stack delta"):
            verify_manifest(m, ysc=self.ysc, disasm=self.disasm)

    def test_rejects_unbalanced_nop_slide_at_func9487(self):
        m = copy.deepcopy(self.manifest)
        # Replacing IEQ_JZ at 0x2FE371 with 3x NOP instead of DROP;DROP;NOP leaves 2 items on stack
        m["patches"][0]["patched_hex"] = "000000"
        m["patches"][0]["patched_spaced"] = "00 00 00"
        m["patches"][0]["patched_ops"] = ["NOP", "NOP", "NOP"]
        with self.assertRaisesRegex(AssertionError, "computed stack delta|non-zero LEAVE stack depths"):
            verify_manifest(m, ysc=self.ysc, disasm=self.disasm)

    def test_rejects_cfg_imbalance_even_if_manifest_stack_delta_lies(self):
        m = copy.deepcopy(self.manifest)
        # Even if manifest falsely declares stack_delta_original == stack_delta_patched == 0,
        # the full-function CFG stack simulator rejects the 2 extra items reaching LEAVE.
        m["patches"][0]["patched_hex"] = "000000"
        m["patches"][0]["patched_spaced"] = "00 00 00"
        m["patches"][0]["patched_ops"] = ["NOP", "NOP", "NOP"]
        m["patches"][0]["stack_delta_original"] = 0
        m["patches"][0]["stack_delta_patched"] = 0
        with self.assertRaisesRegex(AssertionError, "non-zero LEAVE stack depths"):
            verify_manifest(m, ysc=self.ysc, disasm=self.disasm)


if __name__ == "__main__":
    unittest.main()
