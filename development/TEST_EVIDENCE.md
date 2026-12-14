# Test evidence

Reference date 14 December 2026. Observer is Codex local commands and Windows UI Automation. Historical planning/prototype results are separate. Private component digests and folder identities are excluded from tracked records.

| Run under artifacts/logs or artifacts/native-checks | Result and observation |
| --- | --- |
| 20261214T123015787Z-8def6946 | Failed desktop compilation when a WinRT-generated identifier began with a digit. Retained SixEdit.Desktop assembly identity and named the native host 6edit.exe. |
| 20261214T123039267Z-3a6214de | Failed duplicate background PRI entry. Updated the SDK content item. |
| 20261214T123103222Z-2b6f7063 | Release build passed with zero warnings/errors. |
| 20261214T123205262Z-21b591fa | 9/9 foundation tests passed, loaded SQLite 3.54.0. |
| edbad557-71da-4a67-9b0d-aa748e625fb4 and 0782e70e-d1c0-40c8-bbfa-cb6ae5708925 | First package failed native Saves check. Actual process displayed a XAML failure because publish omitted the application markup and resource index. |
| 503d604a-d361-416b-a706-60081a7dfe0e | Isolated copy of 20261214T123453467Z-4d410f4c launched from another working directory. Native Saves shell and no-source state observed, Import and consoles disabled. Native PC folder dialog opened and Cancel retained no source. |
| 20261214T124400266Z-40b32ad9 | 11 passed, 3 failed. GetLongPathName required directory enumeration rights unavailable on this account. Switched to inspecting the final path by opened handle. |
| 20261214T124429094Z-6afdd0ca | 14/14 passed including the opt-in real example. The actual reader recognised Autosave and 01 plus 14 blanks. Independent original file-0 hashes matched both exports and all 16 source files retained their hashes. SQLite migration snapshot and damaged settings fallback passed on isolated temporary stores. |

The opt-in test receives the folder through SIXEDIT_EXAMPLE_FOLDER only in the test process. Ordinary launches have no configured game folder. Test output .dat files and copies of private components were confined to disposable test stores. The original location was opened for read access only.
