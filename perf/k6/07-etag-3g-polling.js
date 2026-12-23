// k6 Phase 2 Conditional ETag (304 Not Modified) 3G Gate Polling Benchmark (ADR-0033)
import http from 'k6/http';
import { check } from 'k6';
import { Rate } from 'k6/metrics';

export const options = {
  vus: __ENV.K6_VUS ? parseInt(__ENV.K6_VUS, 10) : 25,
  duration: __ENV.K6_DURATION || '30s',
  thresholds: {
    http_req_failed: ['rate<0.01'],
    etag_304_hit_rate: ['rate>0.90'],
    http_req_duration: ['p(95)<25'],
  },
};

const hitRate = new Rate('etag_304_hit_rate');
const BASE = __ENV.BASE_URL || 'http://web:8080';
const TENANT = __ENV.TENANT_ID || 'acme-plant';

export function setup() {
  const login = http.post(
    `${BASE}/api/v1/auth/token`,
    JSON.stringify({ username: 'admin', password: 'documenta' }),
    { headers: { 'Content-Type': 'application/json' } }
  );
  const token = login.json('accessToken');
  const warm = http.get(`${BASE}/api/v1/tenants/${TENANT}/summary`, {
    headers: { Authorization: `Bearer ${token}` },
  });
  return { token, etag: warm.headers.ETag || warm.headers.Etag || '' };
}

export default function (data) {
  const res = http.get(`${BASE}/api/v1/tenants/${TENANT}/summary`, {
    headers: {
      Authorization: `Bearer ${data.token}`,
      'If-None-Match': data.etag,
    },
  });
  hitRate.add(res.status === 304);
  check(res, {
    'status is 304 Not Modified': (r) => r.status === 304,
    'zero-byte body on 304': (r) => (r.body ? r.body.length === 0 : true),
  });
}
