import { Layout, num, Rule } from './batch-api';

const LETTERS: Record<string, string> = { customer_id: 'C00001', policy_id: 'P000001', claim_id: 'CL000001' };
/** What a rule does to numbers and ids: an invented value before and after, and in words. Null for every other rule. */
export const rewriting = (r: Rule): { from: string; to: string; how: string } | null =>
  r.op === 'read_numbers' ? { from: r.style!, to: '1234.50', how: `read as a number written like ${r.style}` }
    : r.op === 'convert_unit' ? { from: '100', to: String(100 * r.factor!), how: `times ${r.factor}, for a whole year` }
      : r.op === 'take_id' ? { from: `No. ${LETTERS[r.column!]}`, to: LETTERS[r.column!], how: 'the id was taken out of the text around it' } : null;
/** A rule that says where a column comes from. */
export const placing = (r: Rule) => ['take_column', 'split_column', 'join_columns', 'fill_constant'].includes(r.op ?? '');
/** Why this value differs, when the rules for its column decide exactly what it becomes. */
export const whyExact = (rules: Rule[], dataset: string, column: string) => {
  const used = rules.filter((r) => r.dataset === dataset && r.column === column && rewriting(r));
  return used.length ? `${used.map((r) => rewriting(r)!.how).join(', ')}, from your answers (${used.map((r) => `rule ${r.id}`).join(', ')})` : null;
};

const SEPARATORS: Record<string, string> = { ',': 'commas', ';': 'semicolons', '\t': 'tabs', '|': 'vertical bars' };
/** How Verity read a file that isn't a CSV with exactly its own columns. */
export const readAs = ({ formats: [f, ...others] }: Layout) => {
  if (others.length) return `This file can be read in ${others.length + 1} ways. Verity asks which one is right after you finish the batch`;
  const how = f.kind === 'json' ? 'JSON' : f.kind === 'labels' ? `Labels and values, ${f.starts === 'blank' ? 'with a blank line after each record' : 'where the first label starts a record'}` : `Text separated by ${SEPARATORS[f.separator!]}`;
  return `${how}, ${num(f.records)} ${f.records === 1 ? 'record' : 'records'}`;
};
/** The endings a file's name may have. What is in the file decides how it is read. */
export const FILE_TYPES = ['.csv', '.tsv', '.txt', '.json', '.jsonl'];
