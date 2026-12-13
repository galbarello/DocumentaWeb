# DocumentaWeb Performance & Capacity Report (phase2-optimized)

- **Generated:** `2026-12-13T19:04:03.068997+00:00`
- **Commit:** `2342eb4`
- **Container Limits:** `web` 1.0 CPU / 512 MB | `mongo` 1.0 CPU / 1024 MB | `minio` 1.0 CPU / 512 MB
- **Seeded Dataset:** `{"orgs": 12, "workers": 120, "equipment": 36, "qrTokens": 156, "initialScans": 360}`

## Headline P0 Metrics — Throughput & Concurrent Users

| Metric | Measured Value |
|---|---:|
| Mixed Max Sustainable Concurrent Users (within P95 ≤ 250ms & Err ≤ 1%) | **160 VUs** |
| Mixed Max Sustainable Throughput (within SLO) | **1071.9 req/s** |
| Mixed Peak Observed Throughput (saturation ceiling) | **1071.9 req/s** |
| Read/Clearance Stress Avg Throughput | **606.37 req/s** |
| Read Clearance P95 Latency | **300.77 ms** |
| Read Gate Logs P95 Latency | **319.74 ms** |
| Gate Scan Write Burst Avg Throughput | **449.64 scans/s** |
| Gate Scan Write Burst P95 Latency | **487.64 ms** |
| Gate Scan `409 Concurrency` Conflicts | **0** |
| Auth Concurrency Avg Throughput | **781.59 req/s** |
| Auth Refresh P95 Latency | **585.5 ms** |
| Blazor SSR & Static Assets Avg Throughput | **1096.08 req/s** |

## Headline P1 Metrics — Resource Efficiency

| Metric | Measured Value |
|---|---:|
| Mixed Web CPU per Request | **1.171 CPU-ms/req** |
| Mixed MongoDB CPU per Request | **0.645 CPU-ms/req** |
| Mixed MongoDB Ops per Request | **3.12 ops/req** |
| Mixed Web Peak Memory RSS | **170.71 MB** |
| Gate Scan Web CPU per Scan | **2.206 CPU-ms/scan** |
| Gate Scan MongoDB Ops per Scan | **7.01 ops/scan** |
| Soak Web Peak Memory RSS | **180.15 MB** |
| Soak Memory Slope | **2.71 MB/min** |
| Soak P95 Latency | **9.68 ms** |

## Mixed Concurrency Capacity Ladder (`03-mixed-capacity-breakpoint`)

| Concurrent VUs | Requests | RPS | P50 (ms) | P95 (ms) | P99 (ms) | Error % | Within SLO |
|---:|---:|---:|---:|---:|---:|---:|:---:|
| 10 | 1787 | 178.7 | 1.95 | 10.19 | 23.86 | 0% | PASS |
| 15 | 2652 | 265.2 | 2.18 | 9.62 | 28.28 | 0% | PASS |
| 20 | 3622 | 362.2 | 1.97 | 7.6 | 12.65 | 0% | PASS |
| 30 | 5139 | 513.9 | 1.82 | 8.65 | 48.31 | 0% | PASS |
| 50 | 7336 | 733.6 | 5.83 | 45.55 | 129.89 | 0% | PASS |
| 80 | 9996 | 999.6 | 18.16 | 60.16 | 141.92 | 0% | PASS |
| 120 | 10550 | 1055 | 44.76 | 146.43 | 246.79 | 0% | PASS |
| 160 | 10719 | 1071.9 | 68.5 | 241.32 | 387.08 | 0% | PASS |

## Scenario Overview

| Scenario | Total Reqs | Avg RPS | P50 (ms) | P95 (ms) | P99 (ms) | Err % | Web CPU Avg/Peak | Web Mem Peak | Mongo Ops/Req |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| `01-read-clearance-stress` | 42447 | 606.37 | 80.27 | 283.27 | 406.89 | 0% | 98.02% / 103.07% | 140.82 MB | 1.7 |
| `02-gate-scan-burst` | 31476 | 449.64 | 82.11 | 487.64 | 708.34 | 0% | 95.15% / 102.54% | 168.19 MB | 7.01 |
| `03-mixed-capacity-breakpoint` | 51801 | 549.48 | 21.52 | 142.01 | 270.91 | 0% | 62.48% / 104.82% | 170.71 MB | 3.12 |
| `04-auth-concurrency` | 31367 | 781.59 | 2.79 | 343.23 | 797.56 | 0% | 88.77% / 106.89% | 174.9 MB | 0.09 |
| `05-blazor-ssr-and-static` | 60287 | 1096.08 | 41.6 | 163.89 | 251.3 | 0% | 94.44% / 101.8% | 209.61 MB | 1.64 |
| `06-soak-stability` | 27898 | 232.38 | 3.03 | 9.68 | 15.49 | 0% | 34.94% / 43.99% | 180.15 MB | 3.27 |
