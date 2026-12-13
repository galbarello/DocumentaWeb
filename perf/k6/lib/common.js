import { SharedArray } from 'k6/data';

export const BASE_URL = __ENV.BASE_URL || 'http://web:8080';
const FIXTURE_PATH = __ENV.FIXTURE_PATH || '/results/fixture.json';

const fixtures = new SharedArray('perf-fixture', () => [JSON.parse(open(FIXTURE_PATH))]);

export function getFixture() {
  return fixtures[0];
}

export function authHeaders(token) {
  return {
    Authorization: `Bearer ${token}`,
    'Content-Type': 'application/json',
    Accept: 'application/json',
  };
}

export function pick(arr, indexHint) {
  if (typeof indexHint === 'number') {
    return arr[Math.abs(indexHint) % arr.length];
  }
  return arr[Math.floor(Math.random() * arr.length)];
}

export function randomUuid() {
  return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (ch) => {
    const r = (Math.random() * 16) | 0;
    const v = ch === 'x' ? r : (r & 0x3) | 0x8;
    return v.toString(16);
  });
}

export function buildStandardSummary(data, scenarioMeta) {
  const httpReqs = data.metrics.http_reqs?.values || {};
  const httpDur = data.metrics.http_req_duration?.values || {};
  const httpFailed = data.metrics.http_req_failed?.values || {};
  const vusMax = data.metrics.vus_max?.values || {};
  const droppedIters = data.metrics.dropped_iterations?.values || {};

  return {
    scenario: scenarioMeta.name,
    category: scenarioMeta.category,
    timestampUtc: new Date().toISOString(),
    metrics: {
      totalRequests: httpReqs.count || 0,
      rpsAvg: Number((httpReqs.rate || 0).toFixed(2)),
      maxVus: Math.round(vusMax.max || 0),
      errorRatePct: Number(((httpFailed.rate || 0) * 100).toFixed(3)),
      droppedIterations: droppedIters.count || 0,
      latencyMs: {
        avg: Number((httpDur.avg || 0).toFixed(2)),
        p50: Number((httpDur.med || 0).toFixed(2)),
        p90: Number((httpDur['p(90)'] || 0).toFixed(2)),
        p95: Number((httpDur['p(95)'] || 0).toFixed(2)),
        p99: Number((httpDur['p(99)'] || 0).toFixed(2)),
        max: Number((httpDur.max || 0).toFixed(2)),
      },
    },
    rawMetrics: data.metrics,
  };
}
