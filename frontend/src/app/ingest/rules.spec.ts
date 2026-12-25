import { readAs } from './rules';

describe('readAs', () => {
  it('says how a file was read, or that it could be read in several ways', () => {
    const some = { records: 1200, columns: 5 };
    expect(readAs({ formats: [{ kind: 'delimited', separator: '\t', ...some }] })).toBe('Text separated by tabs, 1,200 records');
    expect(readAs({ formats: [{ kind: 'json', records: 1, columns: 5 }] })).toBe('JSON, 1 record');
    expect(readAs({ formats: [{ kind: 'labels', starts: 'label', ...some }] })).toBe('Labels and values, where the first label starts a record, 1,200 records');
    expect(readAs({ formats: [{ kind: 'labels', starts: 'blank', ...some }, { kind: 'labels', starts: 'label', ...some }] })).toContain('can be read in 2 ways');
  });
});
