import http from 'k6/http';
import { check, sleep } from 'k6';
import { Trend } from 'k6/metrics';
import { BASE_URL, authHeaders, buildStandardSummary, getFixture, pick, randomUuid } from './lib/common.js';

const STEPS = [10, 15, 20, 30, 50, 80, 120, 160];
const STEP_DURATION_SEC = Number(__ENV.STEP_DURATION_SEC || 10);
const SLO_P95_MS = 250;
const SLO_MAX_ERR_PCT = 1.0;

const stepLatencyTrends = {};
const scenarios = {};
const thresholds = {};

STEPS.forEach((vus, idx) => {
  const key = `step_${vus}`;
  stepLatencyTrends[vus] = new Trend(`step_dur_${vus}`, true);
  scenarios[key] = {
    executor: 'constant-vus',
    vus,
    duration: `${STEP_DURATION_SEC}s`,
    startTime: `${idx * (STEP_DURATION_SEC + 2)}s`,
    gracefulStop: '2s',
    tags: { step_vus: String(vus) },
  };
  thresholds[`http_req_duration{step_vus:${vus}}`] = ['p(95)<60000'];
  thresholds[`http_reqs{step_vus:${vus}}`] = ['count>=0'];
  thresholds[`http_req_failed{step_vus:${vus}}`] = ['rate<=1'];
});

export const options = {
  scenarios,
  thresholds,
};

export default function () {
  const f = getFixture();
  const headers = authHeaders(f.tokens.admin);
  const tenant = f.tenantId;
  const r = Math.random();
  let res;

  if (r < 0.45) {
    // 45% Clearance evaluation read
    const workerId = pick(f.workerIds);
    const siteId = pick(f.sites);
    res = http.get(
      `${BASE_URL}/api/v1/tenants/${tenant}/workers/${workerId}/clearance?siteId=${siteId}`,
      { headers, tags: { endpoint: 'clearance' } },
    );
    check(res, { 'mixed clearance 200': (x) => x.status === 200 });
  } else if (r < 0.70) {
    // 25% Online signed-QR gate scan write
    const qr = pick(f.qrTokens);
    const siteId = pick(f.sites);
    const gateId = pick(f.gates);
    res = http.post(
      `${BASE_URL}/api/v1/tenants/${tenant}/gate/scan`,
      JSON.stringify({
        siteId,
        gateId,
        direction: Math.random() < 0.7 ? 0 : 1, // 0=Entry, 1=Exit
        token: qr.token,
        scanId: randomUuid(),
      }),
      { headers, tags: { endpoint: 'gate_scan' } },
    );
    check(res, { 'mixed scan 200': (x) => x.status === 200 });
  } else if (r < 0.80) {
    // 10% Summary & Muster dashboard reads
    if (Math.random() < 0.5) {
      res = http.get(`${BASE_URL}/api/v1/tenants/${tenant}/summary`, {
        headers,
        tags: { endpoint: 'summary' },
      });
    } else {
      res = http.get(`${BASE_URL}/api/v1/tenants/${tenant}/gate/muster?siteId=${pick(f.sites)}`, {
        headers,
        tags: { endpoint: 'muster' },
      });
    }
    check(res, { 'mixed dashboard 200': (x) => x.status === 200 });
  } else if (r < 0.85) {
    // 5% Gate logs audit dashboard
    res = http.get(`${BASE_URL}/api/v1/tenants/${tenant}/gate/logs?limit=50`, {
      headers,
      tags: { endpoint: 'gate_logs' },
    });
    check(res, { 'mixed logs 200': (x) => x.status === 200 });
  } else if (r < 0.95) {
    // 10% Offline scanner revocation & JWKS sync
    if (Math.random() < 0.5) {
      res = http.get(`${BASE_URL}/api/v1/tenants/${tenant}/gate/revocations`, {
        headers,
        tags: { endpoint: 'revocations' },
      });
    } else {
      res = http.get(`${BASE_URL}/.well-known/gate-jwks/${tenant}`, {
        tags: { endpoint: 'jwks' },
      });
    }
    check(res, { 'mixed sync 200': (x) => x.status === 200 });
  } else {
    // 5% Worker/Equipment directory lookup
    res = http.get(`${BASE_URL}/api/v1/tenants/${tenant}/workers?contractorOrgId=${pick(f.orgIds)}`, {
      headers,
      tags: { endpoint: 'workers_list' },
    });
    check(res, { 'mixed workers 200': (x) => x.status === 200 });
  }

  // Realistic small pacing think-time (50ms) to emulate active operator sessions
  sleep(0.05);
}

export function handleSummary(data) {
  const out = buildStandardSummary(data, {
    name: '03-mixed-capacity-breakpoint',
    category: 'P0-mixed-capacity',
  });

  const ladder = [];
  let maxSustainableVus = 0;
  let maxSustainableRps = 0;
  let peakRps = 0;

  for (const vus of STEPS) {
    const durMetric = data.metrics[`http_req_duration{step_vus:${vus}}`]?.values || {};
    const reqMetric = data.metrics[`http_reqs{step_vus:${vus}}`]?.values || {};
    const failMetric = data.metrics[`http_req_failed{step_vus:${vus}}`]?.values || {};

    const count = reqMetric.count || 0;
    const rps = Number((count / STEP_DURATION_SEC).toFixed(2));
    const p50 = Number((durMetric.med || 0).toFixed(2));
    const p95 = Number((durMetric['p(95)'] || 0).toFixed(2));
    const p99 = Number((durMetric['p(99)'] || 0).toFixed(2));
    const errPct = Number(((failMetric.rate || 0) * 100).toFixed(3));
    const withinSlo = count > 0 && p95 <= SLO_P95_MS && errPct <= SLO_MAX_ERR_PCT;

    if (rps > peakRps) {
      peakRps = rps;
    }
    if (withinSlo) {
      maxSustainableVus = vus;
      if (rps > maxSustainableRps) {
        maxSustainableRps = rps;
      }
    }

    ladder.push({
      vus,
      requests: count,
      rps,
      p50Ms: p50,
      p95Ms: p95,
      p99Ms: p99,
      errorRatePct: errPct,
      withinSlo,
    });
  }

  out.capacity = {
    sloP95Ms: SLO_P95_MS,
    sloMaxErrorRatePct: SLO_MAX_ERR_PCT,
    maxSustainableVus,
    maxSustainableRps,
    peakObservedRps: peakRps,
    ladder,
  };

  return {
    '/results/03-mixed-capacity-breakpoint.json': JSON.stringify(out, null, 2),
  };
}
