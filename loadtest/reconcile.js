// Runs reconciliation once as admin, after a load run, and fails unless the ledger is balanced.
import http from 'k6/http';
import { check } from 'k6';
import { Gauge } from 'k6/metrics';

import { BASE_URL, bearer, token } from './lib/common.js';

const balanced = new Gauge('reconciliation_balanced');
const accountMismatches = new Gauge('reconciliation_account_mismatches');
const unbalancedTransactions = new Gauge('reconciliation_unbalanced_transactions');
const accountsChecked = new Gauge('reconciliation_accounts_checked');
const transactionsChecked = new Gauge('reconciliation_transactions_checked');

export const options = {
  scenarios: { main: { executor: 'shared-iterations', vus: 1, iterations: 1, maxDuration: '5m' } },
  thresholds: { reconciliation_balanced: ['value==1'], checks: ['rate==1'] },
};

export function setup() {
  return { admin: token('admin') };
}

export default function (data) {
  const res = http.get(`${BASE_URL}/api/v1/reconciliation`, { ...bearer(data.admin), timeout: '300s', tags: { name: 'reconciliation' } });
  if (!check(res, { 'reconciliation is 200': (r) => r.status === 200 })) {
    balanced.add(0);
    return;
  }

  const report = res.json();
  balanced.add(report.isBalanced ? 1 : 0);
  accountMismatches.add(report.accountMismatchCount);
  unbalancedTransactions.add(report.unbalancedTransactionCount);
  accountsChecked.add(report.accountsChecked);
  transactionsChecked.add(report.transactionsChecked);
}

export function handleSummary(data) {
  const v = (name) => data.metrics[name]?.values.value;
  const line = `reconciliation: balanced=${v('reconciliation_balanced') === 1} accounts=${v('reconciliation_accounts_checked')} `
    + `transactions=${v('reconciliation_transactions_checked')} account_mismatches=${v('reconciliation_account_mismatches')} `
    + `unbalanced_transactions=${v('reconciliation_unbalanced_transactions')}\n`;
  const out = { stdout: line };
  if (__ENV.SUMMARY) out[__ENV.SUMMARY] = JSON.stringify(data, null, 2);
  return out;
}
