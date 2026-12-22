import { HttpClient, HttpInterceptorFn } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { AuthClient } from '@supabase/auth-js';
import { firstValueFrom, from, switchMap } from 'rxjs';

/** Supabase sign-in. The API tells the browser the project URL and its public key, so no build contains them. */
@Injectable({ providedIn: 'root' })
export class Auth {
  private readonly http = inject(HttpClient);
  private client?: Promise<InstanceType<typeof AuthClient>>;

  private load(): Promise<InstanceType<typeof AuthClient>> {
    this.client ??= firstValueFrom(
      this.http.get<{ supabaseUrl: string; supabasePublishableKey: string }>('/api/config'),
    ).then(
      (c) => new AuthClient({ url: `${c.supabaseUrl}/auth/v1`, headers: { apikey: c.supabasePublishableKey }, storageKey: 'verity-auth' }),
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

  /** Returns a message to show, or null when signed in. */
  async signIn(email: string, password: string): Promise<string | null> {
    try {
      const { error } = await (await this.load()).signInWithPassword({ email, password });
      return error ? (error.status === 400 ? 'That email and password don’t match an account.' : error.message) : null;
    } catch {
      return 'The Verity API isn’t responding. Is it running?';
    }
  }

  async signOut(): Promise<void> {
    await (await this.load()).signOut({ scope: 'local' });
  }
}

/** Adds the token to Verity API calls only. Signed storage URLs must never receive it. */
export const authInterceptor: HttpInterceptorFn = (request, next) => {
  if (!request.url.startsWith('/api/') || request.url === '/api/config') return next(request);
  return from(inject(Auth).token()).pipe(
    switchMap((token) => next(token ? request.clone({ setHeaders: { Authorization: `Bearer ${token}` } }) : request)),
  );
};

export const signedIn: CanActivateFn = async () => {
  const router = inject(Router);
  const token = await inject(Auth).token().catch(() => undefined);
  return token ? true : router.parseUrl('/sign-in');
};
