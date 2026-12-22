import { HttpClient, HttpInterceptorFn } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { AuthClient } from '@supabase/auth-js';
import { firstValueFrom, from, switchMap, tap } from 'rxjs';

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
      this.http.get<{ supabaseUrl: string; supabasePublishableKey: string }>('/api/config'),
    ).then(
      (c) => new AuthClient({ url: `${c.supabaseUrl}/auth/v1`, headers: { apikey: c.supabasePublishableKey }, storageKey: SESSION }),
      (error) => {
        this.client = undefined; // let the next attempt try again
        throw error;
      },
    );
    return this.client;
  }

  /** The current access token, refreshed first if it has expired. */
  async token(): Promise<string | undefined> {
    return (await (await this.load()).getSession()).data.session?.access_token;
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
  const stored = localStorage.getItem(SESSION);
  const token = await inject(Auth).token().catch(() => null); // null: Verity couldn't be reached, so nothing is known to have ended
  return token ? true : router.parseUrl(stored && token === undefined ? '/sign-in?ended' : '/sign-in');
};

/** Someone who is already signed in goes to their batches instead. Without a stored session there's nothing to ask the network. */
export const signedOut: CanActivateFn = async () => {
  const router = inject(Router);
  const auth = inject(Auth);
  if (!localStorage.getItem(SESSION)) return true;
  return (await auth.token().catch(() => undefined)) ? router.parseUrl('/') : true;
};
