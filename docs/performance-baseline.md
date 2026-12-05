# SCDMS performance baseline

Measured on 2026-12-04 with the **Release** build on Windows 10.0.26300. The app ran on an isolated
loopback HTTP port with a fresh temporary data directory. These are phase-0 reference numbers, not
cross-machine release guarantees.

## Command

```powershell
./scripts/performance-baseline.ps1 -Configuration Release -Samples 7
```

The script starts the real built application, establishes a browser-like session, measures several
homepage requests, checks `/api/session/capabilities`, records the process working set and then
removes the process and temporary data.

## Reference result

| Metric | Value |
|---|---:|
| Cold start to healthy | 1,678.3 ms |
| Classic homepage p50 | 506.3 ms |
| Classic homepage p95 | 548.3 ms |
| Classic homepage HTML | 45,935 bytes |
| Studio `/studio` p50 | 250.2 ms |
| Studio `/studio` p95 | 273.7 ms |
| Studio HTML | 15,981 bytes |
| Capability API | 13.6 ms |
| Working set | 110.6 MB |

Cold start varies noticeably between runs (1.7–2.2 s observed on the same machine) because it
includes creating/opening the default local SharpCoreDB database and filesystem caching. Compare
repeated runs rather than a single cold sample; this table records the third consecutive run, after
the filesystem and JIT caches had warmed.

## Interpretation

- Cold start includes creation/opening of the default local SharpCoreDB database.
- The capability contract is lightweight because it is generated from session metadata.
- The homepage is still a full server-rendered document on every request. It remains below the
  1.5-second shell budget, but its render cost is the main motivation for the API/TypeScript shell.
- The `/studio` shell reduces response HTML by about **65%** and server-render latency by roughly
  **51%** versus the classic page, including tabs, workspace, virtual grid, connection picker, Safe
  Mode, command palette, Object Explorer and Data-activity markup.
- The staged cell/row editor adds roughly **2.4 KB** to the Studio document versus the 2026-12-03
  baseline (13,595 → 15,981 bytes, about +18%) for inline-edit controls, dirty markers, row-delete
  buttons and Save/Discard state. Studio HTML remains far below the classic homepage.
- Browser assets, query execution and large result sets are intentionally outside this baseline.
- Future measurements must use the same script, configuration and sample count. Report UI work and
  engine work separately rather than hiding both in one number.
