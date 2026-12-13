import http from 'k6/http';
import { check } from 'k6';
import { Trend } from 'k6/metrics';
import { BASE_URL, authHeaders, buildStandardSummary, getFixture, pick } from './lib/common.js';

const clearanceDur = new Trend('ep_clearance_ms', true);
const summaryDur = new Trend('ep_summary_ms', true);
const musterDur = new Trend('ep_muster_ms', true);
const revocationsDur = new Trend('ep_revocations_ms', true);
const gateLogsDur = new Trend('ep_gate_logs_ms', true);

export const options = {
  scenarios: {
    read_stress: {
      executor: 'ramping-vus',
      startVUs: 5,
      stages: [
        { duration: '15s', target: 20 },
        { duration: '15s', target: 50 },
        { duration: '15s', target: 100 },
        { duration: '15s', target: 150 },
        { duration: '10s', target: 0 },
      ],
      gracefulRampDown: '5s',
    },
  },
  thresholds: {
    http_req_failed: ['rate<0.05'],
  },
};

export default function () {
  const f = getFixture();
  const headers = authHeaders(f.tokens.admin);
  const tenant = f.tenantId;
  const r = Math.random();

  if (r < 0.45) {
    const workerId = pick(f.workerIds);
    const siteId = pick(f.sites);
    const res = http.get(
      `${BASE_URL}/api/v1/tenants/${tenant}/workers/${workerId}/clearance?siteId=${siteId}`,
      { headers, tags: { endpoint: 'clearance' } },
    );
    clearanceDur.add(res.timings.duration);
    check(res, { 'clearance 200': (x) => x.status === 200 });
  } else if (r < 0.65) {
    const res = http.get(`${BASE_URL}/api/v1/tenants/${tenant}/summary`, {
      headers,
      tags: { endpoint: 'summary' },
    });
    summaryDur.add(res.timings.duration);
    check(res, { 'summary 200': (x) => x.status === 200 });
  } else if (r < 0.80) {
    const siteId = pick(f.sites);
    const res = http.get(`${BASE_URL}/api/v1/tenants/${tenant}/gate/muster?siteId=${siteId}`, {
      headers,
      tags: { endpoint: 'muster' },
    });
    musterDur.add(res.timings.duration);
    check(res, { 'muster 200': (x) => x.status === 200 });
  } else if (r < 0.90) {
    const res = http.get(`${BASE_URL}/api/v1/tenants/${tenant}/gate/revocations`, {
      headers,
      tags: { endpoint: 'revocations' },
    });
    revocationsDur.add(res.timings.duration);
    check(res, { 'revocations 200': (x) => x.status === 200 });
  } else {
    const res = http.get(`${BASE_URL}/api/v1/tenants/${tenant}/gate/logs?limit=50`, {
      headers,
      tags: { endpoint: 'gate_logs' },
    });
    gateLogsDur.add(res.timings.duration);
    check(res, { 'gate_logs 200': (x) => x.status === 200 });
  }
}

export function handleSummary(data) {
  const out = buildStandardSummary(data, {
    name: '01-read-clearance-stress',
    category: 'P0-read-throughput',
  });
  out.endpointsMs = {
    clearance_p95: Number((data.metrics.ep_clearance_ms?.values?.['p(95)'] || 0).toFixed(2)),
    summary_p95: Number((data.metrics.ep_summary_ms?.values?.['p(95)'] || 0).toFixed(2)),
    muster_p95: Number((data.metrics.ep_muster_ms?.values?.['p(95)'] || 0).toFixed(2)),
    revocations_p95: Number((data.metrics.ep_revocations_ms?.values?.['p(95)'] || 0).toFixed(2)),
    gate_logs_p95: Number((data.metrics.ep_gate_logs_ms?.values?.['p(95)'] || 0).toFixed(2)),
  };
  return {
    '/results/01-read-clearance-stress.json': JSON.stringify(out, null, 2),
  };
}
