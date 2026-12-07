// GET /api/v1/accounts/{id}/history under load. Each iteration reads the first page of one history account and
// follows nextCursor for up to 4 more pages. A fixed mix of filters, by iteration number:
//   7 in 10 unfiltered, 2 in 10 from = 30 days ago, 1 in 10 type=Deposit (about 5% of a history account's entries).
import http from 'k6/http';
import { check } from 'k6';
import exec from 'k6/execution';

import { BASE_URL, bearer, countStatus, loadAccounts, scenarioOptions, token, writeSummary, zeroStatusCounters } from './lib/common.js';

const PAGE_SIZE = 50;
const MAX_PAGES = 5;

export const options = scenarioOptions('history', {
  'http_req_duration{endpoint:history,variant:unfiltered}': ['max>=0'],
  'http_req_duration{endpoint:history,variant:from}': ['max>=0'],
  'http_req_duration{endpoint:history,variant:type}': ['max>=0'],
  'http_req_duration{endpoint:history,page:first}': ['max>=0'],
  'http_req_duration{endpoint:history,page:next}': ['max>=0'],
});

export function setup() {
  zeroStatusCounters();
  const alice = token('alice');
  const accounts = loadAccounts(alice);
  if (accounts.history.length === 0) {
    exec.test.abort('The history accounts are missing. Run loadtest/sql/seed.sql first.');
  }
  const from = new Date(Date.now() - 30 * 24 * 3600 * 1000).toISOString();
  return { alice, history: accounts.history, from };
}

function variantFor(iteration) {
  const slot = iteration % 10;
  if (slot < 7) return 'unfiltered';
  if (slot < 9) return 'from';
  return 'type';
}

export default function (data) {
  const iteration = exec.scenario.iterationInTest;
  const variant = variantFor(iteration);
  const account = data.history[iteration % data.history.length];
  const filter = { unfiltered: '', from: `&from=${encodeURIComponent(data.from)}`, type: '&type=Deposit' }[variant];
  const base = `${BASE_URL}/api/v1/accounts/${account}/history?limit=${PAGE_SIZE}${filter}`;

  let cursor = null;
  for (let page = 0; page < MAX_PAGES; page++) {
    const url = cursor ? `${base}&cursor=${encodeURIComponent(cursor)}` : base;
    const res = http.get(url, {
      ...bearer(data.alice),
      tags: { endpoint: 'history', name: 'history', variant, page: page === 0 ? 'first' : 'next' },
    });
    countStatus(res);
    if (!check(res, { 'history is 200': (r) => r.status === 200 })) return;

    cursor = res.json('nextCursor');
    if (!cursor) return;
  }
}

export const handleSummary = writeSummary('history');
