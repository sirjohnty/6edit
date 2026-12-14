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
