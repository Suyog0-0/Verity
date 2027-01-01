import { Layout, num, Rule } from './batch-api';

const LETTERS: Record<string, string> = { customer_id: 'C00001', policy_id: 'P000001', claim_id: 'CL000001' };
/** What a rule does to numbers and ids: an invented value before and after, and in words. Null for every other rule. */
export const rewriting = (r: Rule): { from: string; to: string; how: string } | null =>
  r.op === 'read_numbers' ? { from: r.style!, to: '1234.50', how: `read as a number written like ${r.style}` }
    : r.op === 'convert_unit' ? { from: '100', to: String(100 * r.factor!), how: `times ${r.factor}, for a whole year` }
      : r.op === 'take_id' ? { from: `No. ${LETTERS[r.column!]}`, to: LETTERS[r.column!], how: 'the id was taken out of the text around it' }
        : r.op === 'tidy_id' ? { from: LETTERS[r.column!].toLowerCase().replace(/^[a-z]+/, '$&-'), to: LETTERS[r.column!], how: 'the id was written the usual way' }
          : r.op === 'read_whole' ? { from: '45.0', to: '45', how: 'read as a whole number' } : null;
/** A value without what nobody can see. The same rule as tidy_text in the worker. */
export const tidy = (value: string) => value.replace(/\p{Cf}/gu, '').replace(/[\p{Z}\s]/gu, ' ').trim();
/** Why two values that look the same differ, or null if they don't look the same. */
export const whySame = (before: string, after: string) => before.trim() === after ? 'spaces around the value were removed' : tidy(before) === after ? 'characters nobody can see were removed' : null;
const PARTS: Record<string, [string, string]> = {
  YYYY: ['2020', '\\d{4}'], Month: ['April', '[A-Za-z]{4,9}'], Mon: ['Apr', '[A-Za-z]{3}'], MM: ['04', '\\d{1,2}'], DD: ['03', '\\d{1,2}'], M: ['4', '\\d{1,2}'], D: ['3', '\\d{1,2}'], ' hh:mm': [' 14:30', '[ T].+'], '.': ['.', '\\.'],
};
const parts = (format: string, use: 0 | 1) => format.replace(/YYYY|Month|Mon|MM|DD|M|D| hh:mm|\./g, (part) => PARTS[part][use]);
/** The same made-up day in any format, to show what a date rule does. */
export const written = (format: string) => parts(format, 0);
/** Whether a value has the form that a date rule reads. */
export const shaped = (format: string) => new RegExp(`^${parts(format, 1)}$`);
/** A rule that says where a column comes from. */
export const placing = (r: Rule) => ['take_column', 'split_column', 'join_columns', 'fill_constant'].includes(r.op ?? '');
/** Why this value differs, when the rules for its column decide exactly what it becomes. */
export const whyExact = (rules: Rule[], dataset: string, column: string) => {
  const used = rules.filter((r) => r.dataset === dataset && r.column === column && rewriting(r));
  return used.length ? `${used.map((r) => rewriting(r)!.how).join(', ')}, from your answers (${used.map((r) => `rule ${r.id}`).join(', ')})` : null;
};

const SEPARATORS: Record<string, string> = { ',': 'commas', ';': 'semicolons', '\t': 'tabs', '|': 'vertical bars', '^': 'the sign ^', '~': 'the sign ~', ':': 'colons', '│': 'drawn lines', '┃': 'drawn lines', '║': 'drawn lines', '  ': 'two spaces or more', ' ': 'spaces' };
/** How Verity read a file that isn't a CSV with exactly its own columns. */
export const readAs = ({ formats: [f, ...others] }: Layout) => {
  if (others.length) return `This file can be read in ${others.length + 1} ways. Verity asks which one is right after you finish the batch`;
  const how = f.kind === 'json' ? 'JSON' : f.kind === 'labels' ? `Labels and values, ${f.starts === 'blank' ? 'with a blank line after each record' : 'where the first label starts a record'}` : f.kind === 'aligned' ? 'Text lined up in columns' : `Text separated by ${SEPARATORS[f.separator!]}`;
  return `${how}, ${num(f.records)} ${f.records === 1 ? 'record' : 'records'}${f.names === false ? ', without names for the columns' : ''}${f.uneven ? `. ${num(f.uneven)} ${f.uneven === 1 ? 'record doesn’t' : 'records don’t'} fit the columns and will be looked at one by one` : ''}`;
};
/** What was odd about a row, as uneven.py says it, and whether its values could be read. */
export const NOTES: Record<string, string> = {
  missing: 'Too few values. The empty cell is marked, and nothing was moved or filled in', together: 'One value had a separator in it', extra: 'Too many values. What was left over is kept in the original text, not in a column',
  separator: 'Another separator than the rest of the file', quotation: 'A stray quotation mark', overlap: 'A value was longer than its column',
  unclear: 'Not read, because the values could belong to the columns in more than one way. These rows are set aside with their whole text',
};
/** The endings a file's name may have. What is in the file decides how it is read. */
export const FILE_TYPES = ['.csv', '.tsv', '.txt', '.json', '.jsonl'];
