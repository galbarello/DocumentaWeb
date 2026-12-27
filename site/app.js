(() => {
  const STATE = {
    lang: "es-AR",
    theme: "dark",
    simKey: "cleared",
    country: "AR",
    videoCat: "all",
    billing: "monthly",
    videos: []
  };

  const SIM_SCENARIOS = {
    cleared: {
      online: true,
      granted: true,
      banner: { "es-AR": "ACCESO AUTORIZADO", "es-CL": "ACCESO AUTORIZADO", "pt-BR": "ACESSO LIBERADO", en: "ACCESS GRANTED" },
      subject: "Carlos Méndez · DNI 34.812.904",
      org: "Patagonia Servicios Industriales S.R.L.",
      mode: "Online · Gate 1 (Planta Norte)",
      detail: "ART + Cláusula No Repetición (CUIT 30-71122334-3) · F.931 vigente · Altura OK",
      hash: "ES256 kid:gp-acme-2026-01 · sha256:9f84c2e1...7a0b · Muster: 142 en planta"
    },
    missing_clause: {
      online: true,
      granted: false,
      banner: { "es-AR": "ACCESO DENEGADO", "es-CL": "ACCESO DENEGADO", "pt-BR": "ACESSO BLOQUEADO", en: "ACCESS DENIED" },
      subject: "Martín Rojas · DNI 38.104.221",
      org: "Montajes del Sur S.A.",
      mode: "Online · Gate 2 (Vaca Muerta)",
      detail: "BLOCKED: host-tax-id-not-found (falta Cláusula de No Repetición a favor de la planta)",
      hash: "AuditEvent #48219 · sha256:3c91a0d4...f219 · Alerta enviada por WhatsApp"
    },
    offline: {
      online: false,
      granted: true,
      banner: { "es-AR": "AUTORIZADO (OFFLINE)", "es-CL": "AUTORIZADO (OFFLINE)", "pt-BR": "LIBERADO (OFFLINE)", en: "GRANTED (OFFLINE)" },
      subject: "Lucía Vega · RUT 17.842.310-4",
      org: "Andes Minería & Izaje SpA",
      mode: "Modo Avión · Web Crypto ES256 JWKS Caché",
      detail: "F30-1 Sin Multas + Mutual + Examen Altura Geográfica verificados localmente",
      hash: "IndexedDB Queue #7 (pendiente sync) · ES256 local sig VALID (2.4 ms)"
    },
    equipment_hold: {
      online: true,
      granted: false,
      banner: { "es-AR": "BLOQUEADO · MAINTENANCE HOLD", "es-CL": "BLOQUEADO · MAINTENANCE HOLD", "pt-BR": "BLOQUEADO · MAINTENANCE HOLD", en: "DENIED · MAINTENANCE HOLD" },
      subject: "Plataforma Tijera #LAD-409 (Maquinaria)",
      org: "Elevadores Industriales S.A.",
      mode: "Online · Portón Equipos",
      detail: "BLOCKED: Checklist pre-uso 07:12 falló ítem crítico [HYD-LEAK: fuga hidráulica]",
      hash: "EquipmentAggregate v14 · sha256:e72d44a8...91bc · Mantenimiento notificado"
    }
  };

  const COUNTRIES = {
    AR: {
      badge: "Wave 1 · Beachhead",
      law: "Ley 19.587 · LCT Art. 30 (Responsabilidad Solidaria) · SRT",
      tax: "CUIT / CUIL (mod-11) · DNI",
      payment: "Retención automática de facturas si falta F.931 o Nómina ART del mes",
      rules: [
        "ART + Cláusula de No Repetición con validación automática de CUIT de planta",
        "AFIP / ARCA F.931 + comprobante de pago mensual recurrente (YYYY-MM)",
        "Seguro de Vida Obligatorio (SVO), Apto Médico y EPP (Res. 299/11)",
        "VTV / RTO, Seguro Automotor con No Repetición y certificación de grúas IRAM"
      ]
    },
    CL: {
      badge: "Wave 1 · Beachhead",
      law: "Ley 20.123 (Subcontratación) · DS 44 · Ley Karin",
      tax: "RUT (mod-11)",
      payment: "Bloqueo automático de Estados de Pago sin Certificado F30-1 'Sin Multas'",
      rules: [
        "Certificado DT F30 y F30-1 con verificación automática 'sin multas laborales'",
        "Adhesión Mutual (ACHS / Mutual / IST) y nómina mensual de cotizaciones",
        "Contrato + Anexos, ODI / DAS (Derecho a Saber) y Examen Altura Geográfica",
        "SERNAGEOMIN, Revisión Técnica, SOAP y certificación de maquinaria"
      ]
    },
    MX: {
      badge: "Wave 2 · Nearshoring (Live)",
      law: "Reforma Subcontratación (LFT) · STPS NOMs",
      tax: "RFC · CURP (SAT Registry)",
      payment: "Bloqueo SAP / TOTVS (CSV & JSON) sin Opinión 32-D positiva y SUA del período",
      rules: [
        "Registro REPSE vigente (STPS) para servicios especializados",
        "Opinión de Cumplimiento 32-D positiva (SAT / IMSS / INFONAVIT)",
        "Alta IMSS, Cédula SUA mensual e informativas ICSOE / SISUB",
        "Constancias DC-3 (NOM-009 altura, NOM-029 eléctrica, NOM-033 confinados)"
      ]
    },
    CO: {
      badge: "Wave 2 · Andean (Live)",
      law: "SG-SST (Decreto 1072 / Res. 0312)",
      tax: "NIT (mod-11 · DIAN Registry) · CC",
      payment: "Control mensual de planilla PILA + exportación SAP / TOTVS antes de liberar factura",
      rules: [
        "Planilla PILA mensual pagada (ARL / EPS / AFP)",
        "Certificado ARL (Riesgo I–V) y Estándares Mínimos SG-SST",
        "Certificado Trabajo Seguro en Alturas (Res. 4272/2021) + Concepto Médico",
        "SOAT, Revisión Tecnomecánica y certificación de izaje"
      ]
    },
    PE: {
      badge: "Wave 2 · Mining (Live)",
      law: "Ley 29783 (SST) · SUNAFIL",
      tax: "RUC (mod-11 · SUNAT Registry) · DNI",
      payment: "Retención de pago SAP / TOTVS sin póliza SCTR Salud + Pensión vigente",
      rules: [
        "SCTR Salud y Pensión mensual + trama de trabajadores asegurados",
        "PLAME / T-Registro y cumplimiento RISST",
        "Examen Médico Ocupacional (EMO) y 4 capacitaciones anuales SST",
        "SOAT, CITV y certificado de operatividad de maquinaria"
      ]
    },
    BR: {
      badge: "Wave 3 · 44% LATAM",
      law: "CLT · Súmula 331 TST · NRs · LGPD",
      tax: "CNPJ & CPF (dual check-digit)",
      payment: "Trava de pagamento sem guias FGTS / INSS e eventos eSocial",
      rules: [
        "CND Federal / FGTS / Trabalhista + PGR (NR-01) e PCMSO (NR-07)",
        "eSocial (S-2210 / S-2220 / S-2240) e ASO ocupacional vigente",
        "NR-35 (altura), NR-10 (elétrica), NR-33 (confinados) e Ficha de EPI",
        "ART (CREA) e conformidade NR-12 para máquinas e equipamentos"
      ]
    }
  };

  function t(key) {
    const dict = window.SITE_I18N[STATE.lang] || window.SITE_I18N["es-AR"];
    return dict[key] || window.SITE_I18N.en[key] || key;
  }

  function applyTranslations() {
    document.documentElement.lang = STATE.lang;
    document.querySelectorAll("[data-i18n]").forEach((el) => {
      el.innerHTML = t(el.dataset.i18n);
    });
    renderSimulator();
    renderCountry();
    renderVideos();
    renderPricing();
  }

  function renderSimulator() {
    const s = SIM_SCENARIOS[STATE.simKey];
    document.querySelectorAll(".sim-btn").forEach((b) => {
      b.classList.toggle("active", b.dataset.sim === STATE.simKey);
    });
    const banner = document.getElementById("sim-banner");
    banner.className = "scanner-banner " + (s.granted ? "granted" : "denied");
    document.getElementById("sim-banner-text").textContent = s.banner[STATE.lang] || s.banner.en;
    document.getElementById("sim-conn").textContent = s.online ? "● ONLINE" : "✈ OFFLINE (ES256)";
    document.getElementById("sim-conn").className = "status-chip " + (s.online ? "status-ok" : "status-warn");
    document.getElementById("sim-subject").textContent = s.subject;
    document.getElementById("sim-org").textContent = s.org;
    document.getElementById("sim-mode").textContent = s.mode;
    document.getElementById("sim-detail").textContent = s.detail;
    document.getElementById("sim-hash").textContent = s.hash;
  }

  function renderCountry() {
    const c = COUNTRIES[STATE.country];
    document.querySelectorAll(".country-tab").forEach((b) => {
      b.classList.toggle("active", b.dataset.country === STATE.country);
    });
    document.getElementById("country-badge").textContent = c.badge;
    document.getElementById("country-law").textContent = c.law;
    document.getElementById("country-tax").textContent = c.tax;
    document.getElementById("country-payment").textContent = c.payment;
    const ul = document.getElementById("country-rules");
    ul.innerHTML = c.rules.map((r) => `<li><span>✓</span><span>${r}</span></li>`).join("");
  }

  function renderVideos() {
    const grid = document.getElementById("video-grid");
    const items = STATE.videos.filter((v) => STATE.videoCat === "all" || v.category === STATE.videoCat);
    grid.innerHTML = items.map((v) => {
      const title = (v.title && (v.title[STATE.lang] || v.title.en)) || v.id;
      const summary = (v.summary && (v.summary[STATE.lang] || v.summary.en)) || "";
      const mins = Math.floor(v.durationSeconds / 60);
      const secs = String(v.durationSeconds % 60).padStart(2, "0");
      const statusLabel = v.status === "published" && v.embedUrl ? "● LIVE" : "Google Vids";
      return `
        <article class="video-card" data-vid="${v.id}" tabindex="0" role="button">
          <div class="video-thumb">
            <img src="${v.thumbnail}" alt="${title}" loading="lazy" />
            <div class="play-badge"><div class="play-circle">▶</div></div>
            <span class="dur-chip">${mins}:${secs}</span>
          </div>
          <div class="video-body">
            <div class="video-meta"><span>${v.id} · ${v.phase}</span><span>${statusLabel}</span></div>
            <h3>${title}</h3>
            <p>${summary}</p>
          </div>
        </article>`;
    }).join("");

    grid.querySelectorAll(".video-card").forEach((card) => {
      const open = () => openVideoModal(card.dataset.vid);
      card.addEventListener("click", open);
      card.addEventListener("keydown", (e) => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); open(); } });
    });
  }

  function openVideoModal(vidId) {
    const v = STATE.videos.find((x) => x.id === vidId);
    if (!v) return;
    const title = v.title[STATE.lang] || v.title.en;
    const summary = v.summary[STATE.lang] || v.summary.en;
    document.getElementById("vid-modal-title").textContent = `${v.id}: ${title}`;
    document.getElementById("vid-modal-sub").textContent = `${v.persona} · ${v.durationSeconds}s · ${summary}`;
    const player = document.getElementById("vid-modal-player");
    if (v.embedUrl) {
      const viewUrl = v.embedUrl.replace(/\/preview$/, "/view");
      player.innerHTML = `
        <iframe src="${v.embedUrl}" style="width:100%;aspect-ratio:16/9;border:0;border-radius:12px" allow="autoplay; fullscreen" allowfullscreen></iframe>
        <div style="margin-top:0.6rem;display:flex;justify-content:flex-end">
          <a class="btn btn-ghost btn-sm" href="${viewUrl}" target="_blank" rel="noopener">Abrir en Google Drive ↗</a>
        </div>`;
    } else {
      const scenes = (v.scenes || []).map((s) => `<li><strong>${s.time}</strong> — ${s.shot}<br/><span style="color:var(--emerald)">${s.callout}</span></li>`).join("");
      player.innerHTML = `
        <div class="hash-box" style="margin-bottom:0.8rem"><strong>Google Vids Prompt:</strong><br/>${v.googleVidsPrompt}</div>
        <ul class="scene-list">${scenes}</ul>`;
    }
    document.getElementById("video-modal").classList.add("open");
  }

  function updateRoi() {
    const workers = Number(document.getElementById("roi-workers").value);
    const sites = Number(document.getElementById("roi-sites").value);
    document.getElementById("roi-workers-val").textContent = workers;
    document.getElementById("roi-sites-val").textContent = sites;
    // Compare vs typical $12/worker/mo legacy BPO + supplier fees
    const legacyAnnual = workers * 12 * 12;
    const planMonthly = workers <= 150 && sites === 1 ? 199 : workers <= 750 && sites <= 5 ? 499 : 1500;
    const saved = Math.max(2400, legacyAnnual - planMonthly * 12);
    const hours = Math.round(workers * 3.8);
    document.getElementById("roi-savings").textContent = "$" + saved.toLocaleString("en-US") + " USD";
    document.getElementById("roi-hours").textContent = hours.toLocaleString("en-US") + " hrs";
  }

  function renderPricing() {
    const annual = STATE.billing === "annual";
    document.getElementById("price-starter").innerHTML = `$${annual ? 166 : 199}<span> / mes</span>`;
    document.getElementById("price-growth").innerHTML = `$${annual ? 416 : 499}<span> / mes</span>`;
    document.getElementById("price-enterprise").innerHTML = `$${annual ? "1,500" : "1,500+"}<span> / mes</span>`;
  }

  async function init() {
    // Load video catalog synced from docs/marketing/video-catalog.json
    try {
      const resp = await fetch(`data/videos.json?v=${Date.now()}`);
      const json = await resp.json();
      STATE.videos = json.videos || [];
    } catch {
      STATE.videos = [];
    }

    document.getElementById("lang-select").addEventListener("change", (e) => {
      STATE.lang = e.target.value;
      applyTranslations();
    });

    document.getElementById("theme-toggle").addEventListener("click", () => {
      STATE.theme = STATE.theme === "dark" ? "light" : "dark";
      document.documentElement.setAttribute("data-theme", STATE.theme);
      document.getElementById("theme-toggle").textContent = STATE.theme === "dark" ? "☀" : "☾";
    });

    document.querySelectorAll(".sim-btn").forEach((b) =>
      b.addEventListener("click", () => { STATE.simKey = b.dataset.sim; renderSimulator(); })
    );
    document.querySelectorAll(".country-tab").forEach((b) =>
      b.addEventListener("click", () => { STATE.country = b.dataset.country; renderCountry(); })
    );
    document.querySelectorAll(".vid-filter").forEach((b) =>
      b.addEventListener("click", () => {
        STATE.videoCat = b.dataset.cat;
        document.querySelectorAll(".vid-filter").forEach((x) => x.classList.toggle("active", x === b));
        renderVideos();
      })
    );
    document.querySelectorAll(".bill-btn").forEach((b) =>
      b.addEventListener("click", () => {
        STATE.billing = b.dataset.bill;
        document.querySelectorAll(".bill-btn").forEach((x) => x.classList.toggle("active", x === b));
        renderPricing();
      })
    );

    ["roi-workers", "roi-sites"].forEach((id) => document.getElementById(id).addEventListener("input", updateRoi));

    // Modals
    document.querySelectorAll("[data-open-demo]").forEach((btn) =>
      btn.addEventListener("click", () => document.getElementById("demo-modal").classList.add("open"))
    );
    document.querySelectorAll("[data-close-modal]").forEach((btn) =>
      btn.addEventListener("click", () => btn.closest(".modal-backdrop").classList.remove("open"))
    );
    document.querySelectorAll(".modal-backdrop").forEach((bg) =>
      bg.addEventListener("click", (e) => { if (e.target === bg) bg.classList.remove("open"); })
    );

    document.getElementById("demo-form").addEventListener("submit", (e) => {
      e.preventDefault();
      const fd = new FormData(e.target);
      const name = fd.get("name");
      const company = fd.get("company");
      const country = fd.get("country");
      const msg = document.getElementById("demo-confirm");
      msg.style.display = "block";
      msg.textContent = `✓ ¡Listo, ${name}! Registramos la solicitud de demo para ${company} (${country}). Te contactamos en menos de 2 horas hábiles.`;
      e.target.reset();
    });

    updateRoi();
    applyTranslations();
  }

  document.addEventListener("DOMContentLoaded", init);
})();
