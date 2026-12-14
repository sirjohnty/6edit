# Development checkpoint

14 December 2026. Started from clean main at 37f222e. Local review candidate **20261214T133538415Z-9606c88d** was published from commit **2abc0584e3489f979d3ada7c46d42c5e42a14921**. Launch [6edit.exe](../artifacts/portable/20261214T133538415Z-9606c88d/win-x64/6edit.exe) inside the complete win-x64 folder.

| Identity | Value |
| --- | --- |
| Payload | 535 files, 249,735,171 bytes, no pre-existing Data |
| SHA-256 of manifest.json beside the payload | bcc7f465d91829291a56e5fc73725560c0266f91d5bd21a3ef38f9d85de971ac |
| SHA-256 of 6edit.exe | 708c9a39f0f08d887d60487756e0f2d5252e1428a1c89bf08f9b652153a13894 |
| Independent readback | All 535 published files and all 48 recorded build inputs matched the manifest |

M0 produced the locked self-contained build. The M1 native shell, fresh PC selection, nested discovery and M2 four-component preservation/data-only export have passed the recorded host checks. M3 has a protected commit path used by export, verified previous-state protection, intent/readback and narrow conditional review. The disposable multi-component adapter was exercised with interrupted effects, failure during recovery and process termination. Real game operations remain unqualified. M5 host checks have begun. No public release or console route is qualified.

The native test selected the user-authorised CNF example, found Autosave and 01 occupied, verified actual .dat export and cancellation, persisted a theme and relaunched without a source. The command-line suite passed 25/25. See TEST_EVIDENCE.md, PERFORMANCE_BASELINE.md and QUALIFICATION_MATRIX.md for exact evidence and outstanding gates.

**Next action for M4** is to establish the specific CNF/runtime and game build identifiers, a disposable independent destination data root and known in-game progress. Compare protected snapshots before and after an in-game save/reload on that exact build to resolve revision selection, header/integrity rules and shared profile/storage effects. The example directory is authorised for read-only work. Keep Import, Replace and Delete disabled until the writer and its outcomes qualify. Full catalogue/provenance coverage for future operation kinds, restoration of game targets and migrations beyond the exercised schema remain open.
