/** The loading screen in index.html. It is there before any script runs, and goes when the first page has been drawn. */
const screen = () => document.getElementById('boot');

export const bootDone = () => screen()?.remove();

/** Nothing can be shown, so the screen says so and offers another try. Does nothing once a page is open. */
export function bootFailed(url?: string) {
  screen()?.setAttribute('data-failed', '');
  if (url) screen()?.querySelector('form')?.setAttribute('action', url); // the router has already put the old address back
}
