import http from 'k6/http';
import { check } from 'k6';
import { Trend } from 'k6/metrics';
import { BASE_URL, buildStandardSummary } from './lib/common.js';

const ssrDur = new Trend('blazor_ssr_ms', true);
const staticDur = new Trend('static_asset_ms', true);

export const options = {
  scenarios: {
    blazor_and_pwa_assets: {
      executor: 'ramping-vus',
      startVUs: 10,
      stages: [
        { duration: '15s', target: 40 },
        { duration: '15s', target: 80 },
        { duration: '15s', target: 120 },
        { duration: '10s', target: 0 },
      ],
    },
  },
  thresholds: {
    http_req_failed: ['rate<0.05'],
  },
};

const SSR_PATHS = ['/login', '/'];
const STATIC_PATHS = [
  '/app.css',
  '/service-worker.js',
  '/js/gp-indexeddb.js',
  '/js/gp-crypto.js',
  '/js/gp-offline-ui.js',
  '/js/qr-scanner.js',
];

export default function () {
  if (Math.random() < 0.4) {
    const path = SSR_PATHS[Math.floor(Math.random() * SSR_PATHS.length)];
    const res = http.get(`${BASE_URL}${path}`, { tags: { endpoint: 'blazor_ssr' } });
    ssrDur.add(res.timings.duration);
    check(res, { 'ssr 200': (x) => x.status === 200 });
  } else {
    const path = STATIC_PATHS[Math.floor(Math.random() * STATIC_PATHS.length)];
    const res = http.get(`${BASE_URL}${path}`, { tags: { endpoint: 'static_asset' } });
    staticDur.add(res.timings.duration);
    check(res, { 'static 200': (x) => x.status === 200 });
  }
}

export function handleSummary(data) {
  const out = buildStandardSummary(data, {
    name: '05-blazor-ssr-and-static',
    category: 'P0-ui-and-assets',
  });
  out.ui = {
    ssrP50Ms: Number((data.metrics.blazor_ssr_ms?.values?.med || 0).toFixed(2)),
    ssrP95Ms: Number((data.metrics.blazor_ssr_ms?.values?.['p(95)'] || 0).toFixed(2)),
    staticP50Ms: Number((data.metrics.static_asset_ms?.values?.med || 0).toFixed(2)),
    staticP95Ms: Number((data.metrics.static_asset_ms?.values?.['p(95)'] || 0).toFixed(2)),
  };
  return {
    '/results/05-blazor-ssr-and-static.json': JSON.stringify(out, null, 2),
  };
}
