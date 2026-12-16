# Documenta GatePass — Solopreneur Operational Costs & Heavy-AI Operating Plan

> **Purpose:** Complete financial and operational blueprint to build, sell, support, and scale **Documenta GatePass** across all of LATAM (starting with **Argentina + Chile**) as a **1-person Solopreneur SaaS company** by replacing traditional 10–15 person BPO/SaaS teams with targeted AI automation—while keeping **human legal liability strictly with Host Companies** (via four-eyes approval).  
> **Date:** `2026-12-15` · **Related:** [Cloud Cost Comparison](cloud-cost-comparison.md) · [Pan-LATAM Expansion Plan](../strategy/latam-expansion-plan.md) · [Localization Pipeline PRD](../i18n/localization-pipeline.md)

---

## 1. Solopreneur Monthly Operational Cost (OpEx) Model by Growth Stage

All figures in **USD / month**, covering 100% of non-salary operating expenses (cloud infrastructure, Heavy-AI APIs, WhatsApp Business messaging, founder AI/dev/CRM tooling, payment processing, and legal/accounting).

| Expense Category | Stage 0: Launch *(0–5 Tenants / ~$1.5k MRR)* | Stage 1: Traction *(25 Tenants / ~$12.5k MRR)* | Stage 2: Scale Solo *(100 Tenants / ~$55k MRR)* | Notes & Cost Drivers |
|---|---:|---:|---:|---|
| **Cloud Infrastructure (HA + Managed DB)** | `$85` | `$150` | `$450` | Post-PR #18: Stage 0 = Hetzner/DO + Atlas M10 (`$80–$89`); Stage 1 = Azure/AWS + Atlas M10; Stage 2 = Dual-region (`sa-east-1` + `mx-central-1`) + Atlas M20/M30 |
| **Product AI — BYOAI Document OCR & Pre-Verification** | `$4` | `$18` | `$65` | **Post-Token Optimization (`-68%` to `-76%` LLM tokens):** Tier-0 local PDF short-circuit (`$0` on digital `F.931`/`F30`/`ART`), SHA-256 content cache, text-first PDF compaction (`<= 3,500` chars), and `max_tokens=256` *(Enterprise BYOAI tenants = `$0` COGS!)* |
| **WhatsApp Business API + AI Concierge Tokens** | `$25` | `$140` | `$550` | Meta Cloud API utility/service conversations (`~$0.015–$0.035/conv` in AR/CL/MX/BR) + LLM triage tokens (`1k → 6k → 25k` contractor convs/mo) |
| **Founder AI Engineering & SRE Suite** | `$95` | `$130` | `$195` | **Post-Factory Token Discipline (`-48%` to `-55%` dev tokens/PR):** `checks.sh --quiet`/`--fast`, `context-digest.py`, `/compact` per PR, and `flash`/`pro` subagent tiering |
| **Localization Pipeline (LLM translate + judge)** | `$3` | `$5` | `$8` | ADR-0026 pipeline for EN / PT-BR / ES-AR / ES-CL (+ MX/CO/PE deltas later): Gemini Flash translator, separate judge model, translation memory so only new/changed strings are billed. Full run ≈ `$1–3` (worst case `<$10`); one-time launch ≈ `$5–15` (Qwen/Gemini bake-off + first full run). Keys: Google AI Studio + OpenRouter (optional Alibaba Model Studio for Qwen-MT); prepaid/budget-capped. |
| **AI Sales, Outbound & CRM Automation** | `$80` | `$180` | `$350` | Enriched industrial leads (Apollo/Clay), CRM Starter, automated personalized Spanish/Portuguese demo & follow-up sequences |
| **Transactional Email, Domains, DNS & Security** | `$30` | `$50` | `$120` | Cloudflare Pro, Resend/Postmark SMTP, domain portfolio (`.com`, `.com.ar`, `.cl`, `.com.br`), encrypted off-site backups |
| **Legal, Accounting & Local E-Invoicing** | `$180` | `$350` | `$850` | Cross-border entity bookkeeping (US LLC / AR SAS / CL SpA), local e-invoicing API (`ARCA`/`SII`/`CFDI`), DPA/ToS templates + fractional HSE legal review at scale |
| **Payment Processing (`~3.4%` blended Stripe/dLocal)** | `$50` | `$425` | `$1,870` | Stripe cards + dLocal/Mercado Pago (Webpay, PIX, wire transfers); drops to `~1%` on B2B wire/ACH enterprise invoices |
| **Fractional On-Demand Specialist Buffer** *(Optional)* | `$0` | `$150` | `$700` | Occasional freelance LATAM HSE consultant to audit new country packs (MX/CO/PE/BR) — zero full-time payroll |
| **TOTAL MONTHLY OPEX** | **`$552 / mo`** | **`$1,598 / mo`** | **`$5,158 / mo`** | Includes the localization pipeline line (+`$3 / $5 / $8`) |
| **Estimated Monthly Revenue (MRR)** | **`$1,500`** | **`$12,500`** | **`$55,000`** | Blended ARPU `~$300 → $500 → $550/mo` (Starter `$199` + Growth `$499` + Enterprise `$1,500+`) |
| **Solopreneur Pre-Tax Net Cash Flow** | **`+$948 / mo`** | **`+$10,902 / mo`** | **`+$49,842 / mo`** | |
| **Operating Margin** | **`63%`** | **`87%`** | **`91%`** | **Break-even at just 2 paying customers!** |

---

## 2. The "Heavy-AI Solopreneur" Operating Architecture

Traditional LATAM contractor-compliance vendors (`Bernhoeft`, `Sicop`, `Pronexo`) employ **50 to 300+ human analysts and support reps** to manually read ART/F30/PILA PDFs and answer subcontractor phone calls. That is why they charge high setup fees and take 3–5 days per review.

As a **Heavy-AI Solopreneur**, you replace **6 entire departments** with automated AI loops while keeping **zero BPO legal liability** (Host Company reviewers still click final four-eyes `Approve`/`Reject` on high-confidence AI drafts):

```mermaid
flowchart TD
    F["1 Solopreneur Founder<br/>(Strategy · Key Deals · Product Direction)"]
    F --> A1["1. AI Statutory OCR Engine<br/>(BYOAI Multimodal · AR/CL/MX/BR)"]
    F --> A2["2. WhatsApp AI Contractor Concierge<br/>(Deflects 85-90% of L1 Support)"]
    F --> A3["3. Autonomous Monthly Compliance Chaser<br/>(F.931 / F30 / ART / PILA Scheduler)"]
    F --> A4["4. Self-Serve Country-Pack Onboarding<br/>(Zero-Touch Tenant Setup in 5 Min)"]
    F --> A5["5. AI DevOps & SRE Watchdog<br/>(OTel/Grafana LGTM + Auto-Triage)"]
    F --> A6["6. AI Outbound & Demo Engine<br/>(AR/CL Plant & HSE Broker Pipeline)"]
```

### The 6 Autonomous AI Workflows

| Workflow | Replaces Traditional Role | How It Runs Autonomously | Monthly AI Spend *(at 25 Tenants)* | Human Escalation Trigger |
|---|---|---|---|---|
| **1. Statutory Document Pre-Verification** | 4–8 Document Analysts (BPO) | Built-in `PluggableDocumentPreVerifier` extracts policy #, Host CUIT/RUT match (*Cláusula de No Repetición*), monthly period (`YYYY-MM`), "Sin Multas" status, and expiry date with confidence score | `~$55 / mo` *(or `$0` with Tenant BYOAI)* | Host Compliance Reviewer performs 1-click four-eyes approval (`< 10 sec`) |
| **2. WhatsApp Contractor Concierge** | 2–3 Tier-1 Support Reps | RAG + authenticated tool-calling bot answers *"¿Por qué me rechazaron?"*, *"Mandame mi QR"*, accepts PDFs/photos via chat, and confirms upload status in Rioplatense Spanish / Chilean Spanish / Portuguese | `~$140 / mo` *(incl. Meta API)* | Escalates to founder inbox only when confidence `< 0.75` or billing/bug tag |
| **3. Monthly Compliance & Expiry Chaser** | Compliance Operations Coordinator | `ExpiryAlertBackgroundService` (single-leader via `gp_leases`) + automated WhatsApp/email cadence at Day 1, Day 7, Day 10, and Grace-Period Cutoff (`F.931`, `F30`, `ART Nómina`) | Included in WhatsApp/SMTP | Auto-blocks gate QR & flags Payment Hold on cutoff; HostAdmin can grant `<= 72h` waiver |
| **4. Self-Serve Country-Pack Onboarding** | Implementation Consultant | Tenant picks `Argentina` or `Chile` in `/host/profiles` → 1-click provisions statutory risk profiles, monthly rules, sample policies, and localized invite links | `$0` *(deterministic domain logic)* | Founder only joins calls for `$1,500+/mo` Enterprise SSO/turnstile deals |
| **5. AI DevOps, Local CI & SRE** | DevOps / QA Engineer | Antigravity multi-agent factory + `./scripts/ci-local.sh` 3-stage pre-merge gate (`checks.sh` `>= 0.95` Code Health + `i18n-check.py` + MongoDB 8.0 integration + chiseled container smoke) + `$0/mo` containerized local self-hosted GitHub runner (`compose.runner.yaml`) + Grafana LGTM alerts | `~$130 / mo` | Founder approves PRs and P1 production alerts |
| **6. AI Outbound & Partner Enablement** | 2 SDRs / Marketing | AI researches industrial parks, Vaca Muerta suppliers, Chilean mining contractors, and HSE consultancies; drafts hyper-localized regulatory outreach (`SRT`, `Ley 20.123`, `REPSE`) | `~$180 / mo` | Founder runs warm 20-min closing calls & partner sign-ups |

---

## 3. Heavy-AI Guardrails for a Solo Founder

To ensure Heavy-AI scaling never creates legal, security, or cash-flow blowups:

1. **Zero BPO Liability Boundary:** Your ToS and UI strictly state that AI extraction is an **assistive pre-verification tool**; legal approval remains the Host Company's four-eyes decision (`ApprovedByActorId` recorded in the SHA-256 hash chain).
2. **Token & Cost Circuit Breakers:** Enforce per-tenant monthly AI document quotas (e.g., `500` docs/mo on Starter, `2,500` on Growth) and encourage Enterprise tenants to plug in their own API keys (`BYOAI` — zero COGS to you!).
3. **Aggressive Support Deflection Target:** Measure **Human Support Tickets per 100 Active Contractors**; keep it `< 0.5 / month` by turning every recurring contractor confusion into a WhatsApp bot flow or UI micro-copy fix.
4. **Inflation-Resilient Billing in LATAM:** Price contracts in **USD** (settled via Stripe or local-currency wire/Mercado Pago/Webpay at the day's official exchange rate) so Argentina/regional currency volatility never erodes USD cloud/AI margins.

---

## 4. Founder Time Allocation Budget (Target: 35–40 hrs/week Solo)

| Activity | Target Weekly Hours | AI Leverage |
|---|---:|---|
| **Sales Calls & HSE Broker Partnerships (AR + CL)** | `14 hrs` | AI pre-researches prospects, drafts proposals & follow-ups |
| **Product Engineering (LATAM Phases L1–L4)** | `14 hrs` | Multi-agent coding factory + automated checks/perf gates |
| **Customer Success & L2 Escalations** | `6 hrs` | WhatsApp AI handles 85–90% of L1 contractor questions |
| **Admin, Billing, Security & FinOps Review** | `4 hrs` | Automated Stripe/dLocal invoicing + Grafana LGTM weekly digest |
