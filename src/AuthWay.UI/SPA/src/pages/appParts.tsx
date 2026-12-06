import { useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import FormControlLabel from '@mui/material/FormControlLabel';
import Radio from '@mui/material/Radio';
import RadioGroup from '@mui/material/RadioGroup';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { StatusTag } from '@kododo-dev/way-shell';
import { createApp, type AppKind, type AppSummary } from '../api/apps';
import { fieldErrors, messagesOf } from '../components/errors';
import { useShell } from '../components/shell';
import { useI18n } from '../i18n/I18nContext';

const day = 24 * 60 * 60 * 1000;

/** Only what needs attention. */
export function AppTags({ app }: { app: AppSummary }) {
  const { t } = useI18n();
  const [now] = useState(() => Date.now());
  const days = app.secretExpiresAt ? Math.ceil((new Date(app.secretExpiresAt).getTime() - now) / day) : null;
  return (
    <>
      {app.fromCode && <StatusTag>{t.inCode}</StatusTag>}
      {app.disabled && <StatusTag level="error">{t.disabledApp}</StatusTag>}
      {days !== null && days <= 0 && <StatusTag level="error">{t.secretExpired}</StatusTag>}
      {days !== null && days > 0 && days <= 14 && <StatusTag level="warning">{t.secretExpiresIn(days)}</StatusTag>}
    </>
  );
}

const slug = (name: string) => name.normalize('NFD').replace(/[̀-ͯ]/g, '').replace(/ł/g, 'l').replace(/Ł/g, 'L')
  .toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '').slice(0, 100);

export function NewAppDialog({ onClose, onCreated }: { onClose: () => void; onCreated: (id: string) => void }) {
  const { api } = useShell();
  const { t } = useI18n();
  const [name, setName] = useState('');
  const [typedId, setTypedId] = useState<string | null>(null);
  const [kind, setKind] = useState<AppKind>('web');
  const [uri, setUri] = useState('');
  const [error, setError] = useState<unknown>(null);
  const [saving, setSaving] = useState(false);
  const [created, setCreated] = useState<{ id: string; secret: string } | null>(null);
  const clientId = typedId ?? slug(name);

  const submit = async () => {
    setError(null);
    setSaving(true);
    try {
      const result = await createApp(api, { clientId, name, kind, redirectUri: uri });
      if (result.secret) setCreated({ id: result.id, secret: result.secret });
      else onCreated(result.id);
    } catch (e) {
      setError(e);
    }
    setSaving(false);
  };

  if (created) return <SecretDialog name={name} clientId={clientId} secret={created.secret} onClose={() => onCreated(created.id)} />;

  const general = !!error && !['name', 'clientId', 'redirectUri'].some(f => fieldErrors(error, f));
  return (
    <Dialog open onClose={onClose} fullWidth maxWidth="sm" data-testid="new-app">
      <form onSubmit={e => { e.preventDefault(); submit(); }}>
        <DialogTitle>{t.newApp}</DialogTitle>
        <DialogContent>
          <Stack spacing={2} sx={{ pt: 1 }}>
            {general && <Alert severity="error">{messagesOf(error, t.loadError).join(' ')}</Alert>}
            <TextField
              autoFocus
              label={t.name}
              value={name}
              onChange={e => setName(e.target.value)}
              error={!!fieldErrors(error, 'name')}
              helperText={fieldErrors(error, 'name') ?? t.appNameText}
            />
            <TextField
              label={t.clientId}
              value={clientId}
              onChange={e => setTypedId(e.target.value)}
              error={!!fieldErrors(error, 'clientId')}
              helperText={fieldErrors(error, 'clientId') ?? t.clientIdText}
            />
            <Box component="fieldset" sx={{ border: 0, p: 0, m: 0, minWidth: 0 }}>
              <Typography component="legend" sx={{ fontSize: '0.875rem', fontWeight: 500, mb: 1 }}>{t.whatIsIt}</Typography>
              <RadioGroup value={kind} onChange={(_, v) => setKind(v as AppKind)}>
                {(['web', 'public', 'machine'] as const).map(k => (
                  <FormControlLabel
                    key={k}
                    value={k}
                    control={<Radio />}
                    label={(
                      <>
                        <Typography sx={{ fontSize: '0.9rem', fontWeight: 500 }}>{t.appKindNames[k]}</Typography>
                        <Typography color="textSecondary" sx={{ fontSize: '0.8125rem' }}>{t.appKindTexts[k]}</Typography>
                      </>
                    )}
                    sx={{
                      mx: 0, mb: 1, py: 0.5, pr: 1.5, border: 1, borderRadius: 1,
                      borderColor: kind === k ? 'primary.main' : 'divider', bgcolor: kind === k ? 'action.selected' : undefined,
                    }}
                  />
                ))}
              </RadioGroup>
            </Box>
            {kind !== 'machine' && (
              <TextField
                label={t.redirectUri}
                value={uri}
                onChange={e => setUri(e.target.value)}
                placeholder="https://"
                error={!!fieldErrors(error, 'redirectUri')}
                helperText={fieldErrors(error, 'redirectUri')}
              />
            )}
          </Stack>
        </DialogContent>
        <DialogActions sx={{ px: 3, pb: 2.5 }}>
          <Button variant="outlined" color="inherit" onClick={onClose}>{t.cancel}</Button>
          <Button type="submit" variant="contained" disabled={saving || !name.trim() || !clientId || (kind !== 'machine' && !uri.trim())}>{t.add}</Button>
        </DialogActions>
      </form>
    </Dialog>
  );
}

/** Closes only with its button: the secret is not shown again. */
export function SecretDialog({ name, clientId, secret, onClose }: { name: string; clientId: string; secret: string; onClose: () => void }) {
  const { t } = useI18n();
  const [state, setState] = useState<'copied' | 'failed' | null>(null);
  const copy = () => {
    const copying = navigator.clipboard?.writeText(secret) ?? Promise.reject(new Error());
    copying.then(() => setState('copied'), () => setState('failed'));
  };

  const codeSx = {
    display: 'block', px: 1.75, py: 1.5, borderRadius: 1, border: 1, borderColor: 'divider', bgcolor: 'action.hover',
    fontFamily: "'IBM Plex Mono', Consolas, monospace", fontSize: '0.8125rem', overflowWrap: 'anywhere', flex: 1, minWidth: 0,
  } as const;
  return (
    <Dialog open fullWidth maxWidth="sm" data-testid="secret">
      <DialogTitle>{t.copySecretOf(name)}</DialogTitle>
      <DialogContent>
        <Stack spacing={2}>
          <Alert severity="warning">{t.shownOnce}</Alert>
          <Box>
            <Typography color="textSecondary" sx={{ fontSize: '0.8125rem', mb: 0.5 }}>{t.clientId}</Typography>
            <Box component="code" sx={codeSx}>{clientId}</Box>
          </Box>
          <Box>
            <Typography color="textSecondary" sx={{ fontSize: '0.8125rem', mb: 0.5 }}>{t.secret}</Typography>
            <Box sx={{ display: 'flex', alignItems: 'center', gap: 1.5 }}>
              <Box component="code" data-testid="secret-text" sx={codeSx}>{secret}</Box>
              <Button variant="outlined" color="inherit" onClick={copy}>{state === 'copied' ? t.copied : t.copy}</Button>
            </Box>
          </Box>
          {state === 'failed' && <Alert severity="info">{t.copyFailed}</Alert>}
        </Stack>
      </DialogContent>
      <DialogActions sx={{ px: 3, pb: 2.5 }}><Button variant="contained" onClick={onClose}>{t.haveCopied}</Button></DialogActions>
    </Dialog>
  );
}
