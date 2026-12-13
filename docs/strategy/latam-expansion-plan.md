# Pan-LATAM Market Opportunity & Expansion Plan — Documenta GatePass

- **Version:** `1.0`
- **Date:** `2026-12-13`
- **Beachhead Priority:** **Wave 1 — Argentina & Chile (Southern Cone)** → Wave 2 (Mexico, Colombia, Peru) → Wave 3 (Brazil) → Wave 4 (Rest of LATAM)
- **Related Docs:** [PRD.md](../PRD.md) · [Cloud Cost Comparison](../finops/cloud-cost-comparison.md) · [Solopreneur OpEx & Heavy-AI Plan](../finops/solopreneur-heavy-ai-operating-plan.md) · [ADR Index](../adr/README.md)

---

## 1. Executive Summary & Competitive Wedge

Latin America is one of the highest-urgency global markets for contractor & equipment site-access compliance due to **strict statutory joint and several liability (*Responsabilidad Solidaria* / Brazil *Súmula 331 TST*)**. Across Argentina, Chile, Mexico, Colombia, Peru, and Brazil, if a subcontractor fails to pay social security, occupational risk insurance, or mandatory safety training and an incident or labor audit occurs, the **Host Company pays twice** (fines, lawsuits, and site shutdowns).

### Why Documenta GatePass Beats Regional & Global Incumbents

| Dimension | Legacy LATAM Portals *(Exactian, Sicop, Pronexo, Bernhoeft)* | Global TPRM *(ISNetworld, Avetta)* | Modern Brazil Challenger *(WeHandle)* | **Documenta GatePass** |
|---|---|---|---|---|
| **Document Review Speed** | Manual BPO (`2–5 business days`) | Manual review (`3–7 days`) | AI-assisted (`minutes`) | **BYOAI Multimodal OCR (`seconds`) + Four-Eyes Human Control** |
| **Offline Physical Gate QR** | Online lookup only (fails in mines/oilfields) | Weak office-only prequal | Basic web check-in | **Native ES256 Offline Worker + Equipment QR + Live Muster** |
| **Tamper-Evident Legal Proof** | Mutable CRUD database | Mutable CRUD database | Mutable CRUD database | **SHA-256 Event Hash Chain + Signed Auditor `.zip` Bundles** |
| **Self-Hosted / Air-Gap** | Cloud SaaS only | Cloud SaaS only | Cloud SaaS only | **100% Chiseled Docker / K8s + Self-Hosted Ollama BYOAI** |
| **Commercial Model** | Opaque enterprise BPO + setup fees | Punitive `$1k–$10k/yr` supplier tax | Enterprise quote | **Host-Pays Transparent SaaS (Zero Supplier Tax)** |
| **Unit Economics (Post-PR #18)** | High legacy cloud + BPO headcount | High | Medium | **`$80–$110/mo` for 300+ concurrent users (`$0.01–$0.02`/worker/mo)** |

---

## 2. Market Sizing (TAM / SAM / SOM) & 4-Wave Rollout

- **Macro Industrial Base:** LATAM construction (`~$675B–$700B+`), Copper & Lithium Triangle mining (`CL`, `AR`, `PE`, `BO`), Oil & Gas / Renewables (`Vaca Muerta`, `Pre-Salt BR`, solar/wind), nearshoring manufacturing (`MX`, `CO`, `CR`), and agro-industry/ports.
- **TAM (Pan-LATAM Operations, Contractor & Field Workforce SaaS):** **`$1.2B – $1.5B / yr`** (~22–25% CAGR).
- **SAM (LATAM Contractor Compliance & Gate Access SaaS):** **`$300M – $500M / yr`**
  - Brazil `~44%` (`$130M–$220M`) · Mexico `~22%` (`$65M–$110M`) · Southern Cone `AR/CL/UY` `~16%` (`$50M–$80M`) · Andean `CO/PE/EC` `~14%` (`$42M–$70M`) · Central America & Caribbean `~4%` (`$12M–$20M`).
- **3-Year SOM Target (`1.5%–3.0%` of SAM):** **`$4.5M – $15M ARR`** (~300–800 host companies).

### 4-Wave Geographic Rollout (Argentina + Chile Beachhead First)

| Wave | Markets | Timeline | Wedge Verticals | Incumbents Displaced |
|---|---|---|---|---|
| **Wave 1 (Beachhead)** | **Argentina, Chile** *(+ Uruguay)* | Months 1–4 | Vaca Muerta oil & gas, Lithium/Copper mining, Agro/Ports, Food/Beverage & Industrial plants | Exactian, Sicop, Pronexo |
| **Wave 2** | **Mexico, Colombia, Peru** | Months 4–8 | Nearshoring manufacturing (`REPSE` enforcement in MX), Oil/Logistics (`CO`), Mining (`PE`) | Sicop, Avetta, Local ERP add-ons |
| **Wave 3** | **Brazil** (`44%` of LATAM) | Months 8–12 | Heavy industry, Agribusiness, Energy, Utilities, Retail (requires `pt-BR`, `LGPD`, `eSocial`, `PIX/NF-e`, `sa-east-1`) | Bernhoeft, WeHandle, Gedoc, SOC |
| **Wave 4** | **Ecuador, Paraguay, Bolivia, Panama, Costa Rica, Dom. Rep.** | Months 12–18 | Self-serve Country Packs + regional HSE broker partners | Spreadsheets & paper binders |

---

## 3. Country-by-Country Statutory Compliance Matrix

| Country | Core Liability Law | Company-Level Docs | Worker-Level Docs | Equipment / Vehicle Docs | Tax / Person IDs | Cadence |
|---|---|---|---|---|---|---|
| **Argentina (Wave 1)** | Ley 19.587 / LCT Art. 30 / SRT | **ART** + **Cláusula de No Repetición** (Host CUIT), **AFIP/ARCA F.931** + pago, **SVO** | ART *Nómina* / *Alta Temprana*, *Apto Médico*, **EPP (Res. 299/11)**, Trabajo en Altura | **VTV/RTO**, *Seguro Automotor* + No Repetición, Grúas/Autoelevadores (*IRAM*) | `CUIT`/`CUIL` (mod-11), `DNI` | **Monthly** (F.931, Nómina ART) + Annual |
| **Chile (Wave 1)** | Ley 20.123 / DS 44 / Ley Karin | **Certificado F30 & F30-1** (DT), Adhesión Mutual (**ACHS / Mutual / IST**) | Contrato + Anexos, **ODI / DAS** (*Derecho a Saber*), *Examen Altura Física/Geográfica*, **SERNAGEOMIN** | *Revisión Técnica*, *SOAP*, Certificación Maquinaria | `RUT` (mod-11) | **Monthly** (F30/F30-1 tied to invoice release!) |
| **Mexico (Wave 2)** | Reforma Subcontratación (LFT) / NOMs | **REPSE** (STPS), **Opinión 32-D** (SAT/IMSS/INFONAVIT), **SUA** | Alta IMSS / Cédula SUA, **DC-3** (`NOM-009` altura, `NOM-029` eléctrica, `NOM-033` confinados) | Mantenimiento maquinaria, *Póliza RC* | `RFC`, `CURP` | **Monthly** (SUA/32-D) + Quarterly (ICSOE/SISUB) + 3-yr REPSE |
| **Colombia (Wave 2)** | SG-SST (Dec. 1072 / Res. 0312) | **ARL** (Riesgo I–V), Estándares Mínimos **SG-SST**, RUT | **PILA** mensual, **Trabajo en Alturas** (Res. 4272/2021), *Concepto Médico* | **SOAT**, *Tecnomecánica*, Cert. Izaje | `NIT` (mod-11), `CC` | **Monthly** (PILA) + Annual |
| **Peru (Wave 2)** | Ley 29783 / SUNAFIL | **SCTR** (*Salud + Pensión*), **PLAME / T-Registro**, RISST | Trama SCTR, **EMO** (*Examen Médico*), 4×/año capacitaciones SST | *SOAT*, *CITV*, Operatividad equipos | `RUC` (mod-11), `DNI` | **Monthly** (SCTR/PLAME) + Annual |
| **Brazil (Wave 3)** | CLT / Súmula 331 TST / NRs / **LGPD** | **CNPJ**, **CND** (Federal/FGTS/Trabalhista), **PGR (NR-01)**, **PCMSO (NR-07)**, **eSocial** (`S-2210/2220/2240`) | **ASO**, **NR-35** (altura), **NR-10** (elétrica), **NR-33** (confinados), **Ficha de EPI** | *ART (CREA)*, **NR-12** | `CNPJ` & `CPF` (dual check-digit) | **Monthly** (FGTS/INSS/eSocial) + Annual |

---

## 4. Phased Engineering Roadmap (LATAM Phases L1 – L4)

1. **Phase L1 — Southern Cone & Trilingual Core (`feat/latam-phase-l1-core` — IN PROGRESS):**
   - Full trilingual `en` / `es` / `pt-BR` localization (`UiLocalizer`).
   - Mathematical National Tax & Personal ID validators (`CUIT/CUIL`, `RUT`, `RFC`, `CNPJ/CPF`, `NIT`, `RUC`).
   - One-click **LATAM Country Compliance Packs** (`AR`, `CL` featured first + `MX`, `CO`, `PE`, `BR`).
   - **Monthly Rolling Period Compliance Engine** (`RulePeriodicity.MonthlyRolling`, `DueDayOfMonth`, `GraceDays`) + **Invoice Payment-Clearance API** (`GET /api/v1/tenants/{t}/contractors/{orgId}/payment-clearance?period=YYYY-MM`) for F30 / F.931 / PILA / SUA / SCTR / FGTS invoice holds.
2. **Phase L2 — WhatsApp-First & Statutory BYOAI:**
   - `WhatsAppNotificationChannel` (Meta Cloud API / webhook adapter for invite links, QR badges, expiry nudges, inbound PDF/photo upload).
   - Country-tuned BYOAI statutory prompts (*Cláusula de No Repetición* Host CUIT match, F30 "Sin Multas" extraction, REPSE folio check, multi-worker *Nómina* PDF matching).
   - LGPD / LATAM worker consent capture & crypto-shredding PII retention controls.
3. **Phase L3 — Brazil Scale, Tier-2 Chains & Physical Gate Relays:**
   - Tier-2 Subcontractor chains (`ParentContractorOrgId`) & Vehicle/Fleet compliance presets.
   - Local edge relay bridge for **ZKTeco / Hikvision / Control iD / Paxton** turnstiles & barriers.
   - Multi-region K8s Kustomize overlays (`sa-east-1` São Paulo + `mx-central-1` Querétaro).
4. **Phase L4 — Commercial Metering, Local Rails & Gov Registry Connectors:**
   - Tenant plan quotas & metering; Stripe + dLocal / Mercado Pago (PIX, Boleto, Webpay, PSE, local transfers); automated Government Registry verifiers (`REPSE`, `CNPJ`, `F30`, `ARCA`).

---

## 5. Commercial Packaging (Host-Pays, Zero Supplier Tax)

| Plan | Target Customer | Included Scope | Monthly (USD) | Annual (USD) |
|---|---|---|---:|---:|
| **Starter** | Single plant, warehouse, or site | 1 Site, up to 150 active workers/equipment, 1 Country Pack, Offline PWA QR | **$199 / mo** | **$1,990 / yr** |
| **Growth** | Multi-site manufacturer / agro-exporter | Up to 5 Sites, 750 subjects, BYOAI OCR, WhatsApp alerts, Monthly Compliance + Payment Clearance | **$499 / mo** | **$4,990 / yr** |
| **Enterprise / Industrial** | Mining, Oil & Gas, Utilities, Tier-1 Construction | Unlimited sites, SSO/OIDC, Turnstile relay, Tier-2 chains, Self-Hosted Docker/K8s or Dedicated `sa-east-1` cluster | **$1,500 – $3,500+ / mo** | **$18k – $42k+ / yr** |

For the full **Solopreneur Operational Cost (OpEx) Model & Heavy-AI Autonomous Operating Plan**, see [`docs/finops/solopreneur-heavy-ai-operating-plan.md`](../finops/solopreneur-heavy-ai-operating-plan.md).
