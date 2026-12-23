// @ts-expect-error Node's types aren't installed, and only this test reads files.
import { readFileSync } from 'node:fs';
import { TestBed } from '@angular/core/testing';
import { Brand } from './brand';

describe('Brand', () => {
  it('is drawn the same way wherever a copy is needed', async () => {
    const fixture = TestBed.createComponent(Brand);
    const logo: HTMLElement = fixture.nativeElement;
    fixture.componentRef.setInput('busy', true);
    await fixture.whenStable();
    expect(logo.querySelector('.drawing .ghost')).not.toBeNull();
    fixture.componentRef.setInput('busy', false);
    await fixture.whenStable();
    expect(logo.querySelector('.drawing, .ghost')).toBeNull(); // nothing of the drawing stays behind
    expect(logo.textContent!.trim()).toBe('Verity');
    const shapes = [...logo.querySelectorAll('path')].map((p) => p.getAttribute('d')!);
    expect(shapes).toHaveLength(2);
    for (const file of ['src/index.html', 'public/favicon.svg', '../docs/assets/verity-hero.svg']) {
      const copy = readFileSync(file, 'utf8');
      for (const shape of shapes) expect(copy.includes(shape), file).toBe(true);
    }
  });
});
