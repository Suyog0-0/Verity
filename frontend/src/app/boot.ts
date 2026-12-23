/** The loading screen in index.html. It is there before any script runs, and goes when the first page has been drawn. */
const screen = () => document.getElementById('boot');

export const bootDone = () => screen()?.remove();

/** What the first page is waiting for, and what to say if that takes long. */
export function bootSays(now: string, slow: string) {
  const [first, second] = screen()?.querySelectorAll('.boot-busy p') ?? [];
  if (first) first.textContent = now;
  if (second) second.textContent = slow;
}
/** Nothing can be shown, so the screen says so and offers another try. Once a page is open, the browser opens the address itself: after a release, the old files are gone. */
export function bootFailed(url?: string) {
  if (!screen() && url) return location.assign(url);
  screen()?.setAttribute('data-failed', '');
  if (url) screen()?.querySelector('form')?.setAttribute('action', url); // the router has already put the old address back
}
