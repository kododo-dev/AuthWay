import { useCallback, useEffect, useState } from 'react';
import { useParams } from 'react-router-dom';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import ListItemButton from '@mui/material/ListItemButton';
import MenuItem from '@mui/material/MenuItem';
import Paper from '@mui/material/Paper';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import useMediaQuery from '@mui/material/useMediaQuery';
import { useTheme } from '@mui/material/styles';
import { EmptyState, LoadingRows, PageHeader, SearchField } from '@kododo-dev/way-shell';
import { useShell } from '../components/shell';
import { getRoles, getUsers, type RoleSummary, type UserPage, type UserSummary } from '../api/api';
import { useCapabilities } from '../context/Capabilities';
import { useI18n } from '../i18n/I18nContext';
import { ListHead, Pager, UserAvatar, UserTags, columnsSx, listSx, pageSx, wideList } from '../components/parts';
import NewUserDialog from './NewUserDialog';
import UserPanel from './UserPanel';

const pageSize = 25;

type Filter = 'all' | 'attention' | 'locked';

const columns = '36px minmax(0, 2fr) minmax(0, 1fr) 190px';

// The list, and next to it the user chosen in it; on a narrow screen a row opens the full profile.
export default function UsersPage() {
  const { api, navigate, wayId } = useShell();
  const capabilities = useCapabilities()!;
  const { t } = useI18n();
  const theme = useTheme();
  const wide = useMediaQuery(theme.breakpoints.up('lg'));
  const params = useParams();
  const role = params.role;

  const [search, setSearch] = useState('');
  // From the overview: only the accounts that need attention, or only the locked ones.
  const filter: Filter = params.filter === 'attention' || params.filter === 'locked' ? params.filter : 'all';
  const attention = filter !== 'all';
  const [needAttention, setNeedAttention] = useState(0);
  const [page, setPage] = useState(0);
  const [result, setResult] = useState<UserPage | null>(null);
  const [roles, setRoles] = useState<RoleSummary[]>([]);
  const [failed, setFailed] = useState(false);
  const [creating, setCreating] = useState(false);
  const [selected, setSelected] = useState<string | null>(null);
  const [version, setVersion] = useState(0);
  const changed = useCallback(() => setVersion(v => v + 1), []);

  useEffect(() => {
    setPage(0);
  }, [filter, role]);

  // The search waits for a pause in typing.
  useEffect(() => {
    let current = true;
    const timer = setTimeout(() => {
      getUsers(api, { search, filter, role, page: page + 1, pageSize }).then(
        r => { if (current) { setResult(r); setFailed(false); } },
        () => { if (current) setFailed(true); },
      );
    }, 250);
    return () => { current = false; clearTimeout(timer); };
  }, [api, search, filter, role, page, version]);

  useEffect(() => {
    if (!capabilities.listUsers) return;
    let current = true;
    getUsers(api, { filter: 'attention', page: 1, pageSize: 1 }).then(r => { if (current) setNeedAttention(r.total); }, () => {});
    return () => { current = false; };
  }, [api, capabilities.listUsers, version]);

  useEffect(() => {
    if (capabilities.roles) getRoles(api).then(setRoles, () => setRoles([]));
  }, [api, capabilities.roles]);

  if (!capabilities.listUsers) {
    return (
      <>
        <PageHeader title={t.accounts} />
        <Alert severity="info" sx={{ m: 3 }}>{t.noListSupport}</Alert>
      </>
    );
  }

  const profile = (id: string) => navigate(wayId, `user/${encodeURIComponent(id)}`);
  const go = (name: string | undefined, to: Filter) => {
    setPage(0);
    const list = name ? `role/${encodeURIComponent(name)}` : 'users';
    navigate(wayId, to === 'all' ? list : `${list}/${to}`);
  };
  const filtered = !!search || attention || !!role;

  return (
    <Box sx={{ display: 'flex', flex: 1, minHeight: 0 }}>
      <Box sx={{ display: 'flex', flexDirection: 'column', flex: 1, minWidth: 0, minHeight: 0 }}>
        <PageHeader title={t.accounts} subtitle={result ? t.count(result.total) : undefined}>
          {capabilities.canEdit && <Button variant="contained" onClick={() => setCreating(true)}>{t.newUser}</Button>}
        </PageHeader>

        <Box sx={pageSx}>
          <Box sx={{ display: 'flex', flexWrap: 'wrap', gap: 1.5, mb: 2 }}>
            <Box sx={{ flex: '1 1 200px', maxWidth: 420 }}>
              <SearchField value={search} onChange={v => { setSearch(v); setPage(0); }} label={t.searchUsers} />
            </Box>
            {(needAttention > 0 || attention) && (
              <Button
                variant={attention ? 'contained' : 'outlined'}
                color={attention ? 'primary' : 'inherit'}
                aria-pressed={attention}
                onClick={() => go(role, attention ? 'all' : 'attention')}
              >
                {filter === 'locked' ? t.lockedAccounts : t.needAttention(needAttention)}
              </Button>
            )}
            {capabilities.roles && (
              <TextField
                select
                label={t.role}
                value={roles.some(r => r.name === role) ? role : ''}
                onChange={e => go(e.target.value, filter)}
                sx={{ minWidth: 160, '& .MuiOutlinedInput-root': { bgcolor: 'background.paper' } }}
                slotProps={{ inputLabel: { shrink: true }, select: { displayEmpty: true } }}
              >
                <MenuItem value="">{t.anyRole}</MenuItem>
                {roles.map(r => <MenuItem key={r.id} value={r.name}>{r.name}</MenuItem>)}
              </TextField>
            )}
          </Box>

          {failed && <Alert severity="error" sx={{ mb: 2 }}>{t.loadError}</Alert>}

          <Paper variant="outlined" data-testid="users" sx={{ overflow: 'hidden', ...listSx }}>
            {result && result.items.length > 0 && <ListHead columns={columns} names={['', t.account, capabilities.roles ? t.roles : '', t.state]} />}
            {!result && !failed && <LoadingRows />}
            {result?.items.map(u => (
              <UserRow
                key={u.id}
                user={u}
                selected={wide && selected === u.id}
                onClick={() => (wide ? setSelected(u.id) : profile(u.id))}
              />
            ))}
            {result?.items.length === 0 && (
              <EmptyState
                title={t.noUsers}
                text={filtered ? t.noUsersHint : undefined}
                action={filtered && (
                  <Button variant="outlined" color="inherit" onClick={() => { setSearch(''); go(undefined, 'all'); }}>
                    {t.clearFilters}
                  </Button>
                )}
              />
            )}
            {result && <Pager total={result.total} page={page} pageSize={pageSize} onPage={setPage} />}
          </Paper>
        </Box>
      </Box>

      {wide && selected && (
        <UserPanel key={selected} id={selected} onClose={() => setSelected(null)} onChanged={changed} onProfile={() => profile(selected)} />
      )}

      <NewUserDialog
        open={creating}
        onClose={() => setCreating(false)}
        onCreated={id => { setCreating(false); profile(id); }}
      />
    </Box>
  );
}

function UserRow({ user, selected, onClick }: { user: UserSummary; selected: boolean; onClick: () => void }) {
  const name = user.userName ?? user.email ?? user.id;
  return (
    <ListItemButton
      component="button"
      selected={selected}
      onClick={onClick}
      sx={{
        ...columnsSx(columns),
        width: '100%', textAlign: 'left', gridTemplateColumns: '36px minmax(0, 1fr)',
        '& > :nth-of-type(n+3)': { gridColumn: 2, [wideList]: { gridColumn: 'auto' } },
      }}
    >
      <UserAvatar name={name} />
      <Box sx={{ minWidth: 0 }}>
        <Typography noWrap sx={{ fontSize: '0.9rem', fontWeight: 600 }} data-testid="user-name">{name}</Typography>
        {user.email && user.email !== name && <Typography noWrap color="textSecondary" sx={{ fontSize: '0.8125rem' }}>{user.email}</Typography>}
      </Box>
      <Box title={user.roles.join(', ')} sx={{ minWidth: 0, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap', color: 'text.secondary', fontSize: '0.8125rem' }}>
        {user.roles.join(', ')}
      </Box>
      <Box sx={{ display: 'flex', flexWrap: 'wrap', gap: 0.5 }}><UserTags user={user} /></Box>
    </ListItemButton>
  );
}
