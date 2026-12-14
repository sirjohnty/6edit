# Resume local 6edit development

Open the existing 6edit-source Git repository. Read STATUS.md, TEST_EVIDENCE.md, TOOLCHAIN.md, BUILD.md, SUPPORT_MATRIX.md, QUALIFICATION_MATRIX.md, PERFORMANCE_BASELINE.md and DECISIONS.md here. Inspect git status and the latest candidate manifest before rebuilding. Use parent master 1.2 and approved Chapters 01–15 for product authority. Preserve local user changes.

Run the locked scripts through Windows PowerShell. If the account disables scripts, use a new process with -NoProfile -ExecutionPolicy RemoteSigned -File and the path to the script. Keep all build outputs in artifacts. Inspect the referenced TRX and native observations before repeating tests. Use tests/native-smoke.ps1 only on a pristine candidate, with an interactive Windows desktop and permission to open the test window. The script launches an isolated copy.

Resume from candidate 20261214T130116414Z-c315e54a and the M4 gate in STATUS.md. The explicitly supplied CNF saves example is read-only. Set SIXEDIT_EXAMPLE_FOLDER only for an intended read-only test in that session. Never select it automatically in the application. Use disposable sources/targets for mutations. Exact-build game progress, revision authority and shared-resource dependencies still need independent evidence before enabling Import, Replace or Delete. No remote publication.
