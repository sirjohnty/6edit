# Development checkpoint

14 December 2026. Started from clean main at 37f222e. Local review candidate **20261214T132546005Z-852a2d02** was published from commit **fbf2b41bd685d604ef00959092a43d4a9d7e7539**. Launch [6edit.exe](../artifacts/portable/20261214T132546005Z-852a2d02/win-x64/6edit.exe) inside the complete win-x64 folder.

| Identity | Value |
| --- | --- |
| Payload | 535 files, 249,726,274 bytes, no pre-existing Data |
| SHA-256 of manifest.json beside the payload | 6102af731e9357f7237cbd9d00d7f82c8ddce919f512fb404b8526847f5a3634 |
| SHA-256 of 6edit.exe | f44e86b265ed0007c7f8502abec160e993385842f8742dfe19fb59641b3773aa |
| Independent readback | All 535 published files and all 48 recorded build inputs matched the manifest |

M0 produced the locked self-contained build. The M1 native shell, fresh PC selection, nested discovery and M2 four-component preservation/data-only export have passed the recorded host checks. M3 has a protected commit path used by export, verified previous-state protection, intent/readback and narrow conditional review. The disposable multi-component adapter was exercised with interrupted effects, failure during recovery and process termination. Real game operations remain unqualified. M5 host checks have begun. No public release or console route is qualified.

The native test selected the user-authorised CNF example, found Autosave and 01 occupied, verified actual .dat export and cancellation, persisted a theme and relaunched without a source. The command-line suite passed 25/25. See TEST_EVIDENCE.md, PERFORMANCE_BASELINE.md and QUALIFICATION_MATRIX.md for exact evidence and outstanding gates.

**Next action for M4** is to establish the specific CNF/runtime and game build identifiers, a disposable independent destination data root and known in-game progress. Compare protected snapshots before and after an in-game save/reload on that exact build to resolve revision selection, header/integrity rules and shared profile/storage effects. The example directory is authorised for read-only work. Keep Import, Replace and Delete disabled until the writer and its outcomes qualify. Full catalogue/provenance coverage for future operation kinds, restoration of game targets and migrations beyond the exercised schema remain open.
