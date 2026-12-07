// Prints each run of a phase and the median per scenario as Markdown, from the k6 summaries run.sh saved.
//   docker compose -p plload-before -f docker-compose.yml -f loadtest/compose.loadtest.yml \
//     run --rm --no-deps -T k6 run --quiet -e PHASE=before report.js
// Each column's median is taken on its own, so a median row can mix values from different runs.
const PHASE = __ENV.PHASE;
const RUNS = Number(__ENV.RUNS || 3);
const SECONDS = Number(__ENV.SECONDS || 60);
const SCENARIOS = [
  ['spread', 'transfer'],
  ['hot', 'transfer'],
  ['history', 'history'],
];

function load(path) {
  try {
    return JSON.parse(open(path));
  } catch (e) {
    return null;
  }
}

function count(summary, metric) {
  return summary.metrics[metric]?.values.count ?? 0;
}

function extract(summary, reconciliation, endpoint) {
  const requests = count(summary, `http_reqs{endpoint:${endpoint}}`);
  const duration = summary.metrics[`http_req_duration{endpoint:${endpoint}}`].values;
  const s409 = count(summary, 'status_409');
  const errors = count(summary, 'status_5xx') + count(summary, 'status_other_4xx');
  return {
    p50: duration.med,
    p95: duration['p(95)'],
    p99: duration['p(99)'],
    rps: requests / SECONDS,
    requests,
    s2xx: count(summary, 'status_2xx'),
    s409,
    s429: count(summary, 'status_429'),
    s5xx: count(summary, 'status_5xx'),
    rate409: (100 * s409) / requests,
    errorRate: (100 * errors) / requests,
    balanced: reconciliation?.metrics.reconciliation_balanced?.values.value === 1 ? 'yes' : 'NO',
  };
}

function median(values) {
  const sorted = [...values].sort((a, b) => a - b);
  return sorted[Math.floor(sorted.length / 2)];
}

const fmt = {
  p50: (v) => v.toFixed(1),
  p95: (v) => v.toFixed(1),
  p99: (v) => v.toFixed(1),
  rps: (v) => v.toFixed(0),
  requests: (v) => String(v),
  s2xx: (v) => String(v),
  s409: (v) => String(v),
  s429: (v) => String(v),
  s5xx: (v) => String(v),
  rate409: (v) => `${v.toFixed(2)}%`,
  errorRate: (v) => `${v.toFixed(2)}%`,
};
const columns = Object.keys(fmt);

const lines = [];
for (const [scenario, endpoint] of SCENARIOS) {
  const runs = [];
  for (let n = 1; n <= RUNS; n++) {
    const summary = load(`/results/${PHASE}/${scenario}-${n}/summary.json`);
    const reconciliation = load(`/results/${PHASE}/${scenario}-${n}/reconciliation.json`);
    if (summary) runs.push({ name: `${scenario}-${n}`, ...extract(summary, reconciliation, endpoint) });
  }
  if (runs.length === 0) continue;

  lines.push(`### ${PHASE} ${scenario} (ms, ${SECONDS} s windows)`, '');
  lines.push(`| run | ${columns.join(' | ')} | balanced |`);
  lines.push(`|${'---|'.repeat(columns.length + 2)}`);
  for (const r of runs) {
    lines.push(`| ${r.name} | ${columns.map((c) => fmt[c](r[c])).join(' | ')} | ${r.balanced} |`);
  }
  const med = columns.map((c) => fmt[c](median(runs.map((r) => r[c]))));
  lines.push(`| **median** | ${med.join(' | ')} | ${runs.every((r) => r.balanced === 'yes') ? 'all' : 'NOT ALL'} |`, '');
}

export const options = { scenarios: { report: { executor: 'shared-iterations', vus: 1, iterations: 1 } } };

export default function () {}

export function handleSummary() {
  return { stdout: `${lines.join('\n')}\n` };
}
