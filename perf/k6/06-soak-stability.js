import http from 'k6/http';
import { check, sleep } from 'k6';
import { BASE_URL, authHeaders, buildStandardSummary, getFixture, pick, randomUuid } from './lib/common.js';

const SOAK_VUS = Number(__ENV.SOAK_VUS || 25);
const SOAK_DURATION = __ENV.SOAK_DURATION || '120s';

export const options = {
  scenarios: {
    soak_stability: {
      executor: 'constant-vus',
      vus: SOAK_VUS,
      duration: SOAK_DURATION,
      gracefulStop: '5s',
    },
  },
  thresholds: {
    http_req_failed: ['rate<0.02'],
  },
};

export default function () {
  const f = getFixture();
  const headers = authHeaders(f.tokens.admin);
  const tenant = f.tenantId;
  const r = Math.random();

  if (r < 0.50) {
    const workerId = pick(f.workerIds);
    const res = http.get(
      `${BASE_URL}/api/v1/tenants/${tenant}/workers/${workerId}/clearance?siteId=${pick(f.sites)}`,
      { headers, tags: { endpoint: 'clearance' } },
    );
    check(res, { 'soak clearance 200': (x) => x.status === 200 });
  } else if (r < 0.75) {
    const qr = pick(f.qrTokens);
    const res = http.post(
      `${BASE_URL}/api/v1/tenants/${tenant}/gate/scan`,
      JSON.stringify({
        siteId: pick(f.sites),
        gateId: pick(f.gates),
        direction: Math.random() < 0.7 ? 0 : 1, // 0=Entry, 1=Exit
        token: qr.token,
        scanId: randomUuid(),
      }),
      { headers, tags: { endpoint: 'gate_scan' } },
    );
    check(res, { 'soak scan 200': (x) => x.status === 200 });
  } else if (r < 0.90) {
    const res = http.get(`${BASE_URL}/api/v1/tenants/${tenant}/gate/muster?siteId=${pick(f.sites)}`, {
      headers,
      tags: { endpoint: 'muster' },
    });
    check(res, { 'soak muster 200': (x) => x.status === 200 });
  } else {
    const res = http.get(`${BASE_URL}/api/v1/tenants/${tenant}/gate/logs?limit=50`, {
      headers,
      tags: { endpoint: 'gate_logs' },
    });
    check(res, { 'soak logs 200': (x) => x.status === 200 });
  }

  sleep(0.1);
}

export function handleSummary(data) {
  const out = buildStandardSummary(data, {
    name: '06-soak-stability',
    category: 'P1-soak-efficiency',
  });
  out.soak = {
    vus: SOAK_VUS,
    duration: SOAK_DURATION,
  };
  return {
    '/results/06-soak-stability.json': JSON.stringify(out, null, 2),
  };
}
