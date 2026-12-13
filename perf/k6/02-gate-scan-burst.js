import http from 'k6/http';
import { check } from 'k6';
import { Counter, Rate, Trend } from 'k6/metrics';
import { BASE_URL, authHeaders, buildStandardSummary, getFixture, pick, randomUuid } from './lib/common.js';

const scanDuration = new Trend('gate_scan_ms', true);
const conflict409 = new Counter('gate_scan_409_conflicts');
const grantedRate = new Rate('gate_scan_granted_rate');

export const options = {
  scenarios: {
    shift_change_burst: {
      executor: 'ramping-vus',
      startVUs: 5,
      stages: [
        { duration: '15s', target: 20 },
        { duration: '15s', target: 50 },
        { duration: '15s', target: 90 },
        { duration: '15s', target: 130 },
        { duration: '10s', target: 0 },
      ],
      gracefulRampDown: '5s',
    },
  },
  thresholds: {
    http_req_failed: ['rate<0.15'],
  },
};

export default function () {
  const f = getFixture();
  const headers = authHeaders(f.tokens.admin);
  const qr = pick(f.qrTokens);
  const siteId = pick(f.sites);
  const gateId = pick(f.gates);
  const direction = Math.random() < 0.7 ? 0 : 1; // 0=Entry, 1=Exit

  const payload = JSON.stringify({
    siteId,
    gateId,
    direction,
    token: qr.token,
    scanId: randomUuid(),
  });

  const res = http.post(`${BASE_URL}/api/v1/tenants/${f.tenantId}/gate/scan`, payload, {
    headers,
    tags: { endpoint: 'gate_scan', site: siteId },
  });

  scanDuration.add(res.timings.duration);
  if (res.status === 409) {
    conflict409.add(1);
  }
  const ok = check(res, {
    'gate scan 200': (x) => x.status === 200,
  });
  if (ok) {
    try {
      const body = res.json();
      grantedRate.add(body.outcome === 'GRANTED');
    } catch (_) {
      grantedRate.add(false);
    }
  }
}

export function handleSummary(data) {
  const out = buildStandardSummary(data, {
    name: '02-gate-scan-burst',
    category: 'P0-write-throughput',
  });
  out.gateScan = {
    scansPerSecAvg: out.metrics.rpsAvg,
    p50Ms: Number((data.metrics.gate_scan_ms?.values?.med || 0).toFixed(2)),
    p95Ms: Number((data.metrics.gate_scan_ms?.values?.['p(95)'] || 0).toFixed(2)),
    p99Ms: Number((data.metrics.gate_scan_ms?.values?.['p(99)'] || 0).toFixed(2)),
    conflicts409: data.metrics.gate_scan_409_conflicts?.values?.count || 0,
    grantedRatePct: Number(((data.metrics.gate_scan_granted_rate?.values?.rate || 0) * 100).toFixed(2)),
  };
  return {
    '/results/02-gate-scan-burst.json': JSON.stringify(out, null, 2),
  };
}
