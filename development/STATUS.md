# Development checkpoint

14 December 2026. Started from clean main at 37f222e. Local review candidate **20261214T130116414Z-c315e54a** was published from commit **846f842e43e344f6106f035a00e99518c81ce37e**. Launch [6edit.exe](../artifacts/portable/20261214T130116414Z-c315e54a/win-x64/6edit.exe) inside the complete win-x64 folder.

| Identity | Value |
| --- | --- |
| Payload | 535 files, 249,726,274 bytes, no pre-existing Data |
| SHA-256 of manifest.json beside the payload | e9c30bd478899774469c776a63f55191d3547673e3b29dffc752d7f34c8b218d |
| SHA-256 of 6edit.exe | e6fb872ae9f7ad71f80b0632c8b2e27e8aa569b5fa70d18020d10d0920c9ea58 |
| Independent readback | All 535 published files and all 47 recorded build inputs matched the manifest |

M0 produced the locked self-contained build. The M1 native shell, fresh PC selection, nested discovery and M2 four-component preservation/data-only export have passed the recorded host checks. M3 has a protected commit path used by export, verified previous-state protection, intent/readback and narrow conditional review. The disposable multi-component adapter was exercised with interrupted effects, failure during recovery and process termination. Real game operations remain unqualified. M5 host checks have begun. No public release or console route is qualified.

The native test selected the user-authorised CNF example, found Autosave and 01 occupied, verified actual .dat export and cancellation, persisted a theme and relaunched without a source. The command-line suite passed 25/25. See TEST_EVIDENCE.md, PERFORMANCE_BASELINE.md and QUALIFICATION_MATRIX.md for exact evidence and outstanding gates.

**Next action for M4** is to establish the specific CNF/runtime and game build identifiers, a disposable independent destination data root and known in-game progress. Compare protected snapshots before and after an in-game save/reload on that exact build to resolve revision selection, header/integrity rules and shared profile/storage effects. The example directory is authorised for read-only work. Keep Import, Replace and Delete disabled until the writer and its outcomes qualify. Full catalogue/provenance coverage for future operation kinds, restoration of game targets and migrations beyond the exercised schema remain open.
