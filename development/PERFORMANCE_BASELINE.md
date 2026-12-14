# Workload 1 • 14 December 2026

Reference host Windows Home 26H2 10.0.26300.9974 x64, AMD Ryzen 9 7900X3D, 33,396,600,832 bytes installed memory reported by ComputerInfo, C: local NTFS. Record storage device class before comparison across machines.

| Scope | Initial bound or target |
| --- | --- |
| Discovery per selection | Depth 24, 50,000 filesystem entries, 256 candidate profiles. Limit reached means incomplete. |
| Capture | 16 MiB per qualified story component, 64 MiB per dataset. |
| Internal JSON | Settings 1 MiB, manifests 8 MiB, depth 32, at most 4,096 component records. |
| Rebuildable files | Logs 20 MiB, cache 128 MiB. Preservation and protection are outside these limits. |
| Reference UI | Fresh launch to usable source prompt within 5 s. 16 rows, two occupied and full-slot workloads, discovery within 3 s. |
| Interaction | Feedback within 100 ms, cancellation acknowledged within 1 s outside non-interruptible effects. |
| Memory | Peak working set within 512 MiB. |

Before a measured run, record candidate hash, exact fixture sizes/identifiers and display configuration. Measure 10 cold-process starts and 10 selections per fixture, report median, p95, maximum and all failures. Measure external UI readiness/feedback, cancellation and peak process working set. Timing an isolated parser is a separate observation. Performance qualification has not run.

The native workload runner is tests/measure-native.ps1. It uses a separate copy of the published payload. “Cold-process” means a new process for each sample with the Windows filesystem cache available. First prompt is the first UI Automation observation of the usable no-source prompt. Discovery timing starts at native Select Folder and ends at the accessible Autosave row. Peak working set is read from the process at that point. Polling at 150 ms makes these upper-bound UI observations. This interval cannot qualify the 100 ms feedback budget. The two-occupied example comprises 16 files totalling 731,143 bytes. The full synthetic shape has 16 containers of 371 bytes each, 5,936 bytes total, with no playable content.

Candidate 20261214T125616479Z-d50525fc, manifest SHA-256 2816ff1834f7ef055503e453f5cf891af501820c16b119cdf5e0fabd25ea9e03. The sample series is artifacts/performance/05ea359d-4e5a-4203-8221-5612a6d692a0/samples.json. All 20 observations completed. For these ten-sample groups, nearest-rank p95 equals the maximum.

| Workload | Prompt median / max ms | Discovery median / max ms | Peak median / max bytes |
| --- | ---: | ---: | ---: |
| Two occupied | 417 / 1,211 | 252.5 / 276 | 210,198,528 / 211,652,608 |
| Full synthetic | 401 / 416 | 253 / 261 | 211,257,344 / 211,693,568 |

First prompt, reference discovery and observed working set met their respective budgets for this run. Command-feedback and cancellation latency, peak memory during export, alternate displays and lower-spec machines require separate measurements.
