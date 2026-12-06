import type { WayApi } from '@kododo-dev/way-shell';

export { ApiError } from '@kododo-dev/way-shell';

export interface Capabilities {
  userType: string;
  keyType: string;
  managed: boolean;
  listUsers: boolean;
  roles: boolean;
  lockout: boolean;
  email: boolean;
  phone: boolean;
  twoFactor: boolean;
  logins: boolean;
  claims: boolean;
  passwords: boolean;
  groups: boolean;
  permissions: boolean;
  maxGroupDepth: number;
  sessions: boolean;
  securityStamp: boolean;
  events: boolean;
  accountPages: boolean;
  sendEmails: boolean;
  canEdit: boolean;
  canImpersonate: boolean;
  tellsImpersonated: boolean;
  actingAs: { userName: string | null; endsAt: string; endUrl: string } | null;
  loginSettings: boolean;
  applications: boolean;
}

export type UserFilter = 'all' | 'locked' | 'unconfirmed' | 'attention';

export interface UserSummary {
  id: string;
  userName: string | null;
  email: string | null;
  emailConfirmed: boolean;
  locked: boolean;
  lockoutEnd: string | null;
  twoFactorEnabled: boolean;
  roles: string[];
}

export interface UserPage {
  items: UserSummary[];
  total: number;
}

export interface UserField {
  name: string;
  value: string | null;
  /** What the application calls it. */
  label: string | null;
}

export interface UserDetails {
  user: UserSummary;
  phoneNumber: string | null;
  phoneNumberConfirmed: boolean;
  lockoutEnabled: boolean;
  accessFailedCount: number;
  hasPassword: boolean;
  logins: { provider: string; displayName: string | null }[];
  claims: { type: string; value: string }[];
  fields: UserField[];
  lastSeenAt: string | null;
}

export interface RoleSummary {
  id: string;
  name: string;
  users: number;
}

export interface UserQuery {
  search?: string;
  filter?: UserFilter;
  role?: string;
  page: number;
  pageSize: number;
}

export const getCapabilities = (api: WayApi) => api.post<Capabilities>('GetCapabilities');
export const getUsers = (api: WayApi, query: UserQuery) => api.post<UserPage>('GetUsers', query);
export const getUser = (api: WayApi, id: string) => api.post<UserDetails>('GetUser', { id });
export const createUser = (
  api: WayApi,
  user: { userName: string; email: string; emailConfirmed: boolean; password: string },
) => api.post<{ id: string }>('CreateUser', user);
export const updateUser = (
  api: WayApi,
  user: { id: string; userName: string; email: string; emailConfirmed: boolean; phoneNumber: string },
) => api.post<void>('UpdateUser', user);
export const lockUser = (api: WayApi, id: string, until: string | null) => api.post<void>('LockUser', { id, until });
export const unlockUser = (api: WayApi, id: string) => api.post<void>('UnlockUser', { id });
export const deleteUser = (api: WayApi, id: string) => api.post<void>('DeleteUser', { id });
export const setUserRoles = (api: WayApi, id: string, roles: string[]) => api.post<void>('SetUserRoles', { id, roles });
export const getRoles = (api: WayApi) => api.post<RoleSummary[]>('GetRoles');
export const createRole = (api: WayApi, name: string) => api.post<{ id: string }>('CreateRole', { name });
export const renameRole = (api: WayApi, id: string, name: string) => api.post<void>('RenameRole', { id, name });
export const deleteRole = (api: WayApi, id: string) => api.post<void>('DeleteRole', { id });

export interface PermissionInfo {
  name: string;
  group: string;
  title: string | null;
  description: string | null;
}

export interface RolePermissions {
  id: string;
  name: string;
  all: boolean;
  permissions: string[];
}

export interface PermissionMatrix {
  permissions: PermissionInfo[];
  roles: RolePermissions[];
}

export interface GroupSummary {
  id: string;
  parentId: string | null;
  name: string;
  description: string | null;
  members: number;
  roles: string[];
}

export interface GroupMemberPage {
  items: { id: string; userName: string | null; email: string | null; admin: boolean }[];
  total: number;
}

export interface UserAccess {
  groups: string[];
  roles: { role: string; groupId: string | null; group: string | null; allPermissions: boolean }[];
  allPermissions: boolean;
  permissions: { name: string; title: string | null; roles: string[] }[];
}

export const getPermissions = (api: WayApi) => api.post<PermissionMatrix>('GetPermissions');
export const setRolePermission = (api: WayApi, roleId: string, permission: string, granted: boolean) =>
  api.post<void>('SetRolePermission', { roleId, permission, granted });
export const getUserAccess = (api: WayApi, id: string) => api.post<UserAccess>('GetUserAccess', { id });
export const getGroups = (api: WayApi) => api.post<GroupSummary[]>('GetGroups');
export const getGroupMembers = (api: WayApi, id: string, page: number, pageSize: number) =>
  api.post<GroupMemberPage>('GetGroupMembers', { id, page, pageSize });
export const createGroup = (api: WayApi, name: string, description: string, parentId: string | null) =>
  api.post<{ id: string }>('CreateGroup', { name, description, parentId });
export const updateGroup = (api: WayApi, id: string, name: string, description: string) =>
  api.post<void>('UpdateGroup', { id, name, description });
export const moveGroup = (api: WayApi, id: string, parentId: string | null) => api.post<void>('MoveGroup', { id, parentId });
export const deleteGroup = (api: WayApi, id: string, deleteChildren: boolean) =>
  api.post<void>('DeleteGroup', { id, deleteChildren });
export const setGroupMember = (api: WayApi, id: string, userId: string, member: boolean) =>
  api.post<void>('SetGroupMember', { id, userId, member });
export const setGroupAdmin = (api: WayApi, id: string, userId: string, admin: boolean) =>
  api.post<void>('SetGroupAdmin', { id, userId, admin });

/** A group the user is the administrator of, or one below it. */
export interface ManagedGroup {
  id: string;
  parentId: string | null;
  name: string;
  path: string;
  locked: boolean;
}

export interface ManagedMember {
  id: string;
  userName: string | null;
  email: string | null;
  groupId: string;
  group: string;
  admin: boolean;
  canChange: boolean;
}

export interface ManagedMemberPage { items: ManagedMember[]; total: number }

export const getMyGroups = (api: WayApi) => api.post<ManagedGroup[]>('GetMyGroups', {});
export const getMyGroupMembers = (
  api: WayApi, query: { groupId: string | null; search: string; page: number; pageSize: number },
) => api.post<ManagedMemberPage>('GetMyGroupMembers', query);
export const addMyGroupMember = (api: WayApi, groupId: string, name: string) =>
  api.post<void>('AddMyGroupMember', { groupId, name });
export const removeMyGroupMember = (api: WayApi, groupId: string, userId: string) =>
  api.post<void>('RemoveMyGroupMember', { groupId, userId });
export const moveMyGroupMember = (api: WayApi, groupId: string, toGroupId: string, userId: string) =>
  api.post<void>('MoveMyGroupMember', { groupId, toGroupId, userId });

export const setGroupRoles = (api: WayApi, id: string, roles: string[]) => api.post<void>('SetGroupRoles', { id, roles });

export interface UserSession {
  id: string;
  createdAt: string;
  lastSeenAt: string;
  expiresAt: string;
  ipAddress: string | null;
  userAgent: string | null;
  isCurrent: boolean;
}

export interface EventQuery {
  userId?: string | null;
  category?: string | null;
  from?: string | null;
  to?: string | null;
}

export interface EventPage {
  items: {
    id: string;
    time: string;
    type: string;
    userId: string | null;
    userName: string | null;
    actorId: string | null;
    actorName: string | null;
    ipAddress: string | null;
    userAgent: string | null;
    details: Record<string, string | null> | null;
  }[];
  total: number;
}

export const getEvents = (api: WayApi, query: EventQuery & { page: number; pageSize: number }) =>
  api.post<EventPage>('GetEvents', query);
/** Per hour, the oldest first, from the start of the first hour. */
export interface Activity { from: string; signIns: number[]; failed: number[] }
export const getActivity = (api: WayApi) => api.post<Activity>('GetActivity', {});
export const getSessions = (api: WayApi, userId: string) => api.post<UserSession[]>('GetSessions', { userId });
export const revokeSession = (api: WayApi, userId: string, sessionId: string) =>
  api.post<void>('RevokeSession', { userId, sessionId });
export const signOutEverywhere = (api: WayApi, id: string) => api.post<void>('SignOutEverywhere', { id });
export const resetTwoFactor = (api: WayApi, id: string) => api.post<void>('ResetTwoFactor', { id });
export const sendPasswordLink = (api: WayApi, id: string) => api.post<void>('SendPasswordLink', { id });
export const sendConfirmation = (api: WayApi, id: string) => api.post<void>('SendConfirmation', { id });
export const createPasswordLink = (api: WayApi, id: string) => api.post<{ link: string }>('CreatePasswordLink', { id });

export interface LoginSettings {
  /** Null without account pages; so are the others that may be. */
  allowRegistration: boolean | null;
  requireConfirmedEmail: boolean;
  allowDeletion: boolean | null;
  passwordLength: number;
  maxFailedAttempts: number;
  lockoutMinutes: number;
  reauthenticationMinutes: number;
  passkeys: boolean | null;
  disabledProviders: string[];
}

export interface LoginSettingsInfo {
  settings: LoginSettings;
  providers: { name: string; title: string }[];
  confirmationFixed: boolean;
  canSend: boolean;
}

export const getLoginSettings = (api: WayApi) => api.post<LoginSettingsInfo>('GetLoginSettings');
export const saveLoginSettings = (api: WayApi, settings: LoginSettings) => api.post<void>('SaveLoginSettings', settings);
export const impersonate = (api: WayApi, id: string, reason: string, returnUrl: string) =>
  api.post<{ url: string }>('Impersonate', { id, reason, returnUrl });
export const confirmWho = (api: WayApi, proof: { password?: string; credential?: string }) => api.post<void>('Confirm', proof);
export const getPasskeyRequest = (api: WayApi) => api.post<{ options: string }>('GetPasskeyRequest');
