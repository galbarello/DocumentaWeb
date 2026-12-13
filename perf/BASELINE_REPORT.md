# DocumentaWeb Performance & Capacity Report (phase1-baseline)

- **Generated:** `2026-12-13T16:25:41.670364+00:00`
- **Commit:** `21cfb6b`
- **Container Limits:** `web` 1.0 CPU / 512 MB | `mongo` 1.0 CPU / 1024 MB | `minio` 1.0 CPU / 512 MB
- **Seeded Dataset:** `{"orgs": 12, "workers": 120, "equipment": 36, "qrTokens": 156, "initialScans": 360}`

## Headline P0 Metrics — Throughput & Concurrent Users

| Metric | Measured Value |
|---|---:|
| Mixed Max Sustainable Concurrent Users (within P95 ≤ 250ms & Err ≤ 1%) | **10 VUs** |
| Mixed Max Sustainable Throughput (within SLO) | **102.6 req/s** |
| Mixed Peak Observed Throughput (saturation ceiling) | **102.6 req/s** |
| Read/Clearance Stress Avg Throughput | **199.23 req/s** |
| Read Clearance P95 Latency | **908.16 ms** |
| Read Gate Logs P95 Latency | **896.14 ms** |
| Gate Scan Write Burst Avg Throughput | **80.18 scans/s** |
| Gate Scan Write Burst P95 Latency | **3326.32 ms** |
| Gate Scan `409 Concurrency` Conflicts | **0** |
| Auth Concurrency Avg Throughput | **788.79 req/s** |
| Auth Refresh P95 Latency | **607.23 ms** |
| Blazor SSR & Static Assets Avg Throughput | **40.7 req/s** |

## Headline P1 Metrics — Resource Efficiency

| Metric | Measured Value |
|---|---:|
| Mixed Web CPU per Request | **11.87 CPU-ms/req** |
| Mixed MongoDB CPU per Request | **3.904 CPU-ms/req** |
| Mixed MongoDB Ops per Request | **6.87 ops/req** |
| Mixed Web Peak Memory RSS | **462.53 MB** |
| Gate Scan Web CPU per Scan | **12.228 CPU-ms/scan** |
| Gate Scan MongoDB Ops per Scan | **14.78 ops/scan** |
| Soak Web Peak Memory RSS | **486.12 MB** |
| Soak Memory Slope | **-7.73 MB/min** |
| Soak P95 Latency | **2521.42 ms** |

## Mixed Concurrency Capacity Ladder (`03-mixed-capacity-breakpoint`)

| Concurrent VUs | Requests | RPS | P50 (ms) | P95 (ms) | P99 (ms) | Error % | Within SLO |
|---:|---:|---:|---:|---:|---:|---:|:---:|
| 10 | 1026 | 102.6 | 22.69 | 191.22 | 330.64 | 0% | PASS |
| 15 | 1002 | 100.2 | 48.3 | 376.77 | 525.74 | 0% | BREACH |
| 20 | 830 | 83 | 53.96 | 837.39 | 1263.46 | 0% | BREACH |
| 30 | 860 | 86 | 54.48 | 1264.68 | 1548.71 | 0% | BREACH |
| 50 | 964 | 96.4 | 62.43 | 2654.08 | 3270.61 | 0% | BREACH |
| 80 | 835 | 83.5 | 143.74 | 4547.61 | 5622.08 | 0% | BREACH |
| 120 | 994 | 99.4 | 145.96 | 6424.3 | 7155.17 | 0% | BREACH |
| 160 | 970 | 97 | 331.1 | 7534.69 | 8837.34 | 0% | BREACH |

## Scenario Overview

| Scenario | Total Reqs | Avg RPS | P50 (ms) | P95 (ms) | P99 (ms) | Err % | Web CPU Avg/Peak | Web Mem Peak | Mongo Ops/Req |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `01-read-clearance-stress` | 13952 | 199.23 | 209.23 | 938.3 | 1227.2 | 0% | 96.54% / 103.87% | 159.49 MB | 4.71 |
| `02-gate-scan-burst` | 5614 | 80.18 | 305.68 | 3326.32 | 3709.61 | 0% | 95.88% / 101.9% | 202.38 MB | 14.78 |
| `03-mixed-capacity-breakpoint` | 7481 | 77.92 | 60.8 | 4061.68 | 7243.07 | 0% | 84.7% / 106.75% | 462.53 MB | 6.87 |
| `04-auth-concurrency` | 31651 | 788.79 | 2.72 | 371.9 | 908.48 | 0% | 85.62% / 104.25% | 377.49 MB | 0.08 |
| `05-blazor-ssr-and-static` | 2350 | 40.7 | 5.09 | 11513.36 | 12697.05 | 0% | 80.66% / 104.72% | 414.29 MB | 130.24 |
| `06-soak-stability` | 4334 | 35.89 | 114.68 | 2521.42 | 3934.62 | 0% | 98.05% / 104.6% | 486.12 MB | 6.95 |
