// CloudMart load test (k6).
//
// The gateway applies a 300 requests/minute sliding window per client IP.
// Keep BROWSE_RPS + ORDER_RPS below 5 when running from one IP, otherwise
// the test intentionally measures the 429 path instead of service latency.
//
//   k6 run loadtest/k6.js
//   BASE_URL=http://localhost:8080 BROWSE_RPS=2 ORDER_RPS=1 DURATION=3m k6 run loadtest/k6.js
//
// The script creates one dedicated high-stock product with the admin account
// so repeated runs do not exhaust seeded catalog stock.

import http from 'k6/http';
import { check, fail } from 'k6';
import exec from 'k6/execution';

const BASE_URL = (__ENV.BASE_URL || 'http://localhost:8080').replace(/\/+$/, '');
const ADMIN_EMAIL = __ENV.ADMIN_EMAIL || 'admin@cloudmart.local';
const ADMIN_PASSWORD = __ENV.ADMIN_PASSWORD || 'Admin123!';
const CUSTOMER_EMAIL = __ENV.CUSTOMER_EMAIL || 'customer@cloudmart.local';
const CUSTOMER_PASSWORD = __ENV.CUSTOMER_PASSWORD || 'Customer123!';
const DURATION = __ENV.DURATION || '2m';
// `MODE=naive` runs the same browse workload against the regex query so the
// query-lab drill can compare both plans under identical traffic.
const MODE = __ENV.MODE === 'naive' ? 'naive' : 'optimized';
// Inside the compose `load-test` container the script lives in /scripts and the
// results directory must point at the writable mount. When k6 runs from the
// repository root the relative path below applies.
const SUMMARY_PATH = __ENV.SUMMARY_PATH || 'loadtest/results/summary.json';

export const options = {
  scenarios: {
    browse: {
      executor: 'constant-arrival-rate',
      exec: 'browse',
      rate: Number(__ENV.BROWSE_RPS || 1),
      timeUnit: '1s',
      duration: DURATION,
      preAllocatedVUs: 10,
      maxVUs: 30,
      gracefulStop: '10s',
      tags: { workload: 'browse' },
    },
    orders: {
      executor: 'constant-arrival-rate',
      exec: 'order',
      rate: Number(__ENV.ORDER_RPS || 1),
      timeUnit: '1s',
      duration: DURATION,
      startTime: '10s',
      preAllocatedVUs: 10,
      maxVUs: 30,
      gracefulStop: '20s',
      tags: { workload: 'orders' },
    },
  },
  thresholds: {
    checks: ['rate>0.98'],
    http_req_failed: ['rate<0.02'],
    'http_req_duration{scenario:browse}': ['p(95)<1000'],
    'http_req_duration{scenario:orders}': ['p(95)<2500'],
    'http_reqs': ['rate>0'],
  },
  // p(99) is not part of the default summary stats; request it explicitly so
  // the summary below is not silently reporting zero.
  summaryTrendStats: ['avg', 'min', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
};

export function setup() {
  const adminToken = login(ADMIN_EMAIL, ADMIN_PASSWORD);
  const customerToken = login(CUSTOMER_EMAIL, CUSTOMER_PASSWORD);
  const product = createProduct(adminToken);

  // Warm the catalog read path (JIT, Mongo connection pool, indexes) outside
  // the measured scenarios so the first iterations do not distort p95.
  for (let i = 0; i < 2; i += 1) {
    http.get(`${BASE_URL}/api/products?page=1&pageSize=20&mode=optimized`, {
      tags: { endpoint: 'warmup_catalog' },
    });
  }

  return {
    customerToken,
    productId: product.id,
    productName: product.name,
  };
}

export function browse() {
  // Keep the SLO baseline to the first five result pages. Deep pagination over
  // a $text search (skip 500+) makes Mongo sort every matching document and
  // can take 8-12s on the 2 vCPU lab host; a constant-arrival executor then
  // piles up slow queries and starves the order/payment path. The query-lab
  // drill (docs/labs.md) covers deep pagination deliberately.
  const page = 1 + Math.floor(Math.random() * 5);
  const search = Math.random() < 0.5 ? pick(['wireless', 'gaming', 'camera', 'pro', 'usb-c']) : '';
  const url = `${BASE_URL}/api/products?page=${page}&pageSize=20&mode=${MODE}` +
    (search ? `&search=${encodeURIComponent(search)}` : '');

  const response = http.get(url, { tags: { endpoint: 'catalog_search' } });
  check(response, {
    'catalog search status is 200': (r) => r.status === 200,
    'catalog search has items array': (r) => {
      try {
        return Array.isArray(r.json('items'));
      } catch {
        return false;
      }
    },
  });
}

export function order(data) {
  const key = `k6-${exec.vu.idInTest}-${exec.scenario.iterationInTest}-${Date.now()}`;
  const payload = JSON.stringify({
    productId: data.productId,
    quantity: 1,
  });

  const response = http.post(`${BASE_URL}/api/orders`, payload, {
    headers: {
      Authorization: `Bearer ${data.customerToken}`,
      'Content-Type': 'application/json',
      'Idempotency-Key': key,
    },
    tags: { endpoint: 'order_create' },
  });

  check(response, {
    'order create status is 200 or 201': (r) => r.status === 200 || r.status === 201,
    'order create returns an id': (r) => {
      try {
        return Boolean(r.json('id'));
      } catch {
        return false;
      }
    },
  });
}

export function handleSummary(data) {
  return {
    stdout: summarize(data),
    [SUMMARY_PATH]: JSON.stringify(data, null, 2),
  };
}

function login(email, password) {
  const response = http.post(
    `${BASE_URL}/api/auth/login`,
    JSON.stringify({ email, password }),
    { headers: { 'Content-Type': 'application/json' }, tags: { endpoint: 'login' } }
  );

  if (response.status !== 200) {
    fail(`Login failed for ${email}: HTTP ${response.status} ${response.body}`);
  }

  return response.json('accessToken');
}

function createProduct(token) {
  const suffix = `${Date.now()}-${Math.floor(Math.random() * 100000)}`;
  const response = http.post(
    `${BASE_URL}/api/products`,
    JSON.stringify({
      sku: `K6-${suffix}`,
      name: `k6 Load Test Speaker ${suffix}`,
      description: 'Dedicated high-stock product created by the CloudMart k6 load test.',
      category: 'Audio',
      brand: 'Nimbus',
      price: 99.9,
      stock: 1000000,
      tags: ['load-test', 'audio'],
    }),
    {
      headers: {
        Authorization: `Bearer ${token}`,
        'Content-Type': 'application/json',
      },
      tags: { endpoint: 'product_create' },
    }
  );

  if (response.status !== 201) {
    fail(`Could not create the load-test product: HTTP ${response.status} ${response.body}`);
  }

  return response.json();
}

function summarize(data) {
  const checks = data.metrics.checks ? data.metrics.checks.values : {};
  const duration = data.metrics.http_req_duration ? data.metrics.http_req_duration.values : {};
  const failed = data.metrics.http_req_failed ? data.metrics.http_req_failed.values : {};

  return [
    '',
    'CloudMart load test summary',
    '--------------------------',
    `checks passed:      ${(checks.rate * 100 || 0).toFixed(2)}%`,
    `HTTP failed:        ${(failed.rate * 100 || 0).toFixed(2)}%`,
    `HTTP p95:           ${(duration['p(95)'] || 0).toFixed(0)} ms`,
    `HTTP p99:           ${(duration['p(99)'] || 0).toFixed(0)} ms`,
    '',
  ].join('\n');
}

function pick(values) {
  return values[Math.floor(Math.random() * values.length)];
}
