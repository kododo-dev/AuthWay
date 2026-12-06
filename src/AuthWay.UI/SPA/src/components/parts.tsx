import { useEffect, useState, type ReactNode } from 'react';
import Alert from '@mui/material/Alert';
import Autocomplete from '@mui/material/Autocomplete';
import Avatar from '@mui/material/Avatar';
import Box from '@mui/material/Box';
import TextField from '@mui/material/TextField';
import TablePagination from '@mui/material/TablePagination';
import Typography from '@mui/material/Typography';
import { alpha, type Theme } from '@mui/material/styles';
import { StatusTag } from '@kododo-dev/way-shell';
import { useShell } from './shell';
import { getUsers, type UserSummary } from '../api/api';
import { useCapabilities } from '../context/Capabilities';
import { useI18n } from '../i18n/I18nContext';
import { messagesOf } from './errors';

export { Fact, ListHead, columnsSx, listSx, pageSx, wideList } from '@kododo-dev/way-shell';

const initials = (name: string) =>
  name.split('@')[0].split(/[\s._-]+/).filter(Boolean).slice(0, 2).map(x => [...x][0].toUpperCase()).join('');

export function UserAvatar({ name, size = 36 }: { name: string; size?: number }) {
  return (
    <Avatar
      aria-hidden
      sx={theme => ({
        width: size, height: size, fontSize: size / 2.8, fontWeight: 600,
        bgcolor: alpha(theme.palette.primary.main, 0.14), color: 'primary.main',
      })}
    >
      {initials(name)}
    </Avatar>
  );
}

interface RowProps {
  avatar?: ReactNode;
  title: ReactNode;
  text?: ReactNode;
  /** On the right. */
  children?: ReactNode;
}

/** A row of a card: what it is on the left, what can be done with it on the right. */
export function Row({ avatar, title, text, children }: RowProps) {
  return (
    <Box
      sx={{
        display: 'flex', alignItems: 'center', flexWrap: 'wrap', gap: 1.5, px: 2.5, py: 1.25, minHeight: 62,
        '&:not(:last-of-type)': { borderBottom: 1, borderColor: 'divider' },
      }}
    >
      {avatar}
      <Box sx={{ flex: '1 1 180px', minWidth: 0, overflowWrap: 'anywhere' }}>
        <Typography component="div" sx={{ fontSize: '0.9rem', fontWeight: 500 }}>{title}</Typography>
        {text && <Typography component="div" color="textSecondary" sx={{ fontSize: '0.8125rem' }}>{text}</Typography>}
      </Box>
      {children}
    </Box>
  );
}

/** The calendar icon of a date field, drawn by the browser, in the mode of the panel. */
export const dateSx = (theme: Theme) => ({ colorScheme: theme.palette.mode });

/** In place of the rows when there are none. */
export function NoRows({ children }: { children: ReactNode }) {
  return <Typography color="textSecondary" sx={{ px: 2.5, py: 2, fontSize: '0.875rem' }}>{children}</Typography>;
}

/** Only what needs attention; nothing for a user in order. */
export function UserTags({ user }: { user: UserSummary }) {
  const capabilities = useCapabilities()!;
  const { t } = useI18n();
  return (
    <>
      {user.locked && <StatusTag level="error">{t.locked}</StatusTag>}
      {capabilities.email && user.email && !user.emailConfirmed && <StatusTag level="warning">{t.filterUnconfirmed}</StatusTag>}
    </>
  );
}

const isForever = (end: string | null) => !!end && new Date(end).getUTCFullYear() >= 9999;

/** "Locked until ..." */
export function useLockText() {
  const { t, lang } = useI18n();
  return (user: UserSummary) => isForever(user.lockoutEnd)
    ? t.lockedForever
    : t.lockedUntil(new Date(user.lockoutEnd!).toLocaleString(lang, { dateStyle: 'medium', timeStyle: 'short' }));
}

export function ErrorAlerts({ error, onClose }: { error: unknown; onClose?: () => void }) {
  const { t } = useI18n();
  if (!error) return null;
  return <>{messagesOf(error, t.loadError).map(m => <Alert key={m} severity="error" onClose={onClose}>{m}</Alert>)}</>;
}

interface PagerProps {
  total: number;
  page: number;
  pageSize: number;
  onPage: (page: number) => void;
}

/** Nothing when everything fits on one page. */
export function Pager({ total, page, pageSize, onPage }: PagerProps) {
  const { t } = useI18n();
  if (total <= pageSize) return null;
  return (
    <TablePagination
      component="div"
      count={total}
      page={page}
      onPageChange={(_, p) => onPage(p)}
      rowsPerPage={pageSize}
      rowsPerPageOptions={[pageSize]}
      labelDisplayedRows={({ from, to, count }) => `${from}-${to} ${t.of} ${count}`}
    />
  );
}

/** A user found by name or email. */
export function UserPicker({ value, onChange }: { value: UserSummary | null; onChange: (user: UserSummary | null) => void }) {
  const { api } = useShell();
  const { t } = useI18n();
  const [search, setSearch] = useState('');
  const [options, setOptions] = useState<UserSummary[]>([]);

  useEffect(() => {
    let current = true;
    const timer = setTimeout(() => {
      getUsers(api, { search, filter: 'all', page: 1, pageSize: 10 })
        .then(p => { if (current) setOptions(p.items); }, () => { if (current) setOptions([]); });
    }, 250);
    return () => { current = false; clearTimeout(timer); };
  }, [api, search]);

  return (
    <Autocomplete
      sx={{ flex: 1, minWidth: 200 }}
      options={options}
      value={value}
      onChange={(_, v) => onChange(v)}
      inputValue={search}
      onInputChange={(_, v) => setSearch(v)}
      filterOptions={o => o}
      getOptionKey={u => u.id}
      getOptionLabel={u => u.userName ?? u.email ?? u.id}
      isOptionEqualToValue={(a, b) => a.id === b.id}
      renderInput={params => <TextField {...params} label={t.searchUsers} />}
    />
  );
}
