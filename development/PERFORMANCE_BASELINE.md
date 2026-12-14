# Workload 1 • 14 December 2026

Reference host Windows Home 26H2 10.0.26300.9974 x64, AMD Ryzen 9 7900X3D, 33,396,600,832 bytes of physical memory reported by ComputerInfo. C: is local NTFS on a Samsung SSD 990 PRO 2TB NVMe drive. The primary desktop reported 2560×1440. Alternate display scales remain unmeasured.

| Scope | Initial bound or target |
| --- | --- |
| Discovery per selection | Depth 24, 50,000 filesystem entries, 256 candidate profiles. Limit reached means incomplete. |
| Capture | 16 MiB per qualified story component, 64 MiB per dataset. |
| Internal JSON | Settings 1 MiB, manifests 8 MiB, depth 32, at most 4,096 component records. |
| Rebuildable files | Logs 20 MiB, cache 128 MiB. Preservation and protection are outside these limits. |
| Reference UI | Fresh launch to usable source prompt within 5 s. 16 rows, two occupied and full-slot workloads, discovery within 3 s. |
| Interaction | Feedback within 100 ms, cancellation acknowledged within 1 s outside non-interruptible effects. |
| Memory | Peak working set within 512 MiB. |

The baseline specified 10 new-process starts and 10 selections per fixture, reporting median, nearest-rank p95, maximum and failures. The observations below cover external UI readiness, selection and peak process working set for this workload.

The native workload runner is tests/measure-native.ps1. It uses a separate copy of the published payload. “Cold-process” means a new process for each sample with the Windows filesystem cache available. First prompt is the first UI Automation observation of the usable no-source prompt. Discovery timing starts at native Select Folder and ends at the accessible Autosave row. Peak working set is read from the process at that point. Polling at 150 ms makes these upper-bound UI observations. This interval cannot qualify the 100 ms feedback budget. The two-occupied example comprises 16 files totalling 731,143 bytes. The full synthetic shape has 16 containers of 371 bytes each, 5,936 bytes total, with no playable content.

Candidate 20261214T125616479Z-d50525fc, manifest SHA-256 2816ff1834f7ef055503e453f5cf891af501820c16b119cdf5e0fabd25ea9e03. The sample series is artifacts/performance/05ea359d-4e5a-4203-8221-5612a6d692a0/samples.json. All 20 observations completed. For these ten-sample groups, nearest-rank p95 equals the maximum.

| Workload | Prompt median / max ms | Discovery median / max ms | Peak median / max bytes |
| --- | ---: | ---: | ---: |
| Two occupied | 417 / 1,211 | 252.5 / 276 | 210,198,528 / 211,652,608 |
| Full synthetic | 401 / 416 | 253 / 261 | 211,257,344 / 211,693,568 |

First prompt, reference discovery and observed working set met their respective budgets for this run. Command-feedback and cancellation latency, peak memory during export, alternate displays and lower-spec machines require separate measurements.

## Final candidate measurement

Candidate 20261214T130116414Z-c315e54a, manifest e9c30bd478899774469c776a63f55191d3547673e3b29dffc752d7f34c8b218d. All 20 trials completed. Raw measurements are in artifacts/performance/2f999e01-9d7c-482e-bef2-d0d58ba36cb2/samples.json.

| Workload | Prompt median / p95=max ms | Discovery median / p95=max ms | Peak median / p95=max bytes |
| --- | ---: | ---: | ---: |
| Two occupied | 407 / 1,195 | 263 / 280 | 210,257,920 / 211,935,232 |
| Full synthetic | 403.5 / 417 | 262.5 / 286 | 211,574,784 / 212,197,376 |

The separate tests/measure-interaction.ps1 run measured 10 Change source invocations to a visible, enabled PC Recomp menu item and 10 native Cancel invocations to a visible, enabled Change source button. UI Automation polled at 5 ms. The final candidate's menu feedback measured 17.54 ms median and 54.67 ms p95/maximum. Picker cancellation measured 113.30 ms median and 140.04 ms p95/maximum. These exercised interactions met the 100 ms and 1 s targets. Raw observations are in artifacts/performance/0ed81520-41aa-4b9c-af45-1a62e34053df/interaction.json. Cancellation latency during large captures and other hardware configurations remains unmeasured.

## Story header reader

Candidate 20261214T140623356Z-c94b5c50 completed ten fresh-process trials per workload. The readiness check located the Autosave row by its stable automation ID, allowing its title and date to vary. All 16 source-file digests matched the private baseline after the run. Raw samples are in artifacts/performance/77d52052-1b1b-4ca6-a784-3d165b271e79/samples.json.

| Workload | Prompt median / p95=max ms | Discovery median / p95=max ms | Peak median / p95=max bytes |
| --- | --- | --- | --- |
| Two occupied with header metadata | 427 / 1,213 | 252 / 264 | 211,226,624 / 212,881,408 |
| Full synthetic with unavailable metadata | 421 / 537 | 266.5 / 285 | 212,021,248 / 212,553,728 |
