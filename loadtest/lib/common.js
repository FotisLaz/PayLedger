import http from 'k6/http';
import exec from 'k6/execution';
import { Counter } from 'k6/metrics';

export const BASE_URL = __ENV.BASE_URL || 'http://api:8080';
export const SMOKE = __ENV.SMOKE === '1';
export const VUS = Number(__ENV.VUS || 50);
export const DURATION = __ENV.DURATION || '60s';

const statusCounters = {
  '2xx': new Counter('status_2xx'),
  409: new Counter('status_409'),
  429: new Counter('status_429'),
  '5xx': new Counter('status_5xx'),
  other4xx: new Counter('status_other_4xx'),
};

http.setResponseCallback(http.expectedStatuses({ min: 200, max: 299 }));

// One closed-model scenario: a fixed number of VUs for a fixed time with no think time, or one iteration in smoke mode.
export function scenarioOptions(endpoint, extraThresholds = {}) {
  const thresholds = {
    // Thresholds that always pass, so the summary splits these sub-metrics out.
    [`http_req_duration{endpoint:${endpoint}}`]: ['max>=0'],
    [`http_reqs{endpoint:${endpoint}}`]: ['count>=0'],
    ...extraThresholds,
  };
  if (SMOKE) {
    thresholds.status_5xx = ['count==0'];
    thresholds.checks = ['rate==1'];
  }

  return {
    scenarios: {
      main: SMOKE
        ? { executor: 'shared-iterations', vus: 1, iterations: 1 }
        : { executor: 'constant-vus', vus: VUS, duration: DURATION, gracefulStop: '10s' },
    },
    thresholds,
    summaryTrendStats: ['avg', 'min', 'med', 'p(95)', 'p(99)', 'max'],
    setupTimeout: '120s',
  };
}

export function countStatus(res) {
  const s = res.status;
  if (s >= 200 && s < 300) statusCounters['2xx'].add(1);
  else if (s === 409) statusCounters[409].add(1);
  else if (s === 429) statusCounters[429].add(1);
  else if (s >= 500 || s === 0) statusCounters['5xx'].add(1);
  else statusCounters.other4xx.add(1);
}

// A sample of 0 for each counter, so every counter shows up in the summary even when it stays at 0.
export function zeroStatusCounters() {
  Object.values(statusCounters).forEach((c) => c.add(0));
}

export function bearer(token, extra = {}) {
  return { headers: { Authorization: `Bearer ${token}`, ...extra } };
}

// The token endpoint is rate limited per IP, so each k6 run asks for a token once, in setup().
export function token(userName) {
  const password = __ENV.DEMO_PASSWORD;
  if (!password) exec.test.abort('Pass the demo password with -e DEMO_PASSWORD=...');

  const res = http.post(`${BASE_URL}/api/v1/auth/token`, JSON.stringify({ userName, password }), {
    headers: { 'Content-Type': 'application/json' },
    tags: { endpoint: 'setup', name: 'token' },
  });
  if (res.status !== 200) exec.test.abort(`The token request for ${userName} returned ${res.status}.`);
  return res.json('accessToken');
}

// Alice's load accounts, grouped by the name prefix seed.sql gave them.
export function loadAccounts(aliceToken) {
  const groups = { spread: [], hot: [], sink: [], history: [] };
  let cursor = null;
  do {
    const query = cursor ? `limit=100&cursor=${encodeURIComponent(cursor)}` : 'limit=100';
    const res = http.get(`${BASE_URL}/api/v1/accounts?${query}`, {
      ...bearer(aliceToken),
      tags: { endpoint: 'setup', name: 'accounts' },
    });
    if (res.status !== 200) exec.test.abort(`Listing accounts returned ${res.status}.`);
    const body = res.json();
    for (const a of body.items) {
      const match = /^load-(spread|hot|sink|history)/.exec(a.name);
      if (match) groups[match[1]].push(a.id);
    }
    cursor = body.nextCursor;
  } while (cursor);

  // The API lists accounts in a fixed order and every run restores the same data, so VU n always gets the same accounts.
  return groups;
}

function stat(data, metric, key) {
  const m = data.metrics[metric];
  return m ? m.values[key] : undefined;
}

// The full summary goes to the file named by -e SUMMARY, and one line goes to stdout.
export function writeSummary(endpoint) {
  return (data) => {
    const seconds = SMOKE ? NaN : Number.parseInt(DURATION, 10);
    const count = stat(data, `http_reqs{endpoint:${endpoint}}`, 'count') || 0;
    const d = `http_req_duration{endpoint:${endpoint}}`;
    const line = [
      `${endpoint}: requests=${count}`,
      `rps=${SMOKE ? 'n/a' : (count / seconds).toFixed(1)}`,
      `2xx=${stat(data, 'status_2xx', 'count')}`,
      `409=${stat(data, 'status_409', 'count')}`,
      `429=${stat(data, 'status_429', 'count')}`,
      `5xx=${stat(data, 'status_5xx', 'count')}`,
      `other4xx=${stat(data, 'status_other_4xx', 'count')}`,
      `p50=${stat(data, d, 'med')?.toFixed(1)}ms`,
      `p95=${stat(data, d, 'p(95)')?.toFixed(1)}ms`,
      `p99=${stat(data, d, 'p(99)')?.toFixed(1)}ms`,
    ].join(' ');

    const out = { stdout: `${line}\n` };
    if (__ENV.SUMMARY) out[__ENV.SUMMARY] = JSON.stringify(data, null, 2);
    return out;
  };
}
