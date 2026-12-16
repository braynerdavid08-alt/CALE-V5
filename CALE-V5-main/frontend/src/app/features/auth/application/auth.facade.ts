import { Injectable, inject, signal } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { Router } from '@angular/router';
import { apiErrorCode, mapApiError } from '../../../core/http/map-api-error';
import { MotivationService } from '../../../core/motivation/motivation.service';
import { PushService } from '../../../core/notifications/push.service';
import { SessionStore } from '../../../core/auth/session.store';
import { stashReturnUrl, takeReturnUrl } from '../../../core/auth/return-url';
import { AuthApi } from '../api/auth.api';
import { Guardian, LegalConsent } from '../../legal/legal.api';

@Injectable({ providedIn: 'root' })
export class AuthFacade {
  private readonly api = inject(AuthApi);
  private readonly session = inject(SessionStore);
  private readonly motivation = inject(MotivationService);
  private readonly router = inject(Router);
  private readonly push = inject(PushService);

  readonly loading = signal(false);
  readonly error = signal<string | null>(null);
  readonly success = signal<string | null>(null);

  login(email: string, password: string, returnUrl?: string | null): void {
    if (returnUrl) {
      stashReturnUrl(returnUrl);
    }
    this.run(() => this.api.login(email, password).subscribe({
      next: (res) => this.enter(res, returnUrl),
      error: (err) => this.failLogin(err, email)
    }));
  }

  register(
    name: string,
    email: string,
    password: string,
    consent: LegalConsent,
    birthDate: string,
    guardian: Guardian | null
  ): void {
    this.run(() => this.api.register(name, email, password, consent, birthDate, guardian).subscribe({
      next: (res) => this.afterRegister(res),
      error: (err) => this.failRegister(err, email)
    }));
  }

  registerTeacher(name: string, email: string, password: string, consent: LegalConsent): void {
    this.run(() => this.api.registerTeacher(name, email, password, consent).subscribe({
      next: (res) => this.afterRegister(res),
      error: (err) => this.failRegister(err, email)
    }));
  }

  registerSchool(body: Record<string, unknown>): void {
    const email = typeof body['email'] === 'string' ? body['email'] : '';
    this.run(() => this.api.registerSchool(body).subscribe({
      next: (res) => this.afterRegister(res),
      error: (err) => this.failRegister(err, email)
    }));
  }

  confirmEmail(email: string, code: string): void {
    this.run(() => this.api.confirmEmail(email, code).subscribe({
      next: (res) => this.enter(res),
      error: (err) => this.fail(err)
    }));
  }

  resendConfirmation(email: string): void {
    this.success.set(null);
    this.run(() => this.api.resendConfirmation(email).subscribe({
      next: (res) => {
        this.loading.set(false);
        this.success.set(res.message || 'Código reenviado. Revisa tu correo.');
      },
      error: (err) => this.fail(err)
    }));
  }

  changePassword(currentPassword: string, newPassword: string): void {
    this.success.set(null);
    this.run(() => this.api.changePassword(currentPassword, newPassword)
      .subscribe({
        next: () => {
          this.loading.set(false);
          this.session.patchUser({ mustChangePassword: false });
          this.success.set('Contraseña actualizada.');
        },
        error: (err) => this.fail(err)
      }));
  }

  logout(): void {
    void this.push.detach().finally(() =>
      this.api.logout().subscribe({
        next: () => this.finishLogout(),
        error: () => this.finishLogout()
      })
    );
  }

  private finishLogout(): void {
    this.motivation.clearSession();
    this.session.clear();
    void this.router.navigateByUrl('/login');
  }

  private afterRegister(res: {
    email: string;
    message: string;
    requiresEmailConfirmation?: boolean;
    token?: string;
    userId?: number;
    name?: string;
    role?: string;
    mustChangePassword?: boolean;
  }): void {
    if (res.requiresEmailConfirmation === false && res.userId != null && res.name && res.role) {
      this.enter({
        token: res.token ?? '',
        userId: res.userId,
        name: res.name,
        email: res.email,
        role: res.role,
        mustChangePassword: !!res.mustChangePassword,
        usesCookieAuth: !res.token
      });
      return;
    }
    this.goVerify(res.email);
  }

  private goVerify(email: string): void {
    this.loading.set(false);
    void this.router.navigate(['/verify-email'], {
      queryParams: { email }
    });
  }

  private enter(res: Parameters<SessionStore['set']>[0], returnUrl?: string | null): void {
    this.motivation.clearSession();
    this.session.set(res);
    // Wait for /me so schoolId/membership land before home/simulator (avoids "independent" flash).
    this.api.me().subscribe({
      next: (me) => {
        this.session.applyMe(me);
        this.finishEnter(res.role, !!res.mustChangePassword, returnUrl);
      },
      error: () => {
        this.api.me().subscribe({
          next: (me) => {
            this.session.applyMe(me);
            this.finishEnter(res.role, !!res.mustChangePassword, returnUrl);
          },
          error: () => {
            // Membership gates fall back to API errors if /me fails.
            this.finishEnter(res.role, !!res.mustChangePassword, returnUrl);
          }
        });
      }
    });
  }

  private finishEnter(
    role: string,
    mustChangePassword: boolean,
    returnUrl?: string | null
  ): void {
    this.motivation.ensureSessionTip(role);
    this.loading.set(false);
    if (mustChangePassword) {
      stashReturnUrl(returnUrl);
      void this.router.navigateByUrl('/profile');
      return;
    }
    const target = takeReturnUrl(returnUrl) ?? this.session.homeRoute();
    void this.router.navigateByUrl(target);
  }

  private run(start: () => void): void {
    this.loading.set(true);
    this.error.set(null);
    start();
  }

  private fail(err: unknown): void {
    this.loading.set(false);
    this.error.set(mapApiError(err));
  }

  /** Account may already exist pending when delivery fails after create. */
  private failRegister(err: unknown, email: string): void {
    this.loading.set(false);
    const detail = apiErrorCode(err);
    if (
      email &&
      (detail === 'email_send_failed' ||
        detail === 'email_delivery_misconfigured' ||
        detail === 'email_pending_confirmation')
    ) {
      this.error.set(mapApiError(err));
      void this.router.navigate(['/verify-email'], { queryParams: { email } });
      return;
    }
    this.error.set(mapApiError(err));
  }

  private failLogin(err: unknown, email: string): void {
    this.loading.set(false);
    const detail = err instanceof HttpErrorResponse
      ? err.error?.detail
      : null;
    if (detail === 'email_not_confirmed') {
      void this.router.navigate(['/verify-email'], {
        queryParams: { email }
      });
      return;
    }
    this.error.set(mapApiError(err));
  }
}
