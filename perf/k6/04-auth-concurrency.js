import http from 'k6/http';
import { check, sleep } from 'k6';
import { Trend } from 'k6/metrics';
import { BASE_URL, authHeaders, buildStandardSummary, getFixture } from './lib/common.js';

const loginDur = new Trend('auth_login_ms', true);
const refreshDur = new Trend('auth_refresh_ms', true);
const meDur = new Trend('auth_me_ms', true);

export const options = {
  scenarios: {
    auth_token_verify: {
      executor: 'ramping-vus',
      exec: 'verifyJwt',
      startVUs: 10,
      stages: [
        { duration: '15s', target: 40 },
        { duration: '15s', target: 80 },
        { duration: '10s', target: 0 },
      ],
    },
    auth_login_and_refresh: {
      executor: 'ramping-vus',
      exec: 'loginAndRefresh',
      startVUs: 2,
      stages: [
        { duration: '15s', target: 8 },
        { duration: '15s', target: 16 },
        { duration: '10s', target: 0 },
      ],
    },
  },
  thresholds: {
    http_req_failed: ['rate<0.05'],
  },
};

export function verifyJwt() {
  const f = getFixture();
  const res = http.get(`${BASE_URL}/api/v1/auth/me`, {
    headers: authHeaders(f.tokens.admin),
    tags: { endpoint: 'auth_me' },
  });
  meDur.add(res.timings.duration);
  check(res, { 'auth/me 200': (x) => x.status === 200 });
}

export function loginAndRefresh() {
  const loginRes = http.post(
    `${BASE_URL}/api/v1/auth/token`,
    JSON.stringify({ username: 'alice', password: 'documenta' }),
    {
      headers: { 'Content-Type': 'application/json' },
      tags: { endpoint: 'auth_token' },
    },
  );
  loginDur.add(loginRes.timings.duration);
  const ok = check(loginRes, { 'auth/token 200': (x) => x.status === 200 });

  if (ok) {
    const body = loginRes.json();
    const refreshRes = http.post(
      `${BASE_URL}/api/v1/auth/refresh`,
      JSON.stringify({ refreshToken: body.refreshToken }),
      {
        headers: { 'Content-Type': 'application/json' },
        tags: { endpoint: 'auth_refresh' },
      },
    );
    refreshDur.add(refreshRes.timings.duration);
    check(refreshRes, { 'auth/refresh 200': (x) => x.status === 200 });
  }

  sleep(0.1);
}

export function handleSummary(data) {
  const out = buildStandardSummary(data, {
    name: '04-auth-concurrency',
    category: 'P0-auth-concurrency',
  });
  out.auth = {
    loginP50Ms: Number((data.metrics.auth_login_ms?.values?.med || 0).toFixed(2)),
    loginP95Ms: Number((data.metrics.auth_login_ms?.values?.['p(95)'] || 0).toFixed(2)),
    refreshP50Ms: Number((data.metrics.auth_refresh_ms?.values?.med || 0).toFixed(2)),
    refreshP95Ms: Number((data.metrics.auth_refresh_ms?.values?.['p(95)'] || 0).toFixed(2)),
    verifyMeP50Ms: Number((data.metrics.auth_me_ms?.values?.med || 0).toFixed(2)),
    verifyMeP95Ms: Number((data.metrics.auth_me_ms?.values?.['p(95)'] || 0).toFixed(2)),
  };
  return {
    '/results/04-auth-concurrency.json': JSON.stringify(out, null, 2),
  };
}
