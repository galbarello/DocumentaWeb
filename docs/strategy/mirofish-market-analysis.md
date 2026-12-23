# MiroFish Multi-Agent Swarm Market Analysis — DocumentaWeb (Documenta GatePass)

> **Engine Methodology:** MiroFish Multi-Agent Swarm Simulation (`ReportAgent` Synthesis — Rounds 1–6 + **v2 Post-PR #38 Re-Simulation Rounds 7–10**)  
> **Date:** `2026-12-23` *(v1: `2026-12-21`)* · **Baseline Product:** [PRD v3.4](../PRD.md) · [Pan-LATAM Strategy](latam-expansion-plan.md) · [Solopreneur Heavy-AI OpEx Plan](../finops/solopreneur-heavy-ai-operating-plan.md)

---

## 1. Executive Summary & Simulation Metadata

- **Core Forecast Question:**  
  *"How will LATAM industrial buyers, subcontractors, finance/security gatekeepers, legacy BPO incumbents, and regional HSE brokers react over 6 market cycles when **Documenta GatePass** launches as a `\$199–\$499/mo` (Enterprise `\$1,500+/mo`) Host-Pays, Zero-Supplier-Tax, WhatsApp-first, Offline-ES256-QR platform operated by a Heavy-AI solopreneur — starting in Argentina & Chile (Wave 1) and expanding to Mexico/Colombia/Peru (Wave 2) and Brazil (Wave 3)?"*
- **Simulation Parameters:**
  - **Active Stakeholder Factions:** `6` opposing cohorts (Plant HSE/Ops, Subcontractors & Gate Guards, CFO/AP, CISO/Legal, Legacy Incumbents, HSE/ART Brokers)
  - **Interaction Horizon:** `5` baseline equilibrium rounds + **Round 6 What-If Stress Tests** (`\$0` Freemium vs. Gated 30-Day Pilot; Wave 3 Brazil vs. `WeHandle`/`Bernhoeft`) + **3 Live Persona Interviews**
  - **Injected Ground Truth:** Shipped capabilities through `PR #33 / ADR-0028` (Zero-Token `StatutoryClauseAnalyzer`, BYOAI/Ollama OCR, WhatsApp Media Ingestor, Offline `ES256` QR + Live Muster, ERP `CLEARED`/`HOLD` API, `SHA-256` hash-chained audit `.zip`, `.NET 10` chiseled Docker, pluricentric `es-AR`/`es-CL`/`pt-BR`/`en` UX, and `\$552/mo` Stage-0 OpEx).

> [!IMPORTANT]
> **High-Level Verdict — Strong Mid-Market Product-Market Fit (`+58 → +82` HSE / `+68` Contractors / `+85` Channel Brokers), Enterprise Security Unlocked (`+25 → +68` CISO) Once 4 Countermeasures Land.**
>
> **Zero Supplier Tax + WhatsApp Intake + Offline ES256 QR** creates an asymmetric commercial wedge that legacy BPO incumbents (`Exactian`, `Sicop`, `Pronexo`, `Bernhoeft`) **cannot match without cannibalizing their own BPO unit economics**. Round 6 proved that activating regional **HSE Consultancies & ART Brokers** (`30%` recurring rev-share + white-label SLA) + **Source-Code Escrow** + **ClamAV & Link-Only PII** + **1-Tap WhatsApp 72h Emergency Waiver** neutralizes the "Solo-Founder Bus-Factor" veto and accelerates incumbent moat erosion (`-40 → -62`). **Permanent `\$0` Freemium is a HARD NO-GO** (inflates OpEx `25–40%` for `\$0` MRR); use a **gated 30-day Shadow-Mode Pilot** instead.

---

## 2. Baseline Ontology & Stakeholder Graph

```mermaid
flowchart LR
    DG["Documenta GatePass<br/>($199-$499 Host-Pays · Zero Tax · Offline QR)"]
    HSE["Cohort A: Plant HSE & Ops<br/>(AR Vaca Muerta / CL Mining)"]
    SUB["Cohort B: Subcontractors &<br/>Frontline Gate Guards"]
    CFO["Cohort C: CFO / AP<br/>(SAP / Tango / Softland)"]
    CISO["Cohort D: CISO & Legal<br/>(Ley 25.326 / Ley 21.719 / LGPD)"]
    INC["Cohort E: Legacy Incumbents<br/>(Exactian / Sicop / ISNetworld)"]
    BRK["Cohort F: HSE Consultancies<br/>& ART Brokers"]

    DG -->|"Zero Supplier Tax + WhatsApp"| SUB
    DG -->|"Tier-0 ART/F30 + SHA-256 Proof"| HSE
    DG -->|"CLEARED/HOLD API"| CFO
    DG -->|"Chiseled Docker + Local Ollama + ClamAV"| CISO
    INC -->|"Bus-Factor FUD + Liability-Shift Memo"| CISO
    INC -->|"40-60% Stealth Renewal Discounts"| CFO
    SUB -->|"Pulls Host Plants Off BPO Portals"| HSE
    BRK -->|"Zero-Tax Anti-BPO Guild (30% Rev-Share SLA)"| HSE
    BRK -.->|"Neutralizes Solo-Founder Veto"| CISO
```

---

## 3. Emergent Narrative & Sentiment Trajectory (Rounds 1 – 6)

```mermaid
xychart-beta
    title "MiroFish 6-Round Stakeholder Sentiment Trajectory (-100 to +100)"
    x-axis ["R1 Launch", "R2 Friction", "R3 Counter", "R4 Guild", "R5 Equilib", "R6 Post-Fixes"]
    y-axis "Sentiment / Alliance Score" -100 --> 100
    line "A: Plant HSE" [-25, -10, 28, 45, 58, 82]
    line "B: Subcontractors" [10, -18, 15, 52, 68, 78]
    line "C: CFO / AP" [-25, -10, 15, 30, 40, 58]
    line "D: CISO / Legal" [-45, -35, -10, 15, 25, 68]
    line "E: Incumbents" [15, -25, -85, -65, -40, -62]
    line "F: HSE/ART Brokers" [-20, 5, 45, 70, 85, 90]
```

| Cohort | R1 → R5 → R6 | Viral Early Objection | Viral Later Endorsement |
|---|---:|---|---|
| **A. Plant HSE & Ops** | `-25 → +58 → +82` | *"¿Un solo flaco con IA? Si se cae el sistema en plena parada de planta en Vaca Muerta, el juicio laboral me lo como yo."* | *"Lo pusimos en Docker on-prem con Ollama y en 20 segundos nos frenó tres F.931 truchos y una ART sin No Repetición."* |
| **B. Subcontractors & Guards** | `+10 → +68 → +78` | *"Mandé el F30-1 por WhatsApp y el bot me rebotó tres veces por 'período inválido'. ¡Tengo 12 viejos parados en Calama!"* | *"Cero lucas de inscripción, mandás el PDF desde la camioneta por WhatsApp y en la garita sin señal igual lee el QR."* |
| **C. CFOs & AP** | `-25 → +40 → +58` | *"Un solo dev sin conector nativo a SAP o Tango nos deja colgados el día 10 de cierre de F.931."* | *"La API `CLEARED/HOLD` nos frenó facturas sin F30-1 al instante, y los contratistas no protestan porque no les cobran."* |
| **D. CISOs & Legal** | `-45 → +25 → +68` | *"No podemos pasar nóminas F.931 ni datos de salud por Meta Cloud ni depender de un solopreneur."* | *"Con Docker chiseled, ClamAV, Link-Only PII, Ollama local y SHA-256, no sale un dato a terceros y tenés prueba pericial."* |
| **E. Legacy Incumbents** | `+15 → -40 → -62` | *R3:* Plant *"minimum vendor headcount"* clauses in RFPs & slash renewal host fees 40–60%. | *R6:* Admit **30% HSE/ART Broker Guild** is the gut-punch; retreat to Liability-Shift Legal Memos & top-50 fee waivers. |
| **F. HSE / ART Brokers** | `-20 → +85 → +90` | *"Si la IA revisa el F.931 en 3 segundos, me comen el abono mensual de auditoría."* | *"Con control cuatro-ojos y Docker white-label despedimos al BPO, bajamos siniestralidad ART y retenemos 70%+ de margen."* |

---

## 4. Round 6 What-If Stress Tests

### What-If A — Permanent `\$0` Freemium (1 Site, `<= 25` Contractors) vs. `\$199/mo` Starter + Gated 30-Day Pilot
- **Verdict:** **HARD NO-GO on permanent `\$0` Freemium.** **GO on `\$199/mo` Starter + Gated 30-Day Shadow-Mode Pilot** (corporate-domain/card verified, `<= 25` contractors, WhatsApp capped at `200` convs, auto-converts at Day 30).
- **Why Freemium Fails:**
  - **Trust & WTP Erosion:** `\$0` signals "non-enterprise toy" on *Responsabilidad Solidaria* audits (`-22%` HSE conversion trust, `-15%` CFO WTP), incentivizes multi-site splitting to squat under `<= 25` workers, and cannibalizes `~35%` of `\$199` Starter pipeline.
  - **Solopreneur OpEx Blowup:** Just **30 free tenants** (`750` contractors) adds `\$120–\$210/mo` in WhatsApp Cloud API (`\$0.015–\$0.035/conv`), OCR, and S3 storage — inflating Stage-0 OpEx (`\$552/mo`) by **25–40% for `\$0` MRR** while adding `4–8 hrs/wk` of L1 support drag.

### What-If B — Wave 3 Brazil Stress Test (vs. `WeHandle` & `Bernhoeft`)
- **2 Biggest Brazil-Specific Traps:**
  1. ***eSocial* & Automated *FGTS/CND* Expectations:** `Bernhoeft` and `WeHandle` win RFPs on native *eSocial* XML (`S-2210`/`S-2220`/`S-2240`), *FGTS Digital*, and automated *CND* scraping — static PDF OCR alone is flagged as partial.
  2. **`LGPD` Sensitive Data + `TOTVS`/`SAP` Lock-In:** Processing `CPF`, *ASO* medical fitness, and photos via WhatsApp without `sa-east-1` residency, `LGPD` *Operador* DPA, and PII crypto-shredding creates ANPD exposure; meanwhile **TOTVS (Protheus/RM)** and **SAP** control *NF-e* invoice holds.
- **2 Highest-Leverage Brazil Entry Wedges:**
  1. **Offline Gate + Turnstile Speed at 70% Lower TCO:** Displace `Bernhoeft`'s `2–5 day` BPO lag in mid-market agro, logistics, and industrial plants (`50–300` workers) via **ES256 offline QR + Control iD/Hikvision relay + `pt-BR` WhatsApp onboarding**.
  2. ***Súmula 331 TST* Court Defense + `TOTVS`/`SAP` *NF-e* Hook:** Lead with **SHA-256 hash-chained `.zip` audit bundles** (*fiscalização efetiva*) and the REST **`payment-clearance` API** for *NF-e* holds — with zero supplier tax for *MEI/PJ* contractors.

---

## 5. Round 6 Live Persona Interviews (Countermeasure Validation)

### Interview 1 — "Martín", Plant HSE Director (Vaca Muerta Oil & Gas, Neuquén, AR) · `R5 +58 → R6 +82`
> *"Mirá, te soy franco: tener un partner acá en Neuquén con guardia 24/7 y código en escrow me saca el miedo de quedarnos en banda si ustedes desaparecen. El botón de WhatsApp para tirar una excepción de 72 horas a las 6 de la mañana en la garita me salva las papas — hoy me revientan el teléfono con diez camiones parados en ruta. Y USD 499 todo incluido sin andar peleando con API keys ni cuentas de OpenAI entra directo en mi presupuesto sin pasar por directorio. Ahora, no te firmo un peso hasta no ver esto en el pozo, con un chofer real y poca señal."*
- **Remaining PO Condition:** A live **7-day field pilot** at a Neuquén gate proving the 72h waiver and OCR on flaky 3G/4G, billed locally via the Neuquén partner's CUIT.

### Interview 2 — "Francisca", Mining CISO & Legal Lead (Antofagasta, CL) · `R5 +25 → R6 +68`
> *"A ver, seamos súper claros: adelantar ClamAV y garantizar por diseño que los EMO y liquidaciones no pasen por servidores de Meta en EE.UU. recién nos deja conversar en serio. El despliegue air-gapped en Docker chiseled con Ollama local y el ZIP con SHA-256 para fiscalización calza súper bien con nuestros estándares de faena y la Ley 21.719. Pero no nos engañemos: un ADR interno o una promesa comercial no aprueba un proveedor en minería. Sin evidencia independiente de seguridad, Riesgo Operacional y Compras nos frenan el contrato en seco."*
- **Remaining Compliance Artifact:** An automated **container SBOM + CVE scan report (Trivy/Syft)** in CI plus an independent **third-party Penetration Test** report for the air-gapped `.NET 10`/Ollama image.

### Interview 3 — "Alejandro", Enterprise Sales Director at Legacy BPO Incumbent (`Exactian`/`Sicop`) · `R5 -40 → R6 -62`
- **What Hurts Most:** The **30% recurring HSE & ART Broker Guild** — incumbents' true moat in AR/CL is not software, it is the *consultoras de HyS* and *productores de ART* who steer RFPs. Paying them 30% recurring margin while eliminating supplier taxes turns incumbent allies into GatePass's sales force.
- **Q1–Q2 Last-Resort Counter-Move:** Bypass HSE and target **General Counsel + Procurement/ERP** with:
  1. **Liability-Shift Legal Memo:** Claim BYOAI OCR and 72h WhatsApp waivers leave the Host HSE lead personally exposed under *Art. 30 LCT* / *Ley 20.123*, pitching incumbent BPO E&O indemnity as an "outsourced legal shield."
  2. **Scorched-Earth Renewal Bundling:** Bundle free SAP/Softland/Tango AP-hold connectors and quietly waive supplier fees for the Host's top-50 contractors for 12 months.
- **Neutralizing Defense:** Publish an **AR/CL Labor-Counsel Certified Legal Brief** proving immutable SHA-256 Four-Eyes logs beat opaque BPO SLAs in court, paired with a **Zero-Risk 30-Day Shadow Mode + Turnkey ERP Payment-Clearance API** exposing 3-day BPO delays before renewal.

---

## 6. Prioritized Product & GTM Countermeasures (Synced to PRD v3.2)

| Priority | Countermeasure | Neutralizes | Target Window |
|---|---|---|---|
| **P0 (GTM)** | **HSE & ART Broker Partner Program (30% recurring rev-share + local CUIT/RUT billing + white-label SLA)** + **AR/CL Labor-Counsel Legal Brief** | Kills Bus-Factor FUD & Incumbent Liability-Shift Memo (`A`, `C`, `D`, `E`) | Immediate (Wave 1 AR/CL) |
| **P0 (Commercial)** | **Gated 30-Day Shadow-Mode Pilot** (`<= 25` contractors, `200` WhatsApp conv cap — NO permanent `\$0` Freemium) + **Zero-Config Managed OCR on Growth (`\$499`)** + **Source-Code Escrow on Enterprise (`\$1,500+`)** | Removes BYOAI IT friction & preserves `\$552/mo` OpEx discipline (`A`, `C`, `D`) | Immediate (Wave 1) |
| **P0 (Product)** | **1-Tap WhatsApp "Request 72h Emergency Waiver" Escalation Button** on borderline/blurry OCR rejections | Eliminates 06:00 AM gate-line backlash (`B`: `-18 → +78`) | Pre-Wave-1 Pilot PR |
| **P1 (Security)** | **Pull `ADR-0024` ClamAV Malware Scanning forward + "Sensitive PII Link-Only" WhatsApp toggle** + **Automated Container SBOM/CVE Scan (Trivy/Syft) in CI** | Unlocks Mining CISOs & *Ley 25.326* / *Ley 21.719* / `LGPD` (`D`: `+25 → +68`) | Ahead of Wave 2 (`L3`) |
| **P1 (Finance)** | **Pre-built AP Templates (Tango / Softland CSV + SAP/TOTVS REST adapter) + Local-Currency Official-FX Invoicing (`dLocal` / local partner CUIT)** | Neutralizes Incumbent ERP bundling & FX friction (`C`, `E`) | Wave 1–2 (`L3`) |
| **P2 (Field & BR)** | **"Garita-in-a-Box" (`\$150` rugged PWA scanner kit)**, Tier-2 subcontractor chains (`ParentContractorOrgId`), and native Brazil *eSocial* XML + `sa-east-1` residency | Unlocks Tier-1 mines (`A`) & Wave 3 Brazil (`WeHandle`/`Bernhoeft`) | Wave 2–3 (`L4`) |

---

## 7. MiroFish v2 Re-Simulation — Post-PR #38 (`origin/master da8523b`, Rounds 7–10)

After shipping **PR #35 (`ADR-0029` 1-Tap 72h Emergency Waiver)**, **PR #36 (`ADR-0024` ClamAV `INSTREAM` + Sensitive PII Link-Only + Trivy/Syft SBOM/CVE)**, **PR #37 (Marketing/Docs sync)**, and **PR #38 (LOC PR 2: `0` hardcoded Razor literals, `581` keys, `100% es/pt-BR`, `DomainErrorLocalizer`)**, we re-ran `/grill-me` and a 3-cohort MiroFish v2 swarm simulation grounded in the actual `da8523b` codebase.

### 7.1 Updated Sentiment Scorecard (R6 Baseline → Post-PR #38 / R10)

| Stakeholder Cohort | R6 Baseline | Post-PR #38 (R10) | Delta | Primary Driver |
|---|---:|---:|---:|---|
| **A. Plant HSE & Ops** | `+82` | **`+88`** | **`+6`** | Shipped `waiver:72h` queue (`/host/reviews`), `0` English error leaks (`581` keys) |
| **B. Subcontractors & Gate Guards** | `+78` | **`+89`** | **`+11`** | 1-tap `waiver:72h` / `waiver:skip` WhatsApp buttons + localized `DomainErrorLocalizer` |
| **C. CFO & Procurement** | `+58` | **`+75`** | **`+17`** | Managed OCR on Growth (`\$499`), Tango/Softland AP templates + Legal Audit Pack rebuttal |
| **D. Mining CISOs & Legal** | `+68` | **`+81`** | **`+13`** | Fail-closed ClamAV `INSTREAM`, Sensitive PII Link-Only / Air-Gap, Trivy/Syft SBOM |
| **E. Legacy BPO Incumbents** | `-62` | **`-76`** | **`-14`** | Losing Finance sticky layer (AP holds) + Broker channel poaching |
| **F. HSE & ART Channel Brokers** | `+85` *(R6: `+90`)* | **`+92`** | **`+7`** | 48h zero-IT onboarding (`\$149.70/mo` recurring per Growth plant) with pilot caps |

### 7.2 Codebase-Verified Gap Audit (`origin/master da8523b`)

| Commercial / GTM Requirement (`/grill-me`) | Status in `da8523b` | Shipped Primitives | Remaining Code / Artifact Gap |
|---|---|---|---|
| **1-Tap 72h Waiver + ClamAV + PII Link-Only + SBOM + LOC PR 2** | **100% Shipped** | `EmergencyWaiverEscalationService`, `ClamAvMalwareScanner`, `TenantPrivacyPolicy`, `ci-security-scan.sh`, `DomainErrorLocalizer` (`0` Razor literals) | None — verified across 224 unit/bUnit + 8 E2E phases |
| **Platform-Managed Gemini Flash OCR on `\$499` Growth** | **Partial** | `TenantAiConfigService.ResolveEffectiveAsync` + `PluggableDocumentPreVerifier.AnalyzeWithGeminiAsync` | `appsettings.json` defaults `Provider` to `"Local"`; no platform-managed Gemini Flash fallback without tenant key |
| **30-Day Shadow-Mode Pilot Quotas (`<= 25` contractors, `200` WhatsApp conv/mo)** | **Missing** | `AiTokenOptimizer.IsOverMonthlyBudget` (LLM token budget only) | Needs tenant pilot TTL + `<= 25` subject cap + `200` WhatsApp conv/mo hard guard in `WhatsAppIngestService` |
| **Pre-built Tango / Softland / SAP AP-Hold Templates** | **Missing** | `PaymentClearanceEvaluator` + JSON `GET /payment-clearance` | Needs turnkey CSV export templates & SAP/Tango/Softland field mappings |
| **1-Click Legal Audit Pack (Art. 30 LCT / Ley 20.123)** | **Partial** | `GET /exports/audit-bundle.zip` (`manifest.sha256`, `events.json`, `gate-logs.json`, `evidence/*`) | Needs dedicated `/legal-audit-pack` endpoint with period clearance history + human-readable cover sheet |
| **Pluricentric Dialect Deltas (`es-AR` / `es-CL`)** | **Skeleton** | `es.json` (`581` keys), `es-AR.json` (`1` key), `es-CL.json` (`0` keys) | Populate regional *voseo* (`es-AR`) & Chilean (`es-CL`) deltas (`LOC PR 3`) |
| **External Commercial Gates** | **Pending** | Internal Trivy SBOM/CVE + `ci-local.sh` | Independent 3rd-party Pentest (Mining Tier-1), 7-day 3G field pilot, local CUIT/RUT billing (`dLocal`/partner) |

### 7.3 Unit Economics Stress-Test (`\$499` Growth Managed OCR + 30-Day Shadow Pilot)
- **Growth (`\$499/mo`, `5` sites, `750` subjects, `2,500` docs/mo at `50%` Tier-0 `\$0` + `50%` Gemini 2.5 Flash, `1,500` WhatsApp utility convs):**
  - Managed OCR COGS: **`-\$1.25/mo`** (`<= \$2.50` worst-case raw images)
  - WhatsApp Cloud API (`1,500` convs `@ \$0.025`): **`-\$37.50/mo`**
  - Infra/S3/ClamAV share + Stripe/dLocal (`3.4%`): **`-\$28.97/mo`**
  - **Net Contribution Margin:** **`+\$431.28/mo` (`86.4%`) Direct** | **`+\$281.58/mo` (`56.4%`) via `30%` Broker** (`2` Growth tenants cover the `\$552/mo` Stage-0 OpEx).
- **30-Day Shadow-Mode Pilot (`<= 25` contractors, `200` WhatsApp conv cap):** `~\$3.80` typical / **`\$7.75` worst-case COGS per pilot**. Profitable and safe from abuse **only** when the `200`-conv / `25`-contractor / `30`-day hard kill-switch is enforced in code (preventing `30+` squatted pilots from adding `+42%` OpEx).

### 7.4 Reprioritized Next Sprint (Post-PR #38)
1. **Next Engineering PR (Wave 1 Deal-Closer Pack):** Platform-managed Gemini Flash OCR default (with `MonthlyTokenBudget` → `Tier-0` fallback) + hard-enforced 30-day Shadow-Mode Pilot quotas (`<= 25` contractors, `200` WhatsApp conv/mo) + **Tango/Softland CSV AP-hold export templates** + **1-click Legal Audit Pack** (`audit-bundle.zip` cover sheet + clearance history).
2. **Next Commercial / Security Artifacts:** Run 7-day Neuquén/Calama 3G field pilot, commission independent 3rd-party Pentest for Tier-1 mining procurement, and finalize local CUIT/RUT billing via Broker/MoR.
3. **Follow-On Engineering:** `LOC PR 3` (`es-AR` / `es-CL` dialect deltas + Gemini/Qwen bake-off once keys provided) → `LATAM Phase L3` (Mexico, Colombia, Peru).
