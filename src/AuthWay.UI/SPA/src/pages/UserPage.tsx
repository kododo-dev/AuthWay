import { useCallback, useEffect, useMemo, useState } from 'react';
import { createPortal } from 'react-dom';
import { useParams } from 'react-router-dom';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Checkbox from '@mui/material/Checkbox';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import FormControlLabel from '@mui/material/FormControlLabel';
import IconButton from '@mui/material/IconButton';
import Link from '@mui/material/Link';
import Menu from '@mui/material/Menu';
import MenuItem from '@mui/material/MenuItem';
import Stack from '@mui/material/Stack';
import Tab from '@mui/material/Tab';
import Tabs from '@mui/material/Tabs';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import MoreHorizIcon from '@mui/icons-material/MoreHoriz';
import { ConfirmDialog, LoadingRows, PageHeader, Section } from '@kododo-dev/way-shell';
import { useShell } from '../components/shell';
import {
  deleteUser, getUser, impersonate, lockUser, resetTwoFactor, sendConfirmation, unlockUser, updateUser, type UserDetails,
} from '../api/api';
import { useCapabilities } from '../context/Capabilities';
import { useI18n } from '../i18n/I18nContext';
import { fieldErrors } from '../components/errors';
import EventTable from '../components/EventTable';
import { ErrorAlerts, Fact, NoRows, Row, UserAvatar, dateSx, UserTags, pageSx, useLockText } from '../components/parts';
import { fieldName } from '../components/texts';
import AccessTab from './AccessTab';
import SessionsCard from './SessionsCard';
import { PasswordLink } from './UserPanel';
import { usePasswordLink } from './usePasswordLink';
import SaveBar from '../components/SaveBar';

/** Beside the menu button and the actions on a phone. */
const narrowSx = { maxWidth: { xs: 'calc(100vw - 150px)', md: 'none' } };

type Asked = 'impersonate' | 'lock' | 'two-factor' | 'delete' | null;

export default function UserPage() {
  const { api, navigate, wayId, href } = useShell();
  const capabilities = useCapabilities()!;
  const { t, lang } = useI18n();
  const lockText = useLockText();
  const params = useParams();
  const id = params.id!;

  const [details, setDetails] = useState<UserDetails | null>(null);
  const [failed, setFailed] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [asked, setAsked] = useState<Asked>(null);
  const [menu, setMenu] = useState<HTMLElement | null>(null);
  // Under the page, outside of its scrolling, for the bar of the profile's changes.
  const [barHost, setBarHost] = useState<HTMLElement | null>(null);

  // Again after every change, which is an event itself.
  const eventQuery = useMemo(() => ({ userId: id }), [id, details]); // eslint-disable-line react-hooks/exhaustive-deps

  const load = useCallback(async () => {
    try {
      setDetails(await getUser(api, id));
    } catch {
      setFailed(true);
    }
  }, [api, id]);

  useEffect(() => { load(); }, [load]);

  /** Runs a change, then shows the user as saved, or the reasons it failed. */
  const run = async (action: () => Promise<void>, done = t.saved) => {
    setError(null);
    setNotice(null);
    try {
      await action();
      await load();
      setNotice(done);
    } catch (e) {
      setError(e);
    }
  };
  const password = usePasswordLink(details, run);

  if (failed) return <Alert severity="error" sx={{ m: 3 }}>{t.loadError}</Alert>;
  if (!details) return <LoadingRows />;
  const user = details.user;
  const name = user.userName ?? user.email ?? id;

  const lastSeen = details.lastSeenAt
    && t.lastSeenAt(new Date(details.lastSeenAt).toLocaleString(lang, { dateStyle: 'medium', timeStyle: 'short' }));

  const tabs = [
    { id: 'overview', label: t.overview, show: true },
    { id: 'access', label: t.access, show: capabilities.roles || capabilities.groups },
    { id: 'security', label: t.security, show: true },
    { id: 'history', label: t.history, show: capabilities.events },
  ].filter(x => x.show);
  const tab = tabs.find(x => x.id === params.tab)?.id ?? 'overview';
  const openTab = (next: string) => {
    setNotice(null);
    setError(null);
    navigate(wayId, `user/${encodeURIComponent(id)}${next === 'overview' ? '' : `/${next}`}`);
  };

  const more = [
    { label: t.impersonate, run: capabilities.canImpersonate && !user.locked ? () => setAsked('impersonate') : null },
    { label: t.createPasswordLink, run: password.create },
    {
      label: t.sendConfirmation,
      run: capabilities.canEdit && capabilities.accountPages && capabilities.sendEmails && user.email && !user.emailConfirmed
        ? () => run(() => sendConfirmation(api, id), t.emailSent) : null,
    },
    { label: t.lockAccount, run: capabilities.canEdit && capabilities.lockout && !user.locked ? () => setAsked('lock') : null },
    { label: t.deleteAccount, run: capabilities.canEdit ? () => setAsked('delete') : null },
  ].filter(x => x.run);

  return (
    <Box sx={{ display: 'flex', flexDirection: 'column', flex: 1, minHeight: 0 }}>
      <PageHeader
        title={(
          <Box sx={{ display: 'flex', alignItems: 'center', gap: 1.5, flexWrap: { md: 'wrap' }, ...narrowSx }}>
            <UserAvatar name={name} />
            <Box component="span" sx={{ minWidth: 0, overflow: 'hidden', textOverflow: 'ellipsis' }}>{name}</Box>
            <Box component="span" sx={{ display: { xs: 'none', md: 'inline-flex' }, gap: 1 }}><UserTags user={user} /></Box>
          </Box>
        )}
        subtitle={(
          <Box sx={{ overflow: 'hidden', textOverflow: 'ellipsis', ...narrowSx }}>
            <Link href={href(wayId, 'users') ?? undefined} onClick={e => { e.preventDefault(); navigate(wayId, 'users'); }}>{t.accounts}</Link>
            {user.email && user.email !== name ? `, ${user.email}` : ''}
            {details.lastSeenAt && <Box component="span" data-testid="last-seen" sx={{ display: { xs: 'none', md: 'inline' } }}>{`, ${lastSeen!.charAt(0).toLowerCase()}${lastSeen!.slice(1)}`}</Box>}
          </Box>
        )}
      >
        {capabilities.canEdit && user.locked && <Button variant="outlined" color="inherit" sx={{ display: { xs: 'none', md: 'inline-flex' } }} onClick={() => run(() => unlockUser(api, id), t.unlocked)}>{t.unlock}</Button>}
        {password.start && <Button variant="outlined" color="inherit" sx={{ display: { xs: 'none', md: 'inline-flex' } }} onClick={password.start}>{password.label}</Button>}
        {more.length > 0 && <IconButton aria-label={t.more} aria-haspopup="menu" onClick={e => setMenu(e.currentTarget)}><MoreHorizIcon /></IconButton>}
        <Menu anchorEl={menu} open={!!menu} onClose={() => setMenu(null)}>
          {capabilities.canEdit && user.locked && <MenuItem sx={{ display: { md: 'none' } }} onClick={() => { setMenu(null); run(() => unlockUser(api, id), t.unlocked); }}>{t.unlock}</MenuItem>}
          {password.start && <MenuItem sx={{ display: { md: 'none' } }} onClick={() => { setMenu(null); password.start!(); }}>{password.label}</MenuItem>}
          {more.map(x => <MenuItem key={x.label} onClick={() => { setMenu(null); x.run!(); }}>{x.label}</MenuItem>)}
        </Menu>
      </PageHeader>
      <Box sx={{ display: { xs: 'flex', md: 'none' }, flexWrap: 'wrap', alignItems: 'center', gap: 1, px: 2, pb: 1, '&:empty': { display: 'none' } }}>
        <UserTags user={user} />
        {lastSeen && <Typography color="textSecondary" sx={{ fontSize: '0.8125rem' }}>{lastSeen}</Typography>}
      </Box>

      <Tabs
        value={tab}
        onChange={(_, v) => openTab(v)}
        variant="scrollable"
        allowScrollButtonsMobile
        sx={{ flexShrink: 0, mx: { xs: 2, md: 3.5 }, mb: 2, borderBottom: 1, borderColor: 'divider' }}
      >
        {tabs.map(x => <Tab key={x.id} value={x.id} label={x.label} sx={{ textTransform: 'none' }} />)}
      </Tabs>

      <Box sx={pageSx}>
        <Stack spacing={2} sx={{ maxWidth: tab === 'history' ? 1100 : 820 }}>
          {notice && <Alert severity="success" onClose={() => setNotice(null)}>{notice}</Alert>}
          <ErrorAlerts error={error} />
          {password.link && <PasswordLink link={password.link} />}

          {tab === 'overview' && (
            <>
              <ProfileCard details={details} error={error} barHost={barHost} onSave={values => run(() => updateUser(api, { id, ...values }))} />
              {(details.fields.length > 0 || details.claims.length > 0) && (
                <Section title={t.details}>
                  <Box component="dl" sx={{ display: 'grid', gridTemplateColumns: { sm: '1fr 1fr' }, gap: 2, m: 0 }}>
                    {details.fields.map(f => <Fact key={f.name} name={fieldName(t, f)}>{f.value || t.none}</Fact>)}
                    {details.claims.map((c, i) => <Fact key={`${c.type} ${i}`} name={c.type}>{c.value}</Fact>)}
                  </Box>
                </Section>
              )}
            </>
          )}

          {tab === 'access' && <AccessTab details={details} run={run} />}

          {tab === 'security' && (
            <>
              <Section title={t.signingIn} flush>
                {capabilities.lockout && (
                  <Row
                    title={<span data-testid="lock-state">{user.locked ? lockText(user) : t.notLocked}</span>}
                    text={[t.failedAttempts(details.accessFailedCount), details.lockoutEnabled ? null : t.lockoutDisabled].filter(Boolean).join('. ')}
                  >
                    {capabilities.canEdit && (user.locked
                      ? <Button variant="outlined" color="inherit" onClick={() => run(() => unlockUser(api, id), t.unlocked)}>{t.unlock}</Button>
                      : <Button variant="outlined" color="inherit" onClick={() => setAsked('lock')}>{t.lock}</Button>)}
                  </Row>
                )}
                {capabilities.passwords && <Row title={t.password} text={details.hasPassword ? t.hasPassword : t.noPassword} />}
                {capabilities.twoFactor && (
                  <Row title={t.secondFactor} text={user.twoFactorEnabled ? t.on : t.off}>
                    {capabilities.canEdit && user.twoFactorEnabled && (
                      <Button variant="outlined" color="inherit" onClick={() => setAsked('two-factor')}>{t.turnOff}</Button>
                    )}
                  </Row>
                )}
                {capabilities.logins && (
                  <Row
                    title={t.externalLogins}
                    text={details.logins.length > 0 ? details.logins.map(l => l.displayName ?? l.provider).join(', ') : t.none}
                  />
                )}
              </Section>
              <SessionsCard details={details} run={run} />
            </>
          )}

          {tab === 'history' && <Section flush><EventTable query={eventQuery} pageSize={25} /></Section>}
          {tab === 'history' && !capabilities.events && <NoRows>{t.noEventsSupport}</NoRows>}
        </Stack>
      </Box>
      <Box ref={setBarHost} sx={{ flexShrink: 0, '&:empty': { display: 'none' } }} />

      {asked === 'impersonate' && (
        <ImpersonateDialog
          name={name}
          onClose={() => setAsked(null)}
          onStart={async reason => {
            setAsked(null);
            setError(null);
            try {
              window.location.assign((await impersonate(api, id, reason, window.location.pathname + window.location.search + window.location.hash)).url);
            } catch (e) {
              setError(e);
            }
          }}
        />
      )}
      {asked === 'lock' && (
        <LockDialog
          name={name}
          onClose={() => setAsked(null)}
          onLock={until => { setAsked(null); run(() => lockUser(api, id, until), t.lockedNow); }}
        />
      )}
      <ConfirmDialog
        open={asked === 'two-factor'}
        title={t.resetTwoFactorConfirm(name)}
        confirm={t.turnOff}
        danger
        onClose={() => setAsked(null)}
        onConfirm={() => { setAsked(null); run(() => resetTwoFactor(api, id)); }}
      >
        {t.resetTwoFactorText}
      </ConfirmDialog>
      {asked === 'delete' && (
        <DeleteDialog
          name={name}
          onClose={() => setAsked(null)}
          onDelete={async () => {
            setAsked(null);
            try {
              await deleteUser(api, id);
              navigate(wayId, 'users');
            } catch (e) {
              setError(e);
            }
          }}
        />
      )}
    </Box>
  );
}

interface ProfileValues { userName: string; email: string; emailConfirmed: boolean; phoneNumber: string }

interface ProfileCardProps {
  details: UserDetails;
  error: unknown;
  barHost: HTMLElement | null;
  onSave: (v: ProfileValues) => Promise<void>;
}

function ProfileCard({ details, error, barHost, onSave }: ProfileCardProps) {
  const capabilities = useCapabilities()!;
  const { t } = useI18n();
  const initial = (): ProfileValues => ({
    userName: details.user.userName ?? '',
    email: details.user.email ?? '',
    emailConfirmed: details.user.emailConfirmed,
    phoneNumber: details.phoneNumber ?? '',
  });
  const [values, setValues] = useState(initial);
  useEffect(() => setValues(initial()), [details]); // eslint-disable-line react-hooks/exhaustive-deps

  const [saving, setSaving] = useState(false);

  const set = (patch: Partial<ProfileValues>) => setValues(v => ({ ...v, ...patch }));
  const start = initial();
  const changes = (Object.keys(values) as (keyof ProfileValues)[]).filter(k => values[k] !== start[k]).length;
  const save = async () => {
    setSaving(true);
    try {
      await onSave(values);
    } finally {
      setSaving(false);
    }
  };

  return (
    <Section title={t.profile}>
      <Stack spacing={2} sx={{ maxWidth: 420 }}>
        <TextField
          disabled={!capabilities.canEdit}
          label={t.userName}
          value={values.userName}
          onChange={e => set({ userName: e.target.value })}
          error={!!fieldErrors(error, 'userName')}
          helperText={fieldErrors(error, 'userName')}
        />
        {capabilities.email && (
          <>
            <TextField
              disabled={!capabilities.canEdit}
              label={t.email}
              value={values.email}
              onChange={e => set({ email: e.target.value })}
              error={!!fieldErrors(error, 'email')}
              helperText={fieldErrors(error, 'email')}
            />
            <FormControlLabel
              control={<Checkbox disabled={!capabilities.canEdit} checked={values.emailConfirmed} onChange={e => set({ emailConfirmed: e.target.checked })} />}
              label={t.emailConfirmed}
            />
          </>
        )}
        {capabilities.phone && (
          <TextField disabled={!capabilities.canEdit} label={t.phoneNumber} value={values.phoneNumber} onChange={e => set({ phoneNumber: e.target.value })} />
        )}
      </Stack>
      {capabilities.canEdit && barHost && createPortal(
        <SaveBar
          changes={changes}
          saving={saving}
          canSave={!!values.userName.trim()}
          onDiscard={() => setValues(start)}
          onSave={() => void save()}
        />,
        barHost,
      )}
    </Section>
  );
}

function ImpersonateDialog({ name, onStart, onClose }: { name: string; onStart: (reason: string) => void; onClose: () => void }) {
  const capabilities = useCapabilities()!;
  const { t } = useI18n();
  const [reason, setReason] = useState('');
  return (
    <Dialog open onClose={onClose} fullWidth maxWidth="xs">
      <form onSubmit={e => { e.preventDefault(); onStart(reason); }}>
        <DialogTitle>{t.impersonateConfirm(name)}</DialogTitle>
        <DialogContent>
          <Typography color="textSecondary" sx={{ mb: 2, fontSize: '0.9rem' }}>
            {capabilities.tellsImpersonated ? t.impersonateTextMail : t.impersonateText}
          </Typography>
          <TextField
            fullWidth
            autoFocus
            label={t.reason}
            placeholder={t.reasonExample}
            value={reason}
            onChange={e => setReason(e.target.value)}
            slotProps={{ htmlInput: { maxLength: 500 } }}
          />
        </DialogContent>
        <DialogActions sx={{ px: 3, pb: 2.5 }}>
          <Button variant="outlined" color="inherit" onClick={onClose}>{t.cancel}</Button>
          <Button type="submit" variant="contained" disabled={!reason.trim()}>{t.enter}</Button>
        </DialogActions>
      </form>
    </Dialog>
  );
}

function LockDialog({ name, onLock, onClose }: { name: string; onLock: (until: string | null) => void; onClose: () => void }) {
  const { t } = useI18n();
  const [until, setUntil] = useState('');
  return (
    <Dialog open onClose={onClose} fullWidth maxWidth="xs">
      <DialogTitle>{t.lockConfirm(name)}</DialogTitle>
      <DialogContent>
        <Typography color="textSecondary" sx={{ mb: 2, fontSize: '0.9rem' }}>{t.lockText}</Typography>
        <TextField
          fullWidth
          type="datetime-local"
          sx={dateSx}
          label={t.lockUntil}
          value={until}
          onChange={e => setUntil(e.target.value)}
          slotProps={{ inputLabel: { shrink: true } }}
          helperText={until ? undefined : t.lockForever}
        />
      </DialogContent>
      <DialogActions sx={{ px: 3, pb: 2.5 }}>
        <Button variant="outlined" color="inherit" onClick={onClose}>{t.cancel}</Button>
        <Button
          variant="contained"
          color="error"
          data-testid="lock"
          onClick={() => onLock(until ? new Date(until).toISOString() : null)}
        >
          {t.lock}
        </Button>
      </DialogActions>
    </Dialog>
  );
}

function DeleteDialog({ name, onDelete, onClose }: { name: string; onDelete: () => void; onClose: () => void }) {
  const { t } = useI18n();
  const [typed, setTyped] = useState('');
  return (
    <ConfirmDialog
      open
      title={t.deleteUserConfirm(name)}
      confirm={t.deleteAccount}
      danger
      disabled={typed.trim() !== name}
      onConfirm={onDelete}
      onClose={onClose}
    >
      <Typography color="textSecondary" sx={{ mb: 2, fontSize: '0.9rem' }}>{t.deleteUserText}</Typography>
      <TextField fullWidth autoFocus label={t.typeToConfirm(name)} value={typed} onChange={e => setTyped(e.target.value)} />
    </ConfirmDialog>
  );
}
