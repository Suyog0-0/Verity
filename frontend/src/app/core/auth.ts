import { HttpClient, HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { AuthClient } from '@supabase/auth-js';
import { firstValueFrom, from, switchMap, tap, throwError, timeout } from 'rxjs';

const SESSION = 'verity-auth';

/** Where the API is, set per build in angular.json. Empty in development, where the dev server passes /api on. */
declare const API_ORIGIN: string;

/** Supabase sign-in. The API tells the browser the project URL and its public key, so no build contains them. */
@Injectable({ providedIn: 'root' })
export class Auth {
  private readonly http = inject(HttpClient);
  private client?: Promise<InstanceType<typeof AuthClient>>;

  private load(): Promise<InstanceType<typeof AuthClient>> {
    this.client ??= firstValueFrom(
      this.http.get<{ supabaseUrl: string; supabasePublishableKey: string }>('/api/config').pipe(
        // The first page waits for this. A sleeping server needs about a minute, and nobody should wait for ever.
        timeout({ first: 90_000, with: () => throwError(() => new HttpErrorResponse({ status: 0 })) }),
      ),
    ).then(
      (c) => new AuthClient({ url: `${c.supabaseUrl}/auth/v1`, headers: { apikey: c.supabasePublishableKey }, storageKey: SESSION }),
      (error) => {
        this.client = undefined; // let the next attempt try again
        throw error;
      },
    );
    return this.client;
  }

  /** The current access token, refreshed first if it has expired. Fails when that can't be checked, which isn't the same as having none. */
  async token(): Promise<string | undefined> {
    const { data, error } = await (await this.load()).getSession();
    // A refused session has been cleared by now. One that is still there only couldn't be refreshed.
    if (error && localStorage.getItem(SESSION)) throw new HttpErrorResponse({ status: 0 });
    return data.session?.access_token;
  }

  /** Whose session this is, for the header. */
  async email(): Promise<string | undefined> {
    return (await (await this.load()).getSession()).data.session?.user?.email;
  }

  /** Returns a message to show, or null when signed in. */
  async signIn(email: string, password: string): Promise<string | null> {
    try {
      const { error } = await (await this.load()).signInWithPassword({ email, password });
      if (!error) return null;
      if (error.status === 400) return 'That email and password don’t match an account. Check both and try again.';
      if (error.status === 429) return 'Too many attempts. Wait a minute, then try again.';
      return 'Sign-in isn’t working right now. Try again in a moment.';
    } catch {
      return 'Verity isn’t responding. Check your connection and try again.';
    }
  }

  async signOut(): Promise<void> {
    await (await this.load()).signOut({ scope: 'local' });
  }
}

/** Adds the token to Verity API calls only. Signed storage URLs must never receive it. A refused token leads back to sign-in. */
export const authInterceptor: HttpInterceptorFn = (request, next) => {
  if (!request.url.startsWith('/api/') || request.url === '/api/config') return next(request);
  const auth = inject(Auth);
  const router = inject(Router);
  return from(auth.token()).pipe(
    switchMap((token) => next(token ? request.clone({ setHeaders: { Authorization: `Bearer ${token}` } }) : request)),
    tap({ error: (e) => e.status === 401 && void auth.signOut().finally(() => router.navigateByUrl('/sign-in?ended')) }),
  );
};

/** Last in the chain, so everything before it can recognise Verity API calls by their /api/ path. */
export const apiOrigin: HttpInterceptorFn = (request, next) =>
  next(request.url.startsWith('/api/') ? request.clone({ url: API_ORIGIN + request.url }) : request);

export const signedIn: CanActivateFn = async () => {
  const router = inject(Router);
  if (!localStorage.getItem(SESSION)) return router.parseUrl('/sign-in');
  // If Verity can't be reached, nothing is known to have ended: open the page, which says what's wrong and can try again.
  const open = await inject(Auth).token().then(Boolean, () => true);
  return open || router.parseUrl('/sign-in?ended');
};

/** Someone who is already signed in goes to their batches instead. Without a stored session there's nothing to ask the network. */
export const signedOut: CanActivateFn = async () => {
  const router = inject(Router);
  const auth = inject(Auth);
  if (!localStorage.getItem(SESSION)) return true;
  return (await auth.token().catch(() => undefined)) ? router.parseUrl('/') : true;
};
