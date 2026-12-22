import { Report, Rule } from './batch-api';

/** An invented result and its final plan, for tests only. */
export const REPORT: Report = {
  totals: { received: 5030, clean: 4935, set_aside: 65, duplicates: 30 },
  datasets: { customers: { received: 5030, clean: 4935, set_aside: 65, duplicates: 30, reasons: { out_of_range: 25, missing: 40 } } },
  changes: [
    { id: 'M01', dataset: 'customers', column: 'region', values: ['N.', 'Nth'], becomes: 'North', detects: 'region is one of: N., Nth', does: 'change it to North', reason: 'N. is short for North.', severity: 'medium', confidence: 0.9, changed: 150 },
    { id: 'M02', dataset: 'customers', column: 'join_date', formats: ['YYYY/MM/DD'], detects: 'join_date is written as YYYY/MM/DD', does: 'rewrite it as YYYY-MM-DD', reason: 'Second means month-first.', severity: 'low', confidence: 0.95, changed: 120 },
  ],
  suspicious: [{ dataset: 'customers', column: 'join_date', what: 'later than the day the batch was finished', count: 3 }],
  checks: { passed: 60 },
  provenance: { inputs: { customers: 'aaa111' }, outputs: { 'customers.clean.csv': 'bbb222' }, planVersion: 2, planSha256: 'ccc333', checksVersion: 1, checksSha256: 'ddd444' },
};
export const RULES: Rule[] = [...REPORT.changes,
  { id: 'S15', dataset: 'customers', column: 'join_date', detects: 'join_date: bad format', does: 'set the row aside with its original values', reason: 'x', severity: 'high', confidence: 1 }];
