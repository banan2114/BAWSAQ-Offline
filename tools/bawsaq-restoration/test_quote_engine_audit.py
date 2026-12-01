import sys
import unittest
from pathlib import Path

SUITE_DIR = Path(__file__).resolve().parent
if str(SUITE_DIR) not in sys.path:
    sys.path.insert(0, str(SUITE_DIR))

from verify_quote_engine_audit import (
    REPO_ROOT,
    _extract_switch_cases,
    _read_stock_catalog,
    _scan_g57379_rw,
    verify_all,
)
from ysc_disasm import Disassembler
from ysc_tool import YSC


class QuoteEngineAuditTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.y_s = YSC(str(REPO_ROOT / "game-scripts/stock_controller1.ysc"))
        cls.d_s = Disassembler(cls.y_s)
        cls.y_a = YSC(str(REPO_ROOT / "game-scripts/appinternet1.ysc"))
        cls.d_a = Disassembler(cls.y_a)
        cls.g57379, cls.g60534 = _read_stock_catalog(cls.d_s)

    def test_verify_all_passes(self) -> None:
        self.assertEqual(verify_all(REPO_ROOT), [])

    def test_catalog_partition_39_bawsaq_41_lcn(self) -> None:
        bawsaq = [i for i, v in self.g57379.items() if v["f_8"] == 1]
        lcn = [i for i, v in self.g57379.items() if v["f_8"] == 0]
        self.assertEqual(len(bawsaq), 39)
        self.assertEqual(len(lcn), 41)
        self.assertEqual(sorted(v["f_35"] for v in (self.g57379[i] for i in bawsaq)), list(range(39)))
        self.assertEqual(sorted(v["f_35"] for v in (self.g57379[i] for i in lcn)), list(range(41)))

    def test_g57379_writers_match_separation_of_concerns(self) -> None:
        rw_s = _scan_g57379_rw(self.d_s)
        rw_a = _scan_g57379_rw(self.d_a)
        self.assertEqual(rw_s[9]["W"], {5, 41, 91, 94})
        self.assertEqual(rw_a[9]["W"], set())
        self.assertEqual(rw_a[13]["W"], set())
        self.assertEqual(rw_a[14]["W"], set())
        self.assertEqual(rw_a[31]["W"], {9490})
        self.assertEqual(rw_a[32]["W"], {9490})
        self.assertEqual(rw_a[33]["W"], {9490})
        self.assertEqual(rw_a[34]["W"], {9490})

    def test_func7_and_func100_switch_targets_are_all_lcn(self) -> None:
        cases_s = _extract_switch_cases(self.d_s, 7)
        cases_a = _extract_switch_cases(self.d_a, 100)
        self.assertEqual(cases_s, cases_a)
        self.assertEqual(len(cases_s), 8)
        for idx in cases_s:
            self.assertEqual(self.g57379[idx]["f_8"], 0)


if __name__ == "__main__":
    unittest.main()
