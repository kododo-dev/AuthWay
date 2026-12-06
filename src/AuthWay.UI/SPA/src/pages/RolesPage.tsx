import { useCallback, useEffect, useState } from 'react';
import { useParams } from 'react-router-dom';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import Link from '@mui/material/Link';
import ListItemButton from '@mui/material/ListItemButton';
import ListItemText from '@mui/material/ListItemText';
import MenuItem from '@mui/material/MenuItem';
import Paper from '@mui/material/Paper';
import Stack from '@mui/material/Stack';
import Switch from '@mui/material/Switch';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import GroupsOutlinedIcon from '@mui/icons-material/GroupsOutlined';
import SmartToyOutlinedIcon from '@mui/icons-material/SmartToyOutlined';
import { ConfirmDialog, EmptyState, LoadingRows, PageHeader, Section } from '@kododo-dev/way-shell';
import { useShell } from '../components/shell';
import {
  createRole, deleteRole, getGroups, getPermissions, getRoles, getUser, getUsers, renameRole, setGroupRoles, setRolePermission,
  setUserRoles, type GroupSummary, type PermissionInfo, type PermissionMatrix, type RoleSummary, type UserPage, type UserSummary,
} from '../api/api';
import { useCapabilities } from '../context/Capabilities';
import { getApps, setAppRoles, type AppSummary } from '../api/apps';
import { useI18n } from '../i18n/I18nContext';
import { fieldErrors, messagesOf } from '../components/errors';
import { flatten, pathOf } from '../components/groupTree';
import { ErrorAlerts, NoRows, Pager, Row, UserAvatar, UserPicker, pageSx } from '../components/parts';

const pageSize = 25;

// The roles on the left; the chosen one on the right, with what it can do and who has it.
export default function RolesPage() {
  const { api, navigate, wayId } = useShell();
  const capabilities = useCapabilities()!;
  const { t } = useI18n();
  const id = useParams().roleId;
  const [roles, setRoles] = useState<RoleSummary[] | null>(null);
  const [groups, setGroups] = useState<GroupSummary[]>([]);
  const [matrix, setMatrix] = useState<PermissionMatrix | null>(null);
  const [error, setError] = useState<unknown>(null);
  const [creating, setCreating] = useState(false);

  const load = useCallback(async () => {
    try {
      const [r, g, m] = await Promise.all([
        getRoles(api),
        capabilities.groups ? getGroups(api) : [],
        capabilities.permissions ? getPermissions(api) : null,
      ]);
      setRoles(r);
      setGroups(g);
      setMatrix(m);
    } catch (e) {
      setError(e);
    }
  }, [api, capabilities.groups, capabilities.permissions]);

  useEffect(() => { if (capabilities.roles) load(); }, [load, capabilities.roles]);

  if (!capabilities.roles) {
    return (
      <>
        <PageHeader title={t.rolesAndPermissions} />
        <Alert severity="info" sx={{ m: 3 }}>{t.noRolesSupport}</Alert>
      </>
    );
  }

  const open = (role: string | null) => navigate(wayId, role ? `roles/${encodeURIComponent(role)}` : 'roles');
  const selected = roles?.find(r => r.id === id) ?? roles?.[0];

  const summary = (role: RoleSummary) => {
    const permissions = matrix?.roles.find(r => r.id === role.id);
    return t.roleSummary(
      role.users,
      groups.filter(g => g.roles.includes(role.name)).length,
      permissions && (permissions.all ? t.everything : String(permissions.permissions.length)),
    );
  };

  return (
    <Box sx={{ display: 'flex', flexDirection: 'column', flex: 1, minHeight: 0 }}>
      <PageHeader title={t.rolesAndPermissions}>
        {capabilities.canEdit && <Button variant="contained" onClick={() => setCreating(true)}>{t.newRole}</Button>}
      </PageHeader>

      <Box sx={pageSx}>
        {!!error && <Box sx={{ mb: 2 }}><ErrorAlerts error={error} /></Box>}
        {roles?.length === 0 && (
          <Section><EmptyState title={t.noRoles} text={t.noRolesHint} action={capabilities.canEdit && <Button variant="outlined" color="inherit" onClick={() => setCreating(true)}>{t.newRole}</Button>} /></Section>
        )}
        {!roles && !error && <LoadingRows />}
        {roles && selected && (
          <Box sx={{ display: 'flex', flexDirection: { xs: 'column', md: 'row' }, alignItems: { md: 'flex-start' }, gap: 2.5 }}>
            <Paper variant="outlined" component="nav" aria-label={t.roles} data-testid="roles" sx={{ width: { md: 300 }, flexShrink: 0, p: 1 }}>
              {roles.map(r => (
                <ListItemButton
                  key={r.id}
                  component="a"
                  href={`#${r.id}`}
                  selected={r.id === selected.id}
                  aria-current={r.id === selected.id ? 'true' : undefined}
                  onClick={e => { e.preventDefault(); open(r.id); }}
                  sx={{ borderRadius: '8px', py: 0.5 }}
                >
                  <ListItemText
                    primary={r.name}
                    secondary={summary(r)}
                    slotProps={{
                      primary: { sx: { fontSize: '0.9rem', fontWeight: r.id === selected.id ? 600 : 500 } },
                      secondary: { sx: { fontSize: '0.8125rem' } },
                    }}
                  />
                </ListItemButton>
              ))}
            </Paper>
            <RoleDetails
              key={selected.id}
              role={selected}
              groups={groups}
              matrix={matrix}
              setMatrix={setMatrix}
              reload={load}
              onDeleted={async () => { open(null); await load(); }}
            />
          </Box>
        )}
      </Box>

      {creating && (
        <RoleDialog
          role={null}
          onClose={() => setCreating(false)}
          onSave={async name => {
            const created = await createRole(api, name);
            setCreating(false);
            await load();
            open(created.id);
          }}
        />
      )}
    </Box>
  );
}

interface RoleDetailsProps {
  role: RoleSummary;
  groups: GroupSummary[];
  matrix: PermissionMatrix | null;
  setMatrix: (change: (matrix: PermissionMatrix | null) => PermissionMatrix | null) => void;
  reload: () => Promise<void>;
  onDeleted: () => void;
}

interface Question { title: string; action: () => Promise<void>; user?: boolean }

function RoleDetails({ role, groups, matrix, setMatrix, reload, onDeleted }: RoleDetailsProps) {
  const { api, navigate, wayId } = useShell();
  const capabilities = useCapabilities()!;
  const { t } = useI18n();
  const [users, setUsers] = useState<UserPage | null>(null);
  const [page, setPage] = useState(0);
  const [error, setError] = useState<unknown>(null);
  const [saving, setSaving] = useState<string | null>(null);
  const [renaming, setRenaming] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const [adding, setAdding] = useState(false);
  const [question, setQuestion] = useState<Question | null>(null);
  const [apps, setApps] = useState<AppSummary[]>([]);

  // Applications that call APIs on their own have roles too.
  const loadApps = useCallback(async () => {
    if (!capabilities.applications) return;
    try {
      setApps((await getApps(api)).filter(a => a.roles.includes(role.name)));
    } catch {
      setApps([]);
    }
  }, [api, role.name, capabilities.applications]);
  useEffect(() => { loadApps(); }, [loadApps]);

  const loadUsers = useCallback(async () => {
    if (!capabilities.listUsers) return;
    try {
      setUsers(await getUsers(api, { filter: 'all', role: role.name, page: page + 1, pageSize }));
    } catch (e) {
      setError(e);
    }
  }, [api, role.name, page, capabilities.listUsers]);
  useEffect(() => { loadUsers(); }, [loadUsers]);

  const run = async (action: () => Promise<void>) => {
    setError(null);
    try {
      await action();
    } catch (e) {
      setError(e);
    }
    await Promise.all([reload(), loadUsers(), loadApps()]);
  };

  // The roles as they are now, so that a change made elsewhere in the meantime stays.
  const setOfUser = async (userId: string, has: boolean) => {
    const others = (await getUser(api, userId)).user.roles.filter(r => r !== role.name);
    await setUserRoles(api, userId, has ? [...others, role.name] : others);
  };
  const setOfApp = async (app: AppSummary) => {
    const current = (await getApps(api)).find(a => a.id === app.id)?.roles ?? [];
    await setAppRoles(api, app.id, current.filter(r => r !== role.name));
  };
  const setOfGroup = async (groupId: string, has: boolean) => {
    const others = (await getGroups(api)).find(g => g.id === groupId)?.roles.filter(r => r !== role.name) ?? [];
    await setGroupRoles(api, groupId, has ? [...others, role.name] : others);
  };

  const toggle = async (permission: PermissionInfo, granted: boolean) => {
    setSaving(permission.name);
    // Shown at once; the reload puts back what was really saved.
    setMatrix(m => m && {
      ...m,
      roles: m.roles.map(r => (r.id !== role.id ? r : {
        ...r,
        permissions: granted ? [...r.permissions, permission.name] : r.permissions.filter(p => p !== permission.name),
      })),
    });
    await run(() => setRolePermission(api, role.id, permission.name, granted));
    setSaving(null);
  };

  const of = matrix?.roles.find(r => r.id === role.id);
  const has = (p: PermissionInfo) => !!of && (of.all || of.permissions.includes(p.name));
  const headings = [...new Set(matrix?.permissions.map(p => p.group))];
  const withRole = flatten(groups).map(n => n.group).filter(g => g.roles.includes(role.name));

  return (
    <Stack spacing={2} sx={{ flex: 1, minWidth: 0, maxWidth: 820, width: '100%' }} data-testid="role">
      <Box sx={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 1 }}>
        <Box sx={{ flex: '1 1 200px' }}>
          <Typography component="h2" sx={{ fontSize: '1.25rem', fontWeight: 600 }}>{role.name}</Typography>
          <Typography color="textSecondary" sx={{ fontSize: '0.8125rem' }}>{capabilities.canEdit && t.savedAtOnce}</Typography>
        </Box>
        {capabilities.canEdit && <Button variant="outlined" color="inherit" onClick={() => setRenaming(true)}>{t.rename}</Button>}
        {capabilities.canEdit && <Button variant="outlined" color="error" onClick={() => setDeleting(true)}>{t.delete}</Button>}
      </Box>

      <ErrorAlerts error={error} />

      {capabilities.permissions && matrix && (
        <Section title={t.whatRoleCan} flush>
          {of?.all && <Alert severity="info" sx={{ m: 2 }}>{t.allPermissionsOfRole}</Alert>}
          {matrix.permissions.length === 0 && <NoRows>{t.noPermissions}</NoRows>}
          <div data-testid="permissions">
            {headings.map(heading => {
              const inside = matrix.permissions.filter(p => p.group === heading);
              return (
                <Box key={heading} sx={{ '&:not(:last-child)': { borderBottom: 1, borderColor: 'divider' } }}>
                  <Typography component="h3" color="textSecondary" sx={{ px: 2.5, pt: 1.5, fontSize: '0.8125rem', fontWeight: 600 }}>
                    {t.grantedOf(heading, inside.filter(has).length, inside.length)}
                  </Typography>
                  {inside.map(p => (
                    <Row
                      key={p.name}
                      title={p.title ?? p.name}
                      text={(p.title || p.description) && (
                        <>
                          {p.description && <>{p.description} </>}
                          {p.title && <Box component="code" sx={{ fontSize: '0.75rem' }}>{p.name}</Box>}
                        </>
                      )}
                    >
                      <Switch
                        checked={has(p)}
                        disabled={!capabilities.canEdit || of?.all || saving === p.name}
                        onChange={e => toggle(p, e.target.checked)}
                        slotProps={{ input: { 'aria-label': p.title ?? p.name } }}
                      />
                    </Row>
                  ))}
                </Box>
              );
            })}
          </div>
        </Section>
      )}

      <Section
        title={t.whoHasRole}
        flush
        actions={capabilities.canEdit && <Button variant="outlined" color="inherit" onClick={() => setAdding(true)}>{t.addMember}</Button>}
      >
        <div data-testid="role-members">
          {withRole.map(g => (
            <Row
              key={g.id}
              avatar={<GroupsOutlinedIcon sx={{ width: 36, color: 'text.secondary' }} />}
              title={<Link component="button" onClick={() => navigate(wayId, `groups/${g.id}`)}>{pathOf(groups, g.id)}</Link>}
              text={t.groupWithMembers(g.members)}
            >
              {capabilities.canEdit && <Button
                variant="outlined"
                color="inherit"
                aria-label={t.revokeFrom(g.name)}
                onClick={() => setQuestion({ title: t.revokeRoleConfirm(role.name, g.name), action: () => setOfGroup(g.id, false) })}
              >
                {t.revoke}
              </Button>}
            </Row>
          ))}
          {users?.items.map(u => {
            const name = u.userName ?? u.email ?? u.id;
            return (
              <Row
                key={u.id}
                avatar={<UserAvatar name={name} />}
                title={<Link component="button" onClick={() => navigate(wayId, `user/${encodeURIComponent(u.id)}/access`)}>{name}</Link>}
                text={u.email !== name ? u.email : undefined}
              >
                {capabilities.canEdit && <Button
                  variant="outlined"
                  color="inherit"
                  aria-label={t.revokeFrom(name)}
                  onClick={() => setQuestion({ title: t.revokeRoleConfirm(role.name, name), action: () => setOfUser(u.id, false), user: true })}
                >
                  {t.revoke}
                </Button>}
              </Row>
            );
          })}
          {apps.map(a => (
            <Row
              key={a.id}
              avatar={<SmartToyOutlinedIcon sx={{ width: 36, color: 'text.secondary' }} />}
              title={<Link component="button" onClick={() => navigate(wayId, `apps/app/${a.id}`)}>{a.name}</Link>}
              text={t.appKinds.machine}
            >
              {capabilities.canEdit && !a.fromCode && <Button
                variant="outlined"
                color="inherit"
                aria-label={t.revokeFrom(a.name)}
                onClick={() => setQuestion({ title: t.revokeRoleConfirm(role.name, a.name), action: () => setOfApp(a) })}
              >
                {t.revoke}
              </Button>}
            </Row>
          ))}
          {users?.total === 0 && withRole.length === 0 && apps.length === 0 && <NoRows>{t.nobodyHasRole}</NoRows>}
        </div>
        {users && <Pager total={users.total} page={page} pageSize={pageSize} onPage={setPage} />}
      </Section>

      {renaming && (
        <RoleDialog
          role={role}
          onClose={() => setRenaming(false)}
          onSave={async name => { await renameRole(api, role.id, name); setRenaming(false); await reload(); }}
        />
      )}
      {adding && (
        <AddDialog
          role={role.name}
          groups={groups.filter(g => !g.roles.includes(role.name))}
          all={groups}
          onClose={() => setAdding(false)}
          onAddUser={user => { setAdding(false); run(() => setOfUser(user, true)); }}
          onAddGroup={group => { setAdding(false); run(() => setOfGroup(group, true)); }}
        />
      )}
      <ConfirmDialog
        open={!!question}
        title={question?.title}
        confirm={t.revoke}
        danger
        onClose={() => setQuestion(null)}
        onConfirm={() => {
          const { action, user } = question!;
          setQuestion(null);
          // The last one of a page: the page before it is the last one now.
          if (user && users?.items.length === 1 && page > 0) setPage(page - 1);
          run(action);
        }}
      />
      <ConfirmDialog
        open={deleting}
        title={t.deleteRoleConfirm(role.name)}
        confirm={t.deleteRole}
        danger
        onClose={() => setDeleting(false)}
        onConfirm={async () => {
          setDeleting(false);
          try {
            await deleteRole(api, role.id);
            onDeleted();
          } catch (e) {
            setError(e);
          }
        }}
      >
        {t.deleteRoleText}
      </ConfirmDialog>
    </Stack>
  );
}

interface AddDialogProps {
  role: string;
  /** Those without the role. */
  groups: GroupSummary[];
  all: GroupSummary[];
  onAddUser: (id: string) => void;
  onAddGroup: (id: string) => void;
  onClose: () => void;
}

function AddDialog({ role, groups, all, onAddUser, onAddGroup, onClose }: AddDialogProps) {
  const capabilities = useCapabilities()!;
  const { t } = useI18n();
  const [user, setUser] = useState<UserSummary | null>(null);
  const [group, setGroup] = useState('');
  return (
    <Dialog open onClose={onClose} fullWidth maxWidth="xs">
      <DialogTitle>{t.giveRole(role)}</DialogTitle>
      <DialogContent>
        <Stack spacing={2} sx={{ pt: 1 }}>
          {capabilities.listUsers && <UserPicker value={user} onChange={u => { setUser(u); setGroup(''); }} />}
          {groups.length > 0 && (
            <TextField
              select
              label={t.orGroup}
              value={group}
              onChange={e => { setGroup(e.target.value); setUser(null); }}
              helperText={t.groupRolesHint}
            >
              {groups.map(g => <MenuItem key={g.id} value={g.id}>{pathOf(all, g.id)}</MenuItem>)}
            </TextField>
          )}
        </Stack>
      </DialogContent>
      <DialogActions sx={{ px: 3, pb: 2.5 }}>
        <Button variant="outlined" color="inherit" onClick={onClose}>{t.cancel}</Button>
        <Button variant="contained" disabled={!user && !group} onClick={() => (user ? onAddUser(user.id) : onAddGroup(group))}>{t.give}</Button>
      </DialogActions>
    </Dialog>
  );
}

function RoleDialog({ role, onClose, onSave }: { role: RoleSummary | null; onClose: () => void; onSave: (name: string) => Promise<void> }) {
  const { t } = useI18n();
  const [name, setName] = useState(role?.name ?? '');
  const [error, setError] = useState<unknown>(null);

  const submit = async () => {
    setError(null);
    try {
      await onSave(name);
    } catch (e) {
      setError(e);
    }
  };

  return (
    <Dialog open onClose={onClose} fullWidth maxWidth="xs">
      <DialogTitle>{role ? t.rename : t.newRole}</DialogTitle>
      <DialogContent>
        <TextField
          autoFocus
          fullWidth
          sx={{ mt: 1 }}
          label={t.roleName}
          value={name}
          onChange={e => setName(e.target.value)}
          error={!!error}
          helperText={error ? fieldErrors(error, 'name') ?? messagesOf(error, t.loadError).join(' ') : undefined}
          slotProps={{ htmlInput: { 'data-testid': 'role-name' } }}
        />
      </DialogContent>
      <DialogActions sx={{ px: 3, pb: 2.5 }}>
        <Button variant="outlined" color="inherit" onClick={onClose}>{t.cancel}</Button>
        <Button variant="contained" onClick={submit} disabled={!name.trim()}>{role ? t.save : t.create}</Button>
      </DialogActions>
    </Dialog>
  );
}
