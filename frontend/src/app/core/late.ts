import { HttpEventType, HttpInterceptorFn } from '@angular/common/http';
import { computed, signal } from '@angular/core';
import { finalize, tap } from 'rxjs';

const LATE_MS = 8_000;
const AWAKE_MS = 10 * 60_000; // the server falls asleep after 15 minutes without a request
const late = signal(0);
let heard = -Infinity;

/** What to say while a request has been unanswered for long, or ''. */
export const lateNote = computed(() => !late() ? '' : `This is taking longer than usual. ${Date.now() - heard < AWAKE_MS
  ? 'Verity is still waiting for its server.' : 'The server sleeps when nobody uses it, and waking it can take a minute.'}`);

/** Notices when the Verity API keeps someone waiting, whatever they asked for. */
export const lateNotice: HttpInterceptorFn = (request, next) => {
  // The sign-in page asks for this one before anybody waits for it.
  if (!request.url.startsWith('/api/') || request.url === '/api/config') return next(request);
  let counted = false;
  const timer = setTimeout(() => { counted = true; late.update((n) => n + 1); }, LATE_MS);
  const settle = () => {
    clearTimeout(timer);
    if (counted) late.update((n) => n - 1);
    counted = false;
  };
  return next(request).pipe(
    tap((e) => {
      if (e.type === HttpEventType.Sent || e.type === HttpEventType.UploadProgress) return;
      heard = Date.now();
      settle();
    }),
    finalize(settle),
  );
};
