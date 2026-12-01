#!/usr/bin/env python3
"""Independent bytecode audit verifier for docs/bawsaq-restoration/original-quote-engine-research.md."""

from __future__ import annotations

import struct
import sys
from collections import defaultdict
from pathlib import Path
from typing import Dict, List, Set, Tuple

REPO_ROOT = Path(__file__).resolve().parents[2]
TOOLS_DIR = REPO_ROOT / "tools"
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))

from ysc_disasm import Disassembler, load_crossmap  # noqa: E402
from ysc_tool import YSC  # noqa: E402


def _read_stock_catalog(d_s: Disassembler) -> Tuple[Dict[int, dict], Dict[int, dict]]:
    f107 = d_s.functions[107]
    insns = d_s.instrs[f107["start_i"] : f107["end_i"] + 1]
    g57379: Dict[int, dict] = {}
    g60534: Dict[int, dict] = {}
    stk: List[object] = []

    for ins in insns:
        n = ins.name
        if n == "PUSH_CONST_M1":
            stk.append(-1)
        elif n in (
            "PUSH_CONST_0",
            "PUSH_CONST_1",
            "PUSH_CONST_2",
            "PUSH_CONST_3",
            "PUSH_CONST_4",
            "PUSH_CONST_5",
            "PUSH_CONST_6",
            "PUSH_CONST_7",
        ):
            stk.append(int(n[-1]))
        elif n == "PUSH_CONST_U8":
            stk.append(d_s.code[ins.off + 1])
        elif n == "PUSH_CONST_U8_U8":
            stk.append(d_s.code[ins.off + 1])
            stk.append(d_s.code[ins.off + 2])
        elif n == "PUSH_CONST_U8_U8_U8":
            stk.append(d_s.code[ins.off + 1])
            stk.append(d_s.code[ins.off + 2])
            stk.append(d_s.code[ins.off + 3])
        elif n == "PUSH_CONST_S16":
            stk.append(struct.unpack_from("<h", d_s.code, ins.off + 1)[0])
        elif n == "PUSH_CONST_F":
            stk.append(round(struct.unpack_from("<f", d_s.code, ins.off + 1)[0], 6))
        elif n == "PUSH_CONST_F0":
            stk.append(0.0)
        elif n == "PUSH_CONST_F1":
            stk.append(1.0)
        elif n == "GLOBAL_U16":
            stk.append(("G", ins.global_idx))
        elif n == "ARRAY_U8" and len(stk) >= 2:
            b = stk.pop()
            idx = stk.pop()
            stk.append(("ARR", b, idx, d_s.code[ins.off + 1]))
        elif n == "IOFFSET_U8_STORE" and len(stk) >= 2:
            dst = stk.pop()
            val = stk.pop()
            off = d_s.code[ins.off + 1]
            if isinstance(dst, tuple) and dst[0] == "ARR" and isinstance(idx := dst[2], int):
                if dst[1] == ("G", 57379):
                    g57379.setdefault(idx, {"f_8": 0})[f"f_{off}"] = val
                elif dst[1] == ("G", 60534):
                    g60534.setdefault(idx, {})[f"f_{off}"] = val
        else:
            stk.clear()

    return g57379, g60534


def _scan_g57379_rw(d: Disassembler) -> Dict[int, Dict[str, Set[int]]]:
    rw: Dict[int, Dict[str, Set[int]]] = defaultdict(lambda: {"R": set(), "W": set()})
    for fi, f in enumerate(d.functions):
        insns = d.instrs[f["start_i"] : f["end_i"] + 1]
        for idx, ins in enumerate(insns):
            if getattr(ins, "global_idx", None) != 57379:
                continue
            # Look ahead up to 4 instructions within the function for field offset ops.
            for k in range(idx + 1, min(idx + 5, len(insns))):
                nxt = insns[k]
                if nxt.name in ("IOFFSET_U8", "IOFFSET_U8_LOAD", "IOFFSET_U8_STORE"):
                    off = d.code[nxt.off + 1]
                    if nxt.name == "IOFFSET_U8_STORE":
                        rw[off]["W"].add(fi)
                    elif nxt.name == "IOFFSET_U8_LOAD":
                        rw[off]["R"].add(fi)
                    else:
                        # Address computation: check subsequent LOAD/STORE/ARRAY/TEXT_LABEL/NATIVE
                        tail = insns[k + 1] if k + 1 < len(insns) else None
                        tail2 = insns[k + 2] if k + 2 < len(insns) else None
                        if tail and tail.name in ("STORE", "TEXT_LABEL_ASSIGN_STRING", "TEXT_LABEL_ASSIGN_INT"):
                            rw[off]["W"].add(fi)
                        elif tail and tail.name in ("ARRAY_U8", "ARRAY_U8_LOAD", "ARRAY_U8_STORE"):
                            if tail.name == "ARRAY_U8_STORE":
                                rw[off]["W"].add(fi)
                            elif tail.name == "ARRAY_U8_LOAD":
                                rw[off]["R"].add(fi)
                            else:
                                if tail2 and tail2.name == "STORE":
                                    rw[off]["W"].add(fi)
                                else:
                                    rw[off]["R"].add(fi)
                        elif (
                            (tail and tail.name == "NATIVE" and tail.native_hash in (0x2F0966A034F5ADC6, 0x3BD9AF4ED006CA00))
                            or (tail2 and tail2.name == "NATIVE" and tail2.native_hash in (0x2F0966A034F5ADC6, 0x3BD9AF4ED006CA00))
                        ):
                            rw[off]["W"].add(fi)
                        else:
                            rw[off]["R"].add(fi)
                    break
                if nxt.name in ("LEAVE", "CALL", "J", "JZ"):
                    break
    return rw


def _extract_switch_cases(d: Disassembler, fi: int) -> List[int]:
    f = d.functions[fi]
    for ins in d.instrs[f["start_i"] : f["end_i"] + 1]:
        if ins.name == "SWITCH":
            count = d.code[ins.off + 1]
            cases = []
            for j in range(count):
                val = struct.unpack_from("<i", d.code, ins.off + 2 + j * 6)[0]
                cases.append(val)
            return cases
    return []


def verify_all(repo_root: Path = REPO_ROOT) -> List[str]:
    errors: List[str] = []

    y_s = YSC(str(repo_root / "game-scripts/stock_controller1.ysc"))
    d_s = Disassembler(y_s)
    cm_s = load_crossmap(str(repo_root / "tools/xmap_stock1.json"))

    y_a = YSC(str(repo_root / "game-scripts/appinternet1.ysc"))
    d_a = Disassembler(y_a)
    cm_a = load_crossmap(str(repo_root / "tools/xmap_app1.json"))

    if len(d_s.functions) != 109:
        errors.append(f"Expected 109 functions in stock_controller1.ysc, got {len(d_s.functions)}")
    if len(d_a.functions) != 9777:
        errors.append(f"Expected 9777 functions in appinternet1.ysc, got {len(d_a.functions)}")

    g57379, g60534 = _read_stock_catalog(d_s)
    if len(g57379) != 80:
        errors.append(f"Expected 80 entries in Global_57379, got {len(g57379)}")
    bawsaq_ids = sorted(i for i, v in g57379.items() if v.get("f_8") == 1)
    lcn_ids = sorted(i for i, v in g57379.items() if v.get("f_8") == 0)
    if len(bawsaq_ids) != 39 or len(lcn_ids) != 41:
        errors.append(f"Expected 39 BAWSAQ + 41 LCN, got {len(bawsaq_ids)} + {len(lcn_ids)}")

    expected_g60534 = {"f_1": 1.0, "f_2": 1.0, "f_3": 1000.0, "f_4": 3.5, "f_5": 3.5, "f_6": 0.1}
    if len(g60534) != 41 or any(g60534[i] != expected_g60534 for i in range(41)):
        errors.append("Global_60534[0..40] does not match uniform expected configuration")

    rw_s = _scan_g57379_rw(d_s)
    rw_a = _scan_g57379_rw(d_a)

    if rw_s[9]["W"] != {5, 41, 91, 94}:
        errors.append(f"Unexpected stock1 .f_9 writers: {sorted(rw_s[9]['W'])}")
    if rw_a[9]["W"]:
        errors.append(f"Expected zero app1 .f_9 writers, got {sorted(rw_a[9]['W'])}")
    if rw_a[13]["W"] or rw_a[14]["W"]:
        errors.append(f"Expected zero app1 .f_13/.f_14 writers, got {rw_a[13]['W']} / {rw_a[14]['W']}")
    if rw_s[10]["W"] or rw_a[10]["W"]:
        errors.append(f"Expected zero .f_10 writers across both scripts, got {rw_s[10]['W']} / {rw_a[10]['W']}")

    sw_s = _extract_switch_cases(d_s, 7)
    sw_a = _extract_switch_cases(d_a, 100)
    if sorted(sw_s) != [16, 52, 56, 59, 61, 66, 69, 73] or sw_a != sw_s:
        errors.append(f"Unexpected func_7/func_100 switch cases: {sw_s} vs {sw_a}")
    if any(g57379[idx]["f_8"] != 0 for idx in sw_s):
        errors.append("Expected all 8 func_7 switch IDs to belong to LCN (f_8 == 0)")

    # Verify xmap_stock1 vs xmap_app1 hash naming fact noted in report
    if cm_s.get(0xBBDA792448DB5A89) != "BUILTIN::TO_FLOAT":
        errors.append("Expected 0xbbda792448db5a89 == BUILTIN::TO_FLOAT in xmap_stock1.json")
    if cm_a.get(0xBBDA792448DB5A89) != "BUILTIN::ROUND":
        errors.append("Expected 0xbbda792448db5a89 == BUILTIN::ROUND quirk in xmap_app1.json")

    return errors


def main() -> int:
    errors = verify_all()
    if errors:
        print("FAILED:")
        for e in errors:
            print(f"  - {e}")
        return 1
    print("PASSED: all quote-engine static invariants verified against stock_controller1.ysc and appinternet1.ysc.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
