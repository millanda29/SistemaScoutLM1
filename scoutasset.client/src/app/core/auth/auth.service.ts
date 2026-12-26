import { Injectable, signal } from '@angular/core';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Router } from '@angular/router';
import { catchError, tap, throwError } from 'rxjs';
import { LoginRequest, LoginResponse } from '../models/models';

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly tokenKey = 'auth_token';
  private readonly userKey = 'auth_user';

  isAuthenticated = signal(false);
  userRoles = signal<string[]>([]);
  userName = signal<string>('');

  constructor(
    private http: HttpClient,
    private router: Router
  ) {
    this.loadSession();
  }

  login(request: LoginRequest) {
    return this.http
      .post<LoginResponse>('/api/auth/login', request)
      .pipe(
        tap((res) => {
          localStorage.setItem(this.tokenKey, res.token);
          localStorage.setItem(
            this.userKey,
            JSON.stringify({ userName: res.userName, roles: res.roles })
          );
          this.isAuthenticated.set(true);
          this.userRoles.set(res.roles);
          this.userName.set(res.userName);
        })
      );
  }

  logout() {
    localStorage.removeItem(this.tokenKey);
    localStorage.removeItem(this.userKey);
    this.isAuthenticated.set(false);
    this.userRoles.set([]);
    this.userName.set('');
    this.router.navigate(['/login']);
  }

  getToken(): string | null {
    return localStorage.getItem(this.tokenKey);
  }

  hasRole(role: string): boolean {
    return this.userRoles().includes(role);
  }

  forgotPassword(email: string) {
    return this.http.post('/api/auth/forgot-password', { email });
  }

  resetPassword(data: { email: string; token: string; newPassword: string }) {
    return this.http.post('/api/auth/reset-password', data);
  }

  setPassword(data: { email?: string; userName?: string; currentPassword: string; newPassword: string }) {
    return this.http.post('/api/auth/set-password', data);
  }

  private loadSession() {
    const token = localStorage.getItem(this.tokenKey);
    const userData = localStorage.getItem(this.userKey);
    if (!token || !userData) return;

    try {
      if (this.isTokenExpired(token)) {
        localStorage.removeItem(this.tokenKey);
        localStorage.removeItem(this.userKey);
        return;
      }
      const user = JSON.parse(userData);
      this.isAuthenticated.set(true);
      this.userRoles.set(Array.isArray(user?.roles) ? user.roles : []);
      this.userName.set(typeof user?.userName === 'string' ? user.userName : '');
    } catch {
      localStorage.removeItem(this.tokenKey);
      localStorage.removeItem(this.userKey);
    }
  }

  private isTokenExpired(token: string): boolean {
    const parts = token.split('.');
    if (parts.length !== 3) return true;
    const base64 = parts[1].replace(/-/g, '+').replace(/_/g, '/');
    const payload = JSON.parse(atob(base64));
    if (typeof payload?.exp !== 'number') return false;
    return payload.exp * 1000 <= Date.now();
  }
}
