# DocumentaWeb — Cloud Monthly Spend & Top 10 Provider Comparison

> **Snapshot Version:** `v1.0` (Post-PR #18 — Performance Phase 2 & Horizontal Auto-Scaling)  
> **Snapshot Date:** `2026-12-13`  
> **Baseline Commit:** `cdec024` (`master`)  
> **Performance Inputs:** [`perf/BASELINE_REPORT.md`](../../perf/BASELINE_REPORT.md), [`perf/baseline.json`](../../perf/baseline.json), [`ADR-0019`](../adr/0019-performance-baseline-and-throughput-optimization.md)  
> **Full Business OpEx & Heavy-AI Solo Plan:** [`solopreneur-heavy-ai-operating-plan.md`](solopreneur-heavy-ai-operating-plan.md) · [`latam-expansion-plan.md`](../strategy/latam-expansion-plan.md)

---

## 1. Reference Production Footprint (Post-Phase 2)

Live production-bounded stress testing (`compose.perf.yaml`, matching `compose.prod.yaml` limits) verified that a **single `1.0 vCPU / 512 MB` chiseled `.NET 10` `documenta-web` container** now sustains:

- **Mixed Throughput:** `1,071.90 req/s` within SLO (`P95 ≤ 250 ms`, `0%` errors)
- **Max Concurrent Active Users:** `160+ VUs`
- **Peak Memory RSS:** `170.71 MB` (Mixed) / `180.15 MB` (2-min Soak) — **> 60% headroom** under the `512 MB` container cap
- **Web CPU Efficiency:** `1.17 CPU-ms/req` (down `-90.1%` from Phase 1's `11.87 CPU-ms/req`)

To model a **High-Availability, Auto-Scaling Production Setup** (matching [`deploy/k8s/deployment.yaml`](../../deploy/k8s/deployment.yaml), [`deploy/k8s/hpa.yaml`](../../deploy/k8s/hpa.yaml), and [`compose.scale.yaml`](../../compose.scale.yaml)) capable of **~1,500–2,000+ RPS / 300+ concurrent active users** steady state and bursting up to `10` replicas during shift changes:

| Layer | Sized Specification | Assumptions & Notes |
|---|---|---|
| **App Compute (`documenta-web`)** | **2× HA replicas** (`0.5–1 vCPU / 512 MB–1 GB` each) | Chiseled `.NET 10` image supports `linux/amd64` and `linux/arm64` natively |
| **Load Balancer + TLS** | 1× HTTPS/WebSocket LB + `100 GB/mo` outbound egress | WebSocket upgrade + session affinity for Blazor SignalR; stateless round-robin for `/api/v1/*` |
| **Database (`MongoDB 8.0`)** | **Lean:** Self-hosted `2 vCPU / 4 GB` + `50 GB` SSD<br>**Managed HA:** MongoDB Atlas `M10` (`3-node` replica set, `2 GB` RAM, `10–30 GB` SSD) | Atlas `M10` is `~$57/mo` across AWS, GCP, and Azure; automated snapshots included |
| **Object Storage (S3/MinIO)** | `50 GB` stored compliance PDFs/photos + `50 GB` egress | Native S3 / GCS / Azure Blob / Spaces / Hetzner Object Storage / Cloudflare R2 (`~$1–$5/mo`) |
| **Observability (OTel + LGTM)** | `$0/mo` baseline via Grafana Cloud Free Tier (`50 GB` logs + `50 GB` traces + `10k` metrics) | Self-hosted `compose.observability.yaml` add-on priced separately below |

### Phase 2 Optimization ROI

| Metric | Pre-Phase 2 (`PR #17`) | Post-Phase 2 (`PR #18`) | Cloud Spend Impact |
|---|---:|---:|---|
| Capacity per `1 vCPU / 512 MB` replica | `10 VUs` / `102.6 req/s` | `160 VUs` / `1,071.9 req/s` | **10–16×** more capacity per container |
| Replicas needed for `160 VUs / 1,000 RPS` | `10–16` replicas (`$250–$550/mo` compute alone) | `2` HA replicas (`$12–$50/mo` compute) | **~80–85% compute cost reduction** |
| Peak Web RAM RSS | `462–486 MB` (95% of 512 MB OOM cap) | `171–210 MB` (33–41% of cap) | Fits safely in `512 MB` / `1 GB` tiers without OOM |

---

## 2. Top 10 Cloud Provider Monthly Cost Comparison (USD / Month)

*Pricing assumptions: 24/7 continuous uptime (`730 hrs/mo`), standard US/EU regions, on-demand list rates (2026). Committed-use discounts (AWS/Azure Savings Plans, GCP CUDs) typically reduce hyperscaler compute by an additional 25–40%.*

| Rank | Provider | App + LB + Object Storage Stack | Lean Total *(Self-Hosted DB)* | Managed HA Total *(w/ Atlas M10 / Native HA)* | Auto-Scaling Mechanism | Best Fit |
|---:|---|---|---:|---:|---|---|
| **1** | **Hetzner Cloud** | 2× `CX22` (`$12`) + `LB11` (`$6`) + Object Storage (`$5`) | **$30 / mo** | **$80 / mo** | K3s / Docker Swarm + HPA | Unbeatable raw price/performance (EU & US East/West) |
| **2** | **Oracle Cloud (OCI)** | 2× Ampere A1 ARM (`$17`) + Flex LB (`$8`) + Object (`$1`) + `10 TB` free egress | **$47 / mo** *(~$15 w/ Always Free)* | **$83 / mo** | OKE HPA / Instance Pools | Cheapest hyperscaler ARM compute + zero egress surprises |
| **3** | **Fly.io** | 2× `shared-cpu-2x / 1 GB` (`$24`) + Anycast LB (`$0`) + Tigris S3 (`$1`) + egress (`$2`) | **$61 / mo** | **$84 / mo** | Native Fly Machine autoscale | Multi-region edge latency for globally distributed plant gates |
| **4** | **DigitalOcean** | 2× App Platform `1 vCPU / 1 GB` (`$24`) + Spaces S3 (`$5`) | **$59 / mo** *(1-node DO Managed Mongo `$30`)* | **$89 / mo** *(Atlas M10)* / **$119** *(DO 3-node HA)* | App Platform / DOKS HPA | Cleanest all-in-one SMB SaaS developer experience |
| **5** | **Railway** | 2× usage containers (`0.5 vCPU` avg / `512 MB` = `$30`) + R2 (`$1`) + egress (`$5`) | **$82 / mo** | **$93 / mo** | Native vertical + replica autoscale | Fastest zero-DevOps Git-push deployments |
| **6** | **Akamai (Linode)** | 2× `Linode 2GB` (`$24`) + NodeBalancer (`$10`) + Object (`$5`) | **$68 / mo** | **$96 / mo** | LKE (free K8s control plane) + HPA | Predictable flat billing + `4 TB` bundled transfer |
| **7** | **Vultr** | 2× High-Perf `1 vCPU / 2 GB` (`$24`) + LB (`$10`) + Object (`$6`) | **$69 / mo** | **$97 / mo** | VKE (free K8s control plane) + HPA | Wide global footprint (32 regions including LatAm) |
| **8** | **Microsoft Azure** | Container Apps (`minReplicas=2`, `1 vCPU / 0.5 GiB`, ~25% active = `$46`) + Blob (`$2`) + `100 GB` free egress | **$84 / mo** | **$105 / mo** | Native KEDA HTTP/CPU/Memory autoscale | Best native `.NET 10` + Entra ID (OIDC) enterprise fit |
| **9** | **AWS** | 2× ECS Fargate Graviton ARM64 (`0.5 vCPU / 1 GB` = `$29`) + ALB (`$22`) + S3 (`$2`) + `100 GB` free egress | **$82 / mo** *(EC2 `t4g.medium`)* | **$110 / mo** *(+$29 for full `1 vCPU`/task)* | ECS Service Auto Scaling / EKS HPA | Enterprise compliance (SOC2/ISO), PrivateLink, native S3 |
| **10** | **Google Cloud (GCP)** | Cloud Run (`min=2`, `1 vCPU / 512 MB`, request-billed ~25% active = `$33`) + Global LB (`$18`) + egress (`$12`) + GCS (`$2`) | **$68 / mo** *(custom domain, GCE Mongo)* | **$129 / mo** *(Global LB + Atlas M10)* | Native Cloud Run concurrency autoscale | Best burst scaling for shift-change spikes (100ms billing) |

> **Honorable Mention — Render:** `$25/mo` Pro Workspace (required for auto-scaling) + 2× Standard `1 CPU / 2 GB` (`$50`) + extra egress (`$11`) + R2 (`$1`) = **$122/mo (lean)** or **$144/mo (with Atlas M10)**; using `0.5 CPU / 512 MB` Starter instances reduces both by `$36/mo` (`$86` / `$108`).

---

## 3. Optional Production Add-Ons

| Add-On | Estimated Monthly Cost | Trigger / Use Case |
|---|---:|---|
| **BYOAI — External API** (`Gemini Flash` / `GPT-4o-mini` / `Claude Haiku`) | **$5 – $15 / mo** | ~5,000 uploaded compliance PDFs/certificates per month (`~$0.001–$0.003/doc`) |
| **BYOAI — Self-Hosted `compose.ai.yaml` (CPU Ollama)** | **+$15 – $105 / mo** | Air-gapped or strict data-residency tenants (`4 vCPU / 8 GB` node: Hetzner `CPX31` `$16/mo`, AWS `c7g.xlarge` `$105/mo`) |
| **BYOAI — Dedicated GPU OCR Node** (L4 / T4 GPU) | **+$250 – $550 / mo** | High-volume self-hosted vision OCR (> 50k pages/month with sub-2s SLA) |
| **Self-Hosted Observability (`compose.observability.yaml`)** | **+$7 – $35 / mo** | Exceeding Grafana Cloud free tier (`50 GB/mo` logs + traces) |
| **Private VPC + NAT Gateway + PrivateLink** (AWS/GCP/Azure) | **+$32 – $60 / mo** | Regulated enterprise deployments requiring zero public DB/service hops |

---

## 4. Recommendations & SaaS Unit Economics

- **Pilot / Early Commercial Stage (1–10 Host Tenants):** **Hetzner Cloud (`$80/mo` with Atlas M10)** or **DigitalOcean (`$89/mo`)** — full HA, automated MongoDB backups, minimal ops overhead, `< $10/tenant/month`.
- **Enterprise B2B Deployment (SOC2 / SSO / Procurement-Ready):** **Azure Container Apps (`$105/mo`)** (native `.NET 10`, Entra ID OIDC, built-in Envoy ingress + KEDA auto-scaling) or **AWS ECS Fargate Graviton (`$110/mo`)** (native S3, PrivateLink, lowest always-on hyperscaler ARM compute).
- **Unit Economics:** At `$80–$110/mo` supporting **300+ concurrent users** (~5,000–10,000 active contractors across multiple host plants), core infrastructure spend is **`$0.01–$0.02` per contractor/month**, preserving **> 95% SaaS gross margin**.

---

## 5. Revisit Checklist & Cost Snapshot History

Re-evaluate and append a new row below after major milestones (e.g., mobile native app rollout, high-volume BYOAI vision workloads, multi-region active-active replication, or MongoDB sharding):

- [ ] Re-run `./perf/scripts/run-perf-suite.sh` and check latest `perf/baseline.json` CPU-ms/req, Peak RSS, and MongoDB Ops/req.
- [ ] Update S3 storage/egress estimate if evidence retention policy or photo resolution changes.
- [ ] Recalculate BYOAI spend once real production PDF/image pre-verification volume is known.
- [ ] Re-verify MongoDB Atlas tier (`M10` → `M20`/`M30`) once total stored events + read models exceed `2 GB` working set.

| Snapshot | Date | Commit | Reference Stack Capacity | Cheapest Managed-HA | AWS / Azure Managed-HA | Key Cost Driver Change |
|---|---|---|---|---:|---:|---|
| `v1.0` | `2026-12-13` | `cdec024` | `2×` HA pods (`~1,500–2,000+ RPS`, `300+ VUs`) | `$80/mo` (Hetzner + Atlas M10) | `$110` / `$105` | Post-Phase 2 (`-90%` CPU/req, `-63%` RSS) |
| `v1.1` | `2026-12-15` | `6bc2281` | Unchanged runtime footprint; CI + i18n added | `$80/mo` (`$0/mo` cloud CI via `ADR-0025`) | `$110` / `$105` | Containerized local CI runner (`$0` Actions spend) + automated i18n pipeline (`+$3–$8/mo` LLM OpEx, `ADR-0026`) |
