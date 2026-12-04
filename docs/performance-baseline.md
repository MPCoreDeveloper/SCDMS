# SCDMS performance baseline

Measured on 2026-12-03 with the **Release** build on Windows 10.0.26300. The app ran on an isolated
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
| Cold start to healthy | 1,719.0 ms |
| Classic homepage p50 | 498.8 ms |
| Classic homepage p95 | 592.0 ms |
| Classic homepage HTML | 45,401 bytes |
| Studio `/studio` p50 | 240.1 ms |
| Studio `/studio` p95 | 255.3 ms |
| Studio HTML | 13,595 bytes |
| Capability API | 15.1 ms |
| Working set | 110.1 MB |

Cold start varies noticeably between runs (1.1–1.7 s observed on the same machine) because it
includes creating/opening the default local SharpCoreDB database and filesystem caching. Compare
repeated runs rather than a single cold sample.

## Interpretation

- Cold start includes creation/opening of the default local SharpCoreDB database.
- The capability contract is lightweight because it is generated from session metadata.
- The homepage is still a full server-rendered document on every request. It remains below the
  1.5-second shell budget, but its render cost is the main motivation for the API/TypeScript shell.
- The new `/studio` shell reduces response HTML by about 70% and server-render latency by roughly
  52% versus the classic page, including tabs, workspace, virtual grid, connection picker, Safe Mode,
  command palette, Object Explorer and Data-activity markup.
- Browser assets, query execution and large result sets are intentionally outside this baseline.
- Future measurements must use the same script, configuration and sample count. Report UI work and
  engine work separately rather than hiding both in one number.
