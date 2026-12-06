import type { WayApi } from '@kododo-dev/way-shell';

export type AppKind = 'web' | 'public' | 'machine';

export interface AppSummary {
  id: string;
  clientId: string;
  name: string;
  kind: AppKind;
  fromCode: boolean;
  disabled: boolean;
  people: number;
  lastUsedAt: string | null;
  secretExpiresAt: string | null;
  /** Of an application that calls APIs on its own. */
  roles: string[];
}

export interface AppSettings {
  name: string;
  redirectUris: string[];
  postLogoutRedirectUris: string[];
  scopes: string[];
  allowRefreshTokens: boolean;
  requireConsent: boolean;
  backChannelLogoutUri: string | null;
}

export interface AppDetails {
  app: AppSummary;
  settings: AppSettings;
  secrets: { id: string; createdAt: string; expiresAt: string }[];
  scopeChoices: { name: string; api: string | null; description: string | null }[];
  canAskConsent: boolean;
}

export interface AppUser {
  userId: string;
  name: string | null;
  allowedAt: string | null;
  lastUsedAt: string | null;
}

export type Mode = 'server' | 'token' | 'none';

export interface ScopeUse {
  name: string;
  description: string | null;
  apps: number;
}

export interface ApiInfo {
  name: string;
  title: string;
  fromCode: boolean;
  scopes: ScopeUse[];
  permissions: string[];
  mode: Mode | null;
  codeMode: Mode;
  accessTokenMinutes: number | null;
}

export interface ApiList {
  standard: ScopeUse[];
  apis: ApiInfo[];
  defaultMode: Mode;
  defaultMinutes: number;
}

export interface ApiSettings {
  name: string;
  isNew: boolean;
  title: string;
  scopes: { name: string; description: string | null }[];
  permissions: string[];
  mode: Mode | null;
  accessTokenMinutes: number | null;
}

export interface KeyList {
  keys: { number: number; activatesAt: string; state: 'next' | 'used' | 'old'; endsAt: string | null }[];
  lifetimeDays: number;
  publishDays: number;
}

export const getApps = (api: WayApi) => api.post<AppSummary[]>('GetApps');
export const getApp = (api: WayApi, id: string) => api.post<AppDetails>('GetApp', { id });
export const getAppUsers = (api: WayApi, id: string, page: number, pageSize: number) =>
  api.post<{ items: AppUser[]; total: number }>('GetAppUsers', { id, page, pageSize });
export const createApp = (api: WayApi, app: { clientId: string; name: string; kind: AppKind; redirectUri: string }) =>
  api.post<{ id: string; secret: string | null }>('CreateApp', app);
export const saveApp = (api: WayApi, id: string, settings: AppSettings) => api.post<void>('SaveApp', { id, ...settings });
export const setAppEnabled = (api: WayApi, id: string, enabled: boolean) => api.post<void>('SetAppEnabled', { id, enabled });
export const deleteApp = (api: WayApi, id: string) => api.post<void>('DeleteApp', { id });
export const createAppSecret = (api: WayApi, id: string, months: number) =>
  api.post<{ secret: string }>('CreateAppSecret', { id, months });
export const deleteAppSecret = (api: WayApi, id: string, secretId: string) => api.post<void>('DeleteAppSecret', { id, secretId });
export const revokeAppUser = (api: WayApi, id: string, userId: string) => api.post<void>('RevokeAppUser', { id, userId });
export const revokeAppUsers = (api: WayApi, id: string) => api.post<void>('RevokeAppUsers', { id });
export const setAppRoles = (api: WayApi, id: string, roles: string[]) => api.post<void>('SetAppRoles', { id, roles });
export const getApis = (api: WayApi) => api.post<ApiList>('GetApis');
export const saveApi = (api: WayApi, settings: ApiSettings) => api.post<void>('SaveApi', settings);
export const deleteApi = (api: WayApi, name: string) => api.post<void>('DeleteApi', { name });
export const getKeys = (api: WayApi) => api.post<KeyList>('GetKeys');
export const createKey = (api: WayApi) => api.post<void>('CreateKey');
