import { provideHttpClient, withInterceptors, withXhr } from '@angular/common/http';
import { ApplicationConfig, provideBrowserGlobalErrorListeners } from '@angular/core';
import { PreloadAllModules, provideRouter, RouteReuseStrategy, withComponentInputBinding, withInMemoryScrolling, withPreloading, withViewTransitions } from '@angular/router';
import { NewPagePerId, routes } from './app.routes';
import { apiOrigin, authInterceptor } from './core/auth';
import { lateNotice } from './core/late';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    // The other pages are fetched once the first one is there, so opening them doesn't wait for their code.
    provideRouter(routes, withPreloading(PreloadAllModules), withComponentInputBinding(), withInMemoryScrolling({ scrollPositionRestoration: 'enabled' }), withViewTransitions({ skipInitialTransition: true })),
    { provide: RouteReuseStrategy, useClass: NewPagePerId },
    // XHR, because the default fetch backend can't report upload progress.
    provideHttpClient(withXhr(), withInterceptors([lateNotice, authInterceptor, apiOrigin])),
  ],
};
