import { useEffect, useState } from 'react';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Menu from '@mui/material/Menu';
import MenuItem from '@mui/material/MenuItem';
import Box from '@mui/material/Box';
import CheckIcon from '@mui/icons-material/Check';
import BlockIcon from '@mui/icons-material/Block';
import { ConfirmDialog, SearchField, Section } from '@kododo-dev/way-shell';
import { useShell } from '../components/shell';
import {
  getGroups, getPermissions, getRoles, getUserAccess, setGroupMember, setUserRoles,
  type GroupSummary, type PermissionMatrix, type RoleSummary, type UserAccess, type UserDetails,
} from '../api/api';
import { useCapabilities } from '../context/Capabilities';
import { useI18n } from '../i18n/I18nContext';
import { flatten, pathOf } from '../components/groupTree';
import { NoRows, Row } from '../components/parts';

interface AccessTabProps {
  details: UserDetails;
  /** Runs a change, then loads the user again. */
  run: (action: () => Promise<void>) => Promise<void>;
}

interface Question { title: string; confirm: string; action: () => Promise<void> }

// The user's roles and groups, and what they let the user do, with the reason for each permission.
export default function AccessTab({ details, run }: AccessTabProps) {
  const { api, navigate, wayId } = useShell();
  const capabilities = useCapabilities()!;
  const { t } = useI18n();
  const { id, roles: direct } = details.user;
  const name = details.user.userName ?? id;
  const [access, setAccess] = useState<UserAccess | null>(null);
  const [roles, setRoles] = useState<RoleSummary[]>([]);
  const [groups, setGroups] = useState<GroupSummary[]>([]);
  const [matrix, setMatrix] = useState<PermissionMatrix | null>(null);
  const [failed, setFailed] = useState(false);
  const [search, setSearch] = useState('');
  const [question, setQuestion] = useState<Question | null>(null);

  useEffect(() => {
    let current = true;
    Promise.all([
      capabilities.roles ? getRoles(api) : [],
      capabilities.groups ? getUserAccess(api, id) : null,
      capabilities.groups ? getGroups(api) : [],
      capabilities.permissions ? getPermissions(api) : null,
    ]).then(
      ([r, a, g, m]) => {
        if (!current) return;
        setRoles(r);
        setAccess(a);
        setGroups(g);
        setMatrix(m);
        setFailed(false);
      },
      () => { if (current) setFailed(true); },
    );
    return () => { current = false; };
  }, [api, id, details, capabilities]);

  if (failed) return <Alert severity="error">{t.loadError}</Alert>;

  const throughGroups = access?.roles.filter(r => r.groupId) ?? [];
  const mine = groups.filter(g => access?.groups.includes(g.id));
  const granted = new Map(access?.permissions.map(p => [p.name, p.roles]));
  const term = search.trim().toLowerCase();
  const permissions = matrix?.permissions.filter(p => `${p.title ?? ''} ${p.name}`.toLowerCase().includes(term)) ?? [];

  /** "the role Editor (through the group Sales)" */
  const reason = (role: string) => {
    const group = access?.roles.find(r => r.role === role && r.groupId);
    return group && !direct.includes(role) ? t.roleThrough(role, group.group!) : role;
  };

  return (
    <>
      {capabilities.roles && (
        <Section
          title={t.roles}
          flush
          actions={capabilities.canEdit && (
            <AddMenu
              label={t.addRole}
              options={roles.filter(r => !direct.includes(r.name)).map(r => ({ id: r.id, label: r.name }))}
              onAdd={roleId => run(() => setUserRoles(api, id, [...direct, roles.find(r => r.id === roleId)!.name]))}
            />
          )}
        >
          <div data-testid="user-roles">
            {direct.map(role => (
              <Row key={role} title={role} text={t.directly}>
                {capabilities.canEdit && <Button
                  variant="outlined"
                  color="inherit"
                  sx={{ minWidth: 150 }}
                  aria-label={t.revokeRole(role)}
                  onClick={() => setQuestion({
                    title: t.revokeRoleConfirm(role, name),
                    confirm: t.revoke,
                    action: () => setUserRoles(api, id, direct.filter(r => r !== role)),
                  })}
                >
                  {t.revoke}
                </Button>}
              </Row>
            ))}
            {throughGroups.map(r => (
              <Row key={`${r.role} ${r.groupId}`} title={r.role} text={t.throughGroup(r.group!)}>
                <Button variant="outlined" color="inherit" sx={{ minWidth: 150 }} onClick={() => navigate(wayId, `groups/${r.groupId}`)}>{t.showGroup}</Button>
              </Row>
            ))}
            {direct.length === 0 && throughGroups.length === 0 && <NoRows>{t.noRolesOfUser}</NoRows>}
          </div>
        </Section>
      )}

      {capabilities.groups && (
        <Section
          title={t.groups}
          flush
          actions={capabilities.canEdit && (
            <AddMenu
              label={t.addToGroup}
              options={flatten(groups).filter(n => !mine.some(g => g.id === n.group.id)).map(n => ({ id: n.group.id, label: pathOf(groups, n.group.id) }))}
              onAdd={groupId => run(() => setGroupMember(api, groupId, id, true))}
            />
          )}
        >
          <div data-testid="user-groups">
            {mine.map(g => (
              <Row key={g.id} title={g.name} text={g.parentId ? pathOf(groups, g.id) : undefined}>
                {capabilities.canEdit && <Button
                  variant="outlined"
                  color="inherit"
                  onClick={() => setQuestion({
                    title: t.removeMemberConfirm(name, g.name),
                    confirm: t.removeMember,
                    action: () => setGroupMember(api, g.id, id, false),
                  })}
                >
                  {t.removeMember}
                </Button>}
              </Row>
            ))}
            {mine.length === 0 && <NoRows>{t.noGroupsOfUser}</NoRows>}
          </div>
        </Section>
      )}

      {matrix && access && (
        <Section title={t.whatUserCan} flush>
          {access.allPermissions && <Alert severity="info" sx={{ m: 2 }}>{t.hasAllPermissions}</Alert>}
          {matrix.permissions.length > 6 && <Box sx={{ p: 2, pb: 1 }}><SearchField value={search} onChange={setSearch} label={t.searchPermissions} /></Box>}
          <div data-testid="user-permissions">
            {permissions.map(p => {
              const because = granted.get(p.name);
              const givenBy = matrix.roles.filter(r => r.all || r.permissions.includes(p.name)).map(r => r.name);
              return (
                <Row
                  key={p.name}
                  avatar={because
                    ? <CheckIcon fontSize="small" titleAccess={t.yes} sx={{ color: 'success.main' }} />
                    : <BlockIcon fontSize="small" titleAccess={t.no} sx={{ color: 'text.secondary' }} />}
                  title={<Box component="span" sx={{ color: because ? 'text.primary' : 'text.secondary' }}>{p.title ?? p.name}</Box>}
                  text={because
                    ? t.because(because.map(reason).join(', '))
                    : givenBy.length > 0 ? t.givenBy(givenBy.join(', ')) : t.givenByNone}
                />
              );
            })}
            {permissions.length === 0 && <NoRows>{term ? t.nothingFound : t.noPermissions}</NoRows>}
          </div>
        </Section>
      )}

      <ConfirmDialog
        open={!!question}
        title={question?.title}
        confirm={question?.confirm ?? ''}
        danger
        onClose={() => setQuestion(null)}
        onConfirm={() => { const { action } = question!; setQuestion(null); run(action); }}
      />
    </>
  );
}

interface AddMenuProps {
  label: string;
  options: { id: string; label: string }[];
  onAdd: (id: string) => void;
}

function AddMenu({ label, options, onAdd }: AddMenuProps) {
  const [anchor, setAnchor] = useState<HTMLElement | null>(null);
  return (
    <>
      <Button variant="outlined" color="inherit" disabled={options.length === 0} aria-haspopup="menu" onClick={e => setAnchor(e.currentTarget)}>{label}</Button>
      <Menu anchorEl={anchor} open={!!anchor} onClose={() => setAnchor(null)}>
        {options.map(o => <MenuItem key={o.id} onClick={() => { setAnchor(null); onAdd(o.id); }}>{o.label}</MenuItem>)}
      </Menu>
    </>
  );
}
