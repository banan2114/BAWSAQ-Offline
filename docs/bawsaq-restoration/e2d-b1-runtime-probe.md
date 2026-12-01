# E2d-B1 runtime patch probe

**Purpose:** apply the two statically verified B1 byte replacements to the loaded appinternet1.ysc code page in GTA V Enhanced process memory only.

## Safety model

- The probe is part of BawsaqE2aThreadProbe.dll and does not patch on load.
- It does not write appinternet1.ysc, any RPF archive, save data, or repository files.
- It searches all committed readable process-memory regions (private, mapped, and image-backed) for both full page-local signatures. Image-backed regions are included because the RAGE script VM may expose loaded code pages through that allocation type.
- It arms patching only if the scan completes within its 16 GiB scan budget and finds exactly one copy of each signature, with the expected 0xAE3 displacement, same 16 KiB page, and exact original bytes at both patch sites.
- It refuses to patch or roll back while an appinternet script thread is active. Close the in-game Internet browser first.
- Each write uses compare-before-write, temporary VirtualProtect, read-back, instruction-cache flush, and protection restoration.
- If the second write fails, the probe attempts to restore the first site immediately.
- Rollback restores only bytes that still exactly match the probe's replacement; unexpected bytes are never overwritten.
- It does not modify any YSC/RPF/save file. The loaded code page is located by exact byte signatures, not by a guessed absolute address.

## Hotkeys

All hotkeys require Ctrl+Shift and are separate from existing A1 F11/F12 and E2a F10 controls.

| Hotkey | Action |
|---|---|
| Ctrl+Shift+F5 | Read-only process-memory scan and preflight |
| Ctrl+Shift+F6 | Apply both B1 patches in RAM |
| Ctrl+Shift+F7 | Read back both patch sites |
| Ctrl+Shift+F8 | Restore both original byte sequences in RAM |

F5 does not patch. Require PREFLIGHT_PASS in the log before pressing F6.

## Exact changes

| Logical PC | Original | Replacement |
|---|---|---|
| 0x2FE371 | 57 0E 00 | 2B 2B 00 |
| 0x2FEE56 | 41 08 | 2B 71 |

Both replacements are length-preserving and stack-balanced per b1-graph-patch-manifest.json.

## Installation and use

1. Build with tools/bawsaq-e2a-probe/build.cmd or the existing bawsaq-e2a-probe GitHub Actions workflow.
2. Back up the current probe DLL, then copy the new BawsaqE2aThreadProbe.dll into the game's scripts directory.
3. Start GTA V Enhanced Story Mode with BattlEye disabled.
4. Use Ctrl+Shift+F5 and inspect bawsaq-b1-graph-patch-probe.log. Do not press F6 unless it says PREFLIGHT_PASS.
5. Apply with Ctrl+Shift+F6, then verify with Ctrl+Shift+F7.
6. To revert while the game is running, close the Internet browser and press Ctrl+Shift+F8. Closing GTA also discards all RAM-only changes.

## Scanner revision after first runtime preflight

The first scan completed over approximately 9.57 GB of private/mapped readable memory but found neither signature. The initial scanner had explicitly excluded `MEM_IMAGE`; the next revision removes that exclusion while retaining the readable-protection filter, 16 GiB scan budget, exact signature pair displacement, same-page check, and original-byte checks. This is a read-only search change; it does not broaden or arm patch writes.

## Limitation

This probe proves only that the two runtime byte patches were located and written/read back. It does not initialize .f_14[0..15], generate dynamic history, or prove that the graph renders correctly. Those are subsequent runtime and engine-integration steps.
