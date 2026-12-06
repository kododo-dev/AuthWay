import { useCallback, useEffect, useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import IconButton from '@mui/material/IconButton';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import CloseIcon from '@mui/icons-material/Close';
import { LoadingRows } from '@kododo-dev/way-shell';
import { useShell } from '../components/shell';
import {
  getSessions, getUser, getUserAccess, unlockUser,
  type UserAccess, type UserDetails, type UserSession,
} from '../api/api';
import { useCapabilities } from '../context/Capabilities';
import { useI18n } from '../i18n/I18nContext';
import { deviceOf } from '../components/device';
import { fieldName } from '../components/texts';
import { ErrorAlerts, Fact, UserAvatar, UserTags, useLockText } from '../components/parts';
import { usePasswordLink } from './usePasswordLink';

interface UserPanelProps {
  id: string;
  onClose: () => void;
  onChanged: () => void;
  onProfile: () => void;
}

// What one usually wants to know about a user, next to the list; the rest is in the full profile.
export default function UserPanel({ id, onClose, onChanged, onProfile }: UserPanelProps) {
  const { api } = useShell();
  const capabilities = useCapabilities()!;
  const { t, lang } = useI18n();
  const lockText = useLockText();
  const [details, setDetails] = useState<UserDetails | null>(null);
  const [access, setAccess] = useState<UserAccess | null>(null);
  const [sessions, setSessions] = useState<UserSession[] | null>(null);
  const [error, setError] = useState<unknown>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const load = useCallback(async () => {
    setDetails(await getUser(api, id));
    const [a, s] = await Promise.all([
      capabilities.groups ? getUserAccess(api, id) : null,
      capabilities.sessions ? getSessions(api, id) : null,
    ]);
    setAccess(a);
    setSessions(s);
  }, [api, id, capabilities.groups, capabilities.sessions]);

  useEffect(() => { load().catch(setError); }, [load]);

  const run = async (action: () => Promise<void>, done: string) => {
    setError(null);
    setNotice(null);
    try {
      await action();
      await load();
      onChanged();
      setNotice(done);
    } catch (e) {
      setError(e);
    }
  };
  const password = usePasswordLink(details, run);

  const user = details?.user;
  const name = user?.userName ?? user?.email ?? id;
  const throughGroups = [...new Set(access?.roles.filter(r => r.groupId).map(r => t.roleThrough(r.role, r.group!)))];

  return (
    <Box
      component="aside"
      aria-label={name}
      data-testid="user-panel"
      sx={{ width: 360, flexShrink: 0, overflow: 'auto', bgcolor: 'background.paper', borderLeft: 1, borderColor: 'divider', p: 2.5 }}
    >
      <Stack spacing={2}>
        <Box sx={{ display: 'flex', alignItems: 'center', gap: 1.5 }}>
          <UserAvatar name={name} size={44} />
          <Box sx={{ flex: 1, minWidth: 0 }}>
            <Typography component="h2" noWrap sx={{ fontSize: '1.0625rem', fontWeight: 600 }}>{name}</Typography>
            {user?.email && <Typography noWrap color="textSecondary" sx={{ fontSize: '0.8125rem' }}>{user.email}</Typography>}
          </Box>
          <IconButton size="small" aria-label={t.close} onClick={onClose}><CloseIcon fontSize="small" /></IconButton>
        </Box>

        <ErrorAlerts error={error} />
        {notice && <Alert severity="success" onClose={() => setNotice(null)}>{notice}</Alert>}
        {!details && !error && <LoadingRows rows={4} />}

        {details && user && (
          <>
            {user.locked && (
              <Alert severity="error">
                {lockText(user)}
                {capabilities.canEdit && <Box sx={{ mt: 1 }}>
                  <Button size="small" variant="outlined" color="inherit" onClick={() => run(() => unlockUser(api, id), t.unlocked)}>{t.unlock}</Button>
                </Box>}
              </Alert>
            )}
            {!user.locked && <Box sx={{ display: 'flex', '&:empty': { display: 'none' } }}><UserTags user={user} /></Box>}

            <Stack component="dl" spacing={1.5} sx={{ m: 0 }}>
              {capabilities.roles && (
                <Fact name={t.roles}>
                  {user.roles.length > 0 ? user.roles.join(', ') : throughGroups.length > 0 ? null : t.none}
                  {throughGroups.map(x => <Box key={x} component="span" sx={{ display: 'block' }}>{x}</Box>)}
                </Fact>
              )}
              {capabilities.passwords && <Fact name={t.password}>{details.hasPassword ? t.hasPassword : t.noPassword}</Fact>}
              {capabilities.twoFactor && <Fact name={t.secondFactor}>{user.twoFactorEnabled ? t.on : t.off}</Fact>}
              {details.lastSeenAt && <Fact name={t.lastSeen}>{new Date(details.lastSeenAt).toLocaleString(lang, { dateStyle: 'medium', timeStyle: 'short' })}</Fact>}
              {sessions && (
                <Fact name={t.sessions}>
                  {sessions.length === 0 ? t.noSessions : t.sessionsSummary(sessions.length, deviceOf(sessions[0].userAgent) ?? t.unknownClient)}
                </Fact>
              )}
              {details.fields.filter(f => f.value).map(f => <Fact key={f.name} name={fieldName(t, f)}>{f.value}</Fact>)}
            </Stack>

            {password.link && <PasswordLink link={password.link} />}

            <Box sx={{ display: 'flex', flexWrap: 'wrap', gap: 1 }}>
              <Button variant="contained" onClick={onProfile}>{t.fullProfile}</Button>
              {password.start && <Button variant="outlined" color="inherit" onClick={password.start}>{password.label}</Button>}
            </Box>
          </>
        )}
      </Stack>
    </Box>
  );
}

/** The link to give to the user; it is not shown again. */
export function PasswordLink({ link }: { link: string }) {
  const { t } = useI18n();
  return (
    <TextField
      fullWidth
      label={t.passwordLink}
      value={link}
      helperText={t.passwordLinkHelp}
      onFocus={e => e.target.select()}
      slotProps={{ htmlInput: { readOnly: true, 'data-testid': 'password-link' } }}
    />
  );
}
