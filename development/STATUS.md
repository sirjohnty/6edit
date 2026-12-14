# Development checkpoint

14 December 2026. Started from clean main at 37f222e. M0 has a locked, self-contained local build. M1 native PC shell and M2 four-component preservation/data-only export have been exercised on this host. M3 protected effects and fault qualification are in progress. Game writes and console routes are disabled.

The intermediate native candidate is artifacts/portable/20261214T124632201Z-ffec9e6a/win-x64/6edit.exe. Its sibling manifest.json records its precise build inputs, resolved lock-file digests and payload digests. See TEST_EVIDENCE.md for test boundaries. A later candidate must rerun locked build/test/publish and desktop automation after recovery changes.

Next qualification is interrupted multi-component operation/recovery on disposable fixtures, then a fresh native export check. M4 remains gated by the exact recomp build, current-revision and shared-file rules, authorised disposable game-load tests and independent expected-progress observations. The user has supplied the saves directory as a read-only example.
