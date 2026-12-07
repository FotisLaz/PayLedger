// POST /api/v1/transfers under load. -e SCENARIO picks the shape:
//   spread: VU n moves 1.00 back and forth between its own two accounts, so no two VUs touch the same row.
//   hot:    every VU moves 1.00 from the same account into its own sink account, so they all update one row.
// Each request has a new Idempotency-Key, and a 409 isn't retried: the 409 count is what this measures.
import http from 'k6/http';
import { check } from 'k6';
import exec from 'k6/execution';

import { BASE_URL, bearer, countStatus, loadAccounts, scenarioOptions, token, writeSummary, zeroStatusCounters } from './lib/common.js';

const SCENARIO = __ENV.SCENARIO;
if (SCENARIO !== 'spread' && SCENARIO !== 'hot') {
  throw new Error('Pass -e SCENARIO=spread or -e SCENARIO=hot.');
}

export const options = scenarioOptions('transfer');

export function setup() {
  zeroStatusCounters();
  const alice = token('alice');
  const accounts = loadAccounts(alice);
  if (accounts.spread.length < 2 || accounts.hot.length !== 1 || accounts.sink.length === 0) {
    exec.test.abort('The load accounts are missing. Run loadtest/sql/seed.sql first.');
  }
  return { alice, accounts };
}

export default function (data) {
  const vu = exec.vu.idInTest - 1;
  let source;
  let destination;

  if (SCENARIO === 'spread') {
    const pair = vu % Math.floor(data.accounts.spread.length / 2);
    const a = data.accounts.spread[2 * pair];
    const b = data.accounts.spread[2 * pair + 1];
    [source, destination] = exec.vu.iterationInScenario % 2 === 0 ? [a, b] : [b, a];
  } else {
    source = data.accounts.hot[0];
    destination = data.accounts.sink[vu % data.accounts.sink.length];
  }

  const res = http.post(
    `${BASE_URL}/api/v1/transfers`,
    JSON.stringify({ sourceAccountId: source, destinationAccountId: destination, amount: 100, currency: 'EUR' }),
    {
      ...bearer(data.alice, { 'Content-Type': 'application/json', 'Idempotency-Key': crypto.randomUUID() }),
      tags: { endpoint: 'transfer', name: 'transfer' },
    },
  );
  countStatus(res);

  if (SCENARIO === 'spread') {
    check(res, { 'transfer is 201': (r) => r.status === 201 });
  } else {
    check(res, { 'transfer is 201 or 409': (r) => r.status === 201 || r.status === 409 });
  }
}

export const handleSummary = writeSummary('transfer');
