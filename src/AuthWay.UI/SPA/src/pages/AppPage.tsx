import { useCallback, useEffect, useState } from 'react';
import { useParams } from 'react-router-dom';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Checkbox from '@mui/material/Checkbox';
import FormControlLabel from '@mui/material/FormControlLabel';
import FormGroup from '@mui/material/FormGroup';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import Link from '@mui/material/Link';
import MenuItem from '@mui/material/MenuItem';
import Stack from '@mui/material/Stack';
import Switch from '@mui/material/Switch';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { ConfirmDialog, LoadingRows, PageHeader, Section, StatusTag } from '@kododo-dev/way-shell';
import {
  createAppSecret, deleteApp, deleteAppSecret, getApp, getAppUsers, revokeAppUser, revokeAppUsers, saveApp, setAppEnabled, setAppRoles,
  type AppDetails, type AppSettings, type AppUser,
} from '../api/apps';
import { getPermissions, getRoles, type RoleSummary } from '../api/api';
import { ErrorAlerts, NoRows, Pager, Row, UserAvatar, pageSx } from '../components/parts';
import { useShell } from '../components/shell';
import { useCapabilities } from '../context/Capabilities';
import { useI18n } from '../i18n/I18nContext';
import { AppTags, SecretDialog } from './appParts';

const pageSize = 25;
type Ask = 'off' | 'delete' | 'all' | 'address' | 'secret' | null;

export default function AppPage() {
  const id = useParams().id!;
  // Another application, another state.
  return <AppView key={id} id={id} />;
}

function AppView({ id }: { id: string }) {
  const { api, navigate, wayId, href } = useShell();
  const capabilities = useCapabilities()!;
  const { t, lang } = useI18n();
  const [details, setDetails] = useState<AppDetails | null>(null);
  const [settings, setSettings] = useState<AppSettings | null>(null);
  const [users, setUsers] = useState<{ items: AppUser[]; total: number } | null>(null);
  const [page, setPage] = useState(0);
  const [error, setError] = useState<unknown>(null);
  const [saved, setSaved] = useState(false);
  const [ask, setAsk] = useState<Ask>(null);
  const [deleting, setDeleting] = useState<string | null>(null);
  const [secret, setSecret] = useState<string | null>(null);
  const [now] = useState(() => Date.now());
  const [roles, setRoles] = useState<RoleSummary[]>([]);
  const [chosenRoles, setChosenRoles] = useState<string[] | null>(null);
  // Roles with all permissions are not for applications.
  const [allRoles, setAllRoles] = useState<string[]>([]);
  useEffect(() => { if (capabilities.roles) getRoles(api).then(setRoles, () => setRoles([])); }, [api, capabilities.roles]);
  useEffect(() => {
    if (capabilities.permissions) getPermissions(api).then(m => setAllRoles(m.roles.filter(r => r.all).map(r => r.name)), () => setAllRoles([]));
  }, [api, capabilities.permissions]);

  const load = useCallback(() => getApp(api, id).then(d => {
    setDetails(d);
    setSettings(d.settings);
  }), [api, id]);
  const loadUsers = useCallback(() => getAppUsers(api, id, page + 1, pageSize).then(setUsers), [api, id, page]);
  useEffect(() => { load().catch(setError); }, [load]);
  useEffect(() => { loadUsers().catch(setError); }, [loadUsers]);

  const run = async (action: () => Promise<unknown>) => {
    setError(null);
    setSaved(false);
    setAsk(null);
    setDeleting(null);
    try {
      await action();
      return true;
    } catch (e) {
      setError(e);
      return false;
    }
  };

  const back = <Link href={href(wayId, 'apps') ?? undefined} onClick={e => { e.preventDefault(); navigate(wayId, 'apps'); }}>{t.connectedApps}</Link>;
  if (!details || !settings) {
    return (
      <Box sx={{ display: 'flex', flexDirection: 'column', flex: 1, minHeight: 0 }}>
        <PageHeader title={t.connectedApps} subtitle={back} />
        <Box sx={pageSx}><ErrorAlerts error={error} />{!error && <LoadingRows />}</Box>
      </Box>
    );
  }

  const { app } = details;
  const machine = app.kind === 'machine';
  const fixed = app.fromCode || !capabilities.canEdit;
  const date = (d: string) => new Date(d).toLocaleDateString(lang, { dateStyle: 'long' });
  const set = (patch: Partial<AppSettings>) => { setSaved(false); setSettings({ ...settings, ...patch }); };
  const changed = JSON.stringify(settings) !== JSON.stringify(details.settings);
  // Those it has already may be gone from the list.
  const lost = settings.scopes.filter(s => !details.scopeChoices.some(c => c.name === s)).map(name => ({ name, api: null, description: null }));
  const toggleScope = (name: string, on: boolean) =>
    set({ scopes: on ? [...settings.scopes, name] : settings.scopes.filter(s => s !== name) });
  const saveAll = () => run(async () => {
    await saveApp(api, id, settings);
    await load();
    setSaved(true);
  });

  const toggle = (title: string, text: string, checked: boolean, onChange: (on: boolean) => void, disabled = false) => (
    <Row key={title + text} title={title} text={text}>
      <Switch checked={checked} disabled={fixed || disabled} onChange={e => onChange(e.target.checked)} slotProps={{ input: { 'aria-label': title } }} />
    </Row>
  );
  const address = (uri: string, kind: string, remove: () => void, last: boolean) => (
    <Row key={kind + uri} title={uri} text={kind}>
      {!fixed && <Button variant="outlined" color="inherit" disabled={last} aria-label={`${t.delete}: ${uri}`} onClick={remove}>{t.delete}</Button>}
    </Row>
  );

  // In the header, and under it when narrow.
  const actions = (
    <>
      {capabilities.canEdit && (app.disabled
        ? <Button variant="outlined" color="inherit" onClick={() => run(async () => { await setAppEnabled(api, id, true); await load(); })}>{t.turnOnApp}</Button>
        : <Button variant="outlined" color="inherit" onClick={() => setAsk('off')}>{t.turnOffApp}</Button>)}
      {!fixed && <Button variant="outlined" color="error" onClick={() => setAsk('delete')}>{t.delete}</Button>}
    </>
  );

  return (
    <Box sx={{ display: 'flex', flexDirection: 'column', flex: 1, minHeight: 0 }}>
      <PageHeader title={app.name} subtitle={<Box sx={{ overflow: 'hidden', textOverflow: 'ellipsis' }}>{back}<Box component="span" sx={{ display: { xs: 'none', sm: 'inline' } }}>{`, ${t.appKinds[app.kind].toLowerCase()}, ${app.disabled ? t.disabledApp.toLowerCase() : t.working}`}</Box></Box>}>
        <Box sx={{ display: { xs: 'none', md: 'flex' }, gap: 1 }}>{actions}</Box>
        {!fixed && <Button variant="contained" disabled={!changed || !settings.name.trim()} onClick={saveAll}>{t.save}</Button>}
      </PageHeader>
      <Box sx={pageSx}>
        <Stack spacing={2} sx={{ maxWidth: 860 }}>
          <ErrorAlerts error={error} onClose={() => setError(null)} />
          {saved && <Alert severity="success" onClose={() => setSaved(false)}>{t.saved}</Alert>}
          {app.fromCode && <Alert severity="info">{t.inCodeText}</Alert>}
          <Box sx={{ display: { xs: 'flex', md: 'none' }, gap: 1, '&:empty': { display: 'none' } }}>{actions}</Box>
          <Box sx={{ display: 'flex', gap: 1, flexWrap: 'wrap', '&:empty': { display: 'none' } }}><AppTags app={{ ...app, fromCode: false }} /></Box>

          <Section title={t.basics}>
            <Stack spacing={2} sx={{ maxWidth: 480 }}>
              <TextField label={t.name} value={settings.name} disabled={fixed} onChange={e => set({ name: e.target.value })} helperText={t.appNameText} />
              <TextField label={t.clientId} value={app.clientId} disabled helperText={t.cannotChange} />
            </Stack>
          </Section>

          {!machine && (
            <Section title={t.addresses} flush actions={!fixed && <Button variant="outlined" color="inherit" onClick={() => setAsk('address')}>{t.addAddress}</Button>}>
              {settings.redirectUris.map(u => address(
                u, t.afterSignIn, () => set({ redirectUris: settings.redirectUris.filter(x => x !== u) }), settings.redirectUris.length === 1,
              ))}
              {settings.postLogoutRedirectUris.map(u => address(
                u, t.afterSignOut, () => set({ postLogoutRedirectUris: settings.postLogoutRedirectUris.filter(x => x !== u) }), false,
              ))}
              {settings.backChannelLogoutUri && address(settings.backChannelLogoutUri, t.tellSignOut, () => set({ backChannelLogoutUri: null }), false)}
            </Section>
          )}

          <Section title={t.whatAppGets} flush>
            {!machine && toggle(t.identity, t.identityText, true, () => undefined, true)}
            {[...details.scopeChoices, ...lost]
              // A program has no person, so nothing about one.
              .filter(s => !machine || s.api || settings.scopes.includes(s.name))
              .map(s => toggle(
                s.api ? s.description ?? s.name : t.scopeNames[s.name] ?? s.name,
                s.api ? `${s.api}, ${s.name}` : t.scopeTexts[s.name] ?? '',
                settings.scopes.includes(s.name),
                on => toggleScope(s.name, on),
              ))}
            {!machine && toggle(t.offline, t.offlineText, settings.allowRefreshTokens, on => set({ allowRefreshTokens: on }))}
            {machine && !details.scopeChoices.some(s => s.api) && <NoRows>{t.none}</NoRows>}
          </Section>

          {machine && capabilities.roles && (
            <Section title={t.roles}>
              <Typography variant="body2" color="textSecondary" sx={{ mb: 1 }}>{app.fromCode ? t.appRolesInCode : t.appRolesHint}</Typography>
              <FormGroup row data-testid="app-roles">
                {roles.map(r => {
                  const current = chosenRoles ?? app.roles;
                  return (
                    <FormControlLabel
                      key={r.id}
                      label={allRoles.includes(r.name) ? t.roleWithAll(r.name) : r.name}
                      control={(
                        <Checkbox
                          checked={current.includes(r.name)}
                          disabled={fixed || (allRoles.includes(r.name) && !current.includes(r.name))}
                          onChange={() => setChosenRoles(current.includes(r.name) ? current.filter(x => x !== r.name) : [...current, r.name])}
                        />
                      )}
                    />
                  );
                })}
              </FormGroup>
              {!fixed && <Button
                sx={{ mt: 1 }}
                variant="outlined"
                color="inherit"
                disabled={!chosenRoles || [...chosenRoles].sort().join(',') === [...app.roles].sort().join(',')}
                onClick={() => run(async () => { await setAppRoles(api, id, chosenRoles!); await load(); setChosenRoles(null); setSaved(true); })}
              >
                {t.saveRoles}
              </Button>}
            </Section>
          )}

          {!machine && (
            <Section title={t.consent} flush>
              {toggle(
                t.askConsent, details.canAskConsent ? t.askConsentText : t.askConsentNone, settings.requireConsent,
                on => set({ requireConsent: on }), !details.canAskConsent && !settings.requireConsent,
              )}
            </Section>
          )}

          {app.kind !== 'public' && !app.fromCode && (
            <Section title={t.secrets} flush actions={!fixed && <Button variant="outlined" color="inherit" onClick={() => setAsk('secret')}>{t.newSecret}</Button>}>
              <Box data-testid="secrets">
                {details.secrets.map(s => {
                  const over = new Date(s.expiresAt).getTime() <= now;
                  return (
                    <Row key={s.id} title={t.createdOn(date(s.createdAt))} text={over ? t.expiredOn(date(s.expiresAt)) : t.expiresOn(date(s.expiresAt))}>
                      {over && <StatusTag level="error">{t.expired}</StatusTag>}
                      {!fixed && <Button variant="outlined" color="error" onClick={() => setDeleting(s.id)}>{t.delete}</Button>}
                    </Row>
                  );
                })}
                {details.secrets.length === 0 && <NoRows>{t.noSecrets}</NoRows>}
              </Box>
            </Section>
          )}

          {!machine && (
            <Section
              title={t.whoHasAccess}
              flush
              actions={capabilities.canEdit && !!users?.total && <Button variant="outlined" color="error" onClick={() => setAsk('all')}>{t.revokeAll}</Button>}
            >
              <Box data-testid="app-users">
                {users?.items.map(u => (
                  <Row
                    key={u.userId}
                    avatar={<UserAvatar name={u.name ?? '?'} />}
                    title={u.name
                      ? <Link href={href(wayId, `user/${u.userId}`) ?? undefined} onClick={e => { e.preventDefault(); navigate(wayId, `user/${u.userId}`); }}>{u.name}</Link>
                      : t.deletedUser(u.userId)}
                    text={[u.allowedAt && t.allowedOn(date(u.allowedAt)), u.lastUsedAt && t.lastUsed(new Date(u.lastUsedAt).toLocaleString(lang, { dateStyle: 'medium', timeStyle: 'short' }))].filter(Boolean).join('. ')}
                  >
                    {capabilities.canEdit && (
                      <Button
                        variant="outlined"
                        color="inherit"
                        aria-label={t.revokeFrom(u.name ?? u.userId)}
                        onClick={() => run(async () => {
                          await revokeAppUser(api, id, u.userId);
                          // The last one of a page: the page before it is the last one now.
                          if (users?.items.length === 1 && page > 0) setPage(page - 1);
                          else await loadUsers();
                        })}
                      >
                        {t.revoke}
                      </Button>
                    )}
                  </Row>
                ))}
                {users?.total === 0 && <NoRows>{t.nobodyHasAccess}</NoRows>}
              </Box>
              {users && <Pager total={users.total} page={page} pageSize={pageSize} onPage={setPage} />}
            </Section>
          )}
        </Stack>
      </Box>

      {ask === 'address' && (
        <AddressDialog
          onClose={() => setAsk(null)}
          onAdd={(uri, what) => {
            setAsk(null);
            if (what === 'tell') {
              set({ backChannelLogoutUri: uri });
              return;
            }
            const out = what === 'out';
            const list = out ? settings.postLogoutRedirectUris : settings.redirectUris;
            if (!list.includes(uri)) set(out ? { postLogoutRedirectUris: [...list, uri] } : { redirectUris: [...list, uri] });
          }}
        />
      )}
      {ask === 'secret' && (
        <NewSecretDialog
          onClose={() => setAsk(null)}
          onCreate={months => run(async () => {
            setSecret((await createAppSecret(api, id, months)).secret);
            // Only the secrets: what is being changed stays.
            setDetails({ ...details, secrets: (await getApp(api, id)).secrets });
          })}
        />
      )}
      {secret && <SecretDialog name={app.name} clientId={app.clientId} secret={secret} onClose={() => setSecret(null)} />}
      <ConfirmDialog
        open={ask === 'off'}
        danger
        title={t.turnOffAppConfirm(app.name)}
        confirm={t.turnOffApp}
        onClose={() => setAsk(null)}
        onConfirm={() => run(async () => { await setAppEnabled(api, id, false); await load(); await loadUsers(); })}
      >
        {t.turnOffAppText}
      </ConfirmDialog>
      <ConfirmDialog
        open={ask === 'delete'}
        danger
        title={t.deleteAppConfirm(app.name)}
        confirm={t.delete}
        onClose={() => setAsk(null)}
        onConfirm={() => run(async () => { await deleteApp(api, id); navigate(wayId, 'apps'); })}
      >
        {t.deleteAppText}
      </ConfirmDialog>
      <ConfirmDialog
        open={ask === 'all'}
        danger
        title={t.revokeAllConfirm}
        confirm={t.revokeAll}
        onClose={() => setAsk(null)}
        onConfirm={() => run(async () => { await revokeAppUsers(api, id); setPage(0); await loadUsers(); })}
      >
        {t.revokeAllText}
      </ConfirmDialog>
      <ConfirmDialog
        open={!!deleting}
        danger
        title={t.deleteSecretConfirm}
        confirm={t.delete}
        onClose={() => setDeleting(null)}
        onConfirm={() => run(async () => {
          await deleteAppSecret(api, id, deleting!);
          setDetails({ ...details, secrets: details.secrets.filter(s => s.id !== deleting) });
        })}
      >
        {t.deleteSecretText}
      </ConfirmDialog>
    </Box>
  );
}

function AddressDialog({ onClose, onAdd }: { onClose: () => void; onAdd: (uri: string, what: 'in' | 'out' | 'tell') => void }) {
  const { t } = useI18n();
  const [uri, setUri] = useState('');
  const [what, setWhat] = useState<'in' | 'out' | 'tell'>('in');
  return (
    <Dialog open onClose={onClose} fullWidth maxWidth="sm">
      <form onSubmit={e => { e.preventDefault(); onAdd(uri.trim(), what); }}>
        <DialogTitle>{t.addAddress}</DialogTitle>
        <DialogContent>
          <Stack spacing={2} sx={{ pt: 1 }}>
            <TextField autoFocus label={t.address} placeholder="https://" value={uri} onChange={e => setUri(e.target.value)} />
            <TextField select label={t.whatIsIt} value={what} onChange={e => setWhat(e.target.value as 'in' | 'out' | 'tell')} helperText={what === 'tell' ? t.tellSignOutText : undefined}>
              <MenuItem value="in">{t.afterSignIn}</MenuItem>
              <MenuItem value="out">{t.afterSignOut}</MenuItem>
              <MenuItem value="tell">{t.tellSignOut}</MenuItem>
            </TextField>
          </Stack>
        </DialogContent>
        <DialogActions sx={{ px: 3, pb: 2.5 }}>
          <Button variant="outlined" color="inherit" onClick={onClose}>{t.cancel}</Button>
          <Button type="submit" variant="contained" disabled={!uri.trim()}>{t.add}</Button>
        </DialogActions>
      </form>
    </Dialog>
  );
}

function NewSecretDialog({ onClose, onCreate }: { onClose: () => void; onCreate: (months: number) => void }) {
  const { t } = useI18n();
  const [months, setMonths] = useState(12);
  return (
    <Dialog open onClose={onClose} fullWidth maxWidth="xs">
      <DialogTitle>{t.newSecret}</DialogTitle>
      <DialogContent>
        <Stack spacing={2} sx={{ pt: 1 }}>
          <Typography color="textSecondary" sx={{ fontSize: '0.9rem' }}>{t.newSecretText}</Typography>
          <TextField select label={t.validFor} value={months} onChange={e => setMonths(Number(e.target.value))}>
            {[3, 12, 24].map(m => <MenuItem key={m} value={m}>{t.months(m)}</MenuItem>)}
          </TextField>
        </Stack>
      </DialogContent>
      <DialogActions sx={{ px: 3, pb: 2.5 }}>
        <Button variant="outlined" color="inherit" onClick={onClose}>{t.cancel}</Button>
        <Button variant="contained" onClick={() => onCreate(months)}>{t.create}</Button>
      </DialogActions>
    </Dialog>
  );
}
