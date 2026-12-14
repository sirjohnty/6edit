# Development checkpoint

14 December 2026. Local review candidate **20261214T140623356Z-c94b5c50** was published from commit **b97d596baaec95f4f6eab1025bf85773f65dd63e**. Launch [6edit.exe](../artifacts/portable/20261214T140623356Z-c94b5c50/win-x64/6edit.exe) inside the complete win-x64 folder.

| Identity | Value |
| --- | --- |
| Payload | 536 files, 249,755,027 bytes, no pre-existing Data |
| SHA-256 of manifest.json beside the payload | ef58d62d0c085870605ab86792d686fed92c5053a4b7cdb730c0cd01ef00297c |
| SHA-256 of 6edit.exe | 274ce98e81b37c87f14f88665b3241f469b16586e88fd6bef0a399855eb2d9b1 |
| Independent readback | All 536 published files and all 49 recorded build inputs matched the manifest |

M0 produced the locked self-contained build. The M1 native shell, fresh PC selection, nested discovery and M2 four-component preservation/data-only export have passed the recorded host checks. M3 has a protected commit path used by export, verified previous-state protection, intent/readback and narrow conditional review. The disposable multi-component adapter was exercised with interrupted effects, failure during recovery and process termination. Real game operations remain unqualified. M5 host checks have begun. No public release or console route is qualified.

The native test found Settings in the footer and matched the stored titles and local save times for Autosave and slot 01 against the supplied headers. Actual .dat export, cancellation, theme persistence and source reset on relaunch passed. The command-line suite passed 33/33. See TEST_EVIDENCE.md, PERFORMANCE_BASELINE.md and QUALIFICATION_MATRIX.md for evidence and outstanding gates.

**Next action for M4** is to compare the in-game Load Game rows with the saved header fields and capture a second state with independently observed progress. The installed runtime is LarpCity 1.3.1 and the game package is 1.0.2.1. A local digest baseline covers the 16 example files. Use a disposable data root for an in-game save/reload to determine revision selection, integrity rules and shared profile/storage effects. Import, Replace and Delete await that qualification. Full catalogue/provenance coverage for future operation kinds, restoration of game targets and migrations beyond the exercised schema remain open.
