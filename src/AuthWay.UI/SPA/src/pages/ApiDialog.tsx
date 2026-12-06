import { useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import MenuItem from '@mui/material/MenuItem';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { saveApi, type ApiInfo, type ApiList, type Mode } from '../api/apps';
import { fieldErrors, messagesOf } from '../components/errors';
import { useShell } from '../components/shell';
import { useI18n } from '../i18n/I18nContext';

interface ApiDialogProps {
  list: ApiList;
  /** Null for a new one. Of one from the code only the mode can be changed. */
  info: ApiInfo | null;
  onClose: () => void;
  onSaved: () => void;
}

export function ApiDialog({ list, info, onClose, onSaved }: ApiDialogProps) {
  const { api } = useShell();
  const { t } = useI18n();
  const [name, setName] = useState(info?.name ?? '');
  const [title, setTitle] = useState(info?.title ?? '');
  const [scopes, setScopes] = useState(info
    ? info.scopes.map(s => ({ name: s.name, description: s.description ?? '' }))
    : [{ name: '', description: '' }]);
  const [permissions, setPermissions] = useState(info?.permissions.join('\n') ?? '');
  const [mode, setMode] = useState<Mode | ''>(info?.mode ?? '');
  const [minutes, setMinutes] = useState(info?.accessTokenMinutes ? String(info.accessTokenMinutes) : '');
  const [error, setError] = useState<unknown>(null);
  const [saving, setSaving] = useState(false);
  const fromCode = info?.fromCode ?? false;
  const codeMode = info?.codeMode ?? list.defaultMode;

  const submit = async () => {
    setError(null);
    setSaving(true);
    try {
      await saveApi(api, {
        name,
        isNew: !info,
        title,
        scopes: scopes.filter(s => s.name.trim()),
        permissions: permissions.split('\n').map(p => p.trim()).filter(Boolean),
        mode: mode || null,
        accessTokenMinutes: minutes ? Number(minutes) : null,
      });
      onSaved();
    } catch (e) {
      setError(e);
      setSaving(false);
    }
  };

  const setScope = (index: number, patch: Partial<{ name: string; description: string }>) =>
    setScopes(all => all.map((s, i) => (i === index ? { ...s, ...patch } : s)));
  const shown = ['name', 'title', 'permissions', 'accessTokenMinutes'].some(f => fieldErrors(error, f));

  return (
    <Dialog open onClose={onClose} fullWidth maxWidth="sm" data-testid="api-dialog">
      <form onSubmit={e => { e.preventDefault(); submit(); }}>
        <DialogTitle>{info ? `${t.editApi}: ${info.title}` : t.newApi}</DialogTitle>
        <DialogContent>
          <Stack spacing={2} sx={{ pt: 1 }}>
            {!!error && !shown && <Alert severity="error">{messagesOf(error, t.loadError).join(' ')}</Alert>}
            {!fromCode && (
              <>
                <TextField label={t.apiTitle} value={title} onChange={e => setTitle(e.target.value)} error={!!fieldErrors(error, 'title')} helperText={fieldErrors(error, 'title')} />
                <TextField
                  label={t.apiName}
                  value={name}
                  disabled={!!info}
                  onChange={e => setName(e.target.value)}
                  error={!!fieldErrors(error, 'name')}
                  helperText={fieldErrors(error, 'name') ?? t.apiNameText}
                />
                <Box>
                  <Typography sx={{ fontSize: '0.875rem', fontWeight: 500, mb: 1 }}>{t.scopes}</Typography>
                  <Stack spacing={1.5}>
                    {scopes.map((s, i) => (
                      <Box key={i} sx={{ display: 'grid', gridTemplateColumns: { xs: '1fr', sm: '1fr 1.4fr auto' }, gap: 1, alignItems: 'center' }}>
                        <TextField size="small" label={t.scope} value={s.name} onChange={e => setScope(i, { name: e.target.value })} />
                        <TextField size="small" label={t.scopeDescription} value={s.description} onChange={e => setScope(i, { description: e.target.value })} />
                        <Button variant="outlined" color="inherit" disabled={scopes.length === 1} aria-label={t.removeScope(s.name)} onClick={() => setScopes(all => all.filter((_, x) => x !== i))}>{t.delete}</Button>
                      </Box>
                    ))}
                    <Box><Button variant="outlined" color="inherit" onClick={() => setScopes(all => [...all, { name: '', description: '' }])}>{t.addScope}</Button></Box>
                  </Stack>
                </Box>
                <TextField
                  label={t.apiPermissions}
                  multiline
                  minRows={2}
                  value={permissions}
                  onChange={e => setPermissions(e.target.value)}
                  error={!!fieldErrors(error, 'permissions')}
                  helperText={fieldErrors(error, 'permissions') ?? t.apiPermissionsText}
                />
              </>
            )}
            <TextField
              select
              label={t.mode}
              value={mode}
              onChange={e => setMode(e.target.value as Mode | '')}
              helperText={t.modeTexts[mode || codeMode]}
              slotProps={{ inputLabel: { shrink: true }, select: { displayEmpty: true } }}
            >
              <MenuItem value="">{t.modeDefault(t.modes[codeMode])}</MenuItem>
              {(['server', 'token', 'none'] as const).map(m => <MenuItem key={m} value={m}>{t.modes[m]}</MenuItem>)}
            </TextField>
            {!fromCode && (
              <TextField
                type="number"
                label={t.tokenMinutes}
                value={minutes}
                onChange={e => setMinutes(e.target.value)}
                error={!!fieldErrors(error, 'accessTokenMinutes')}
                helperText={fieldErrors(error, 'accessTokenMinutes') ?? t.tokenMinutesText(list.defaultMinutes)}
              />
            )}
          </Stack>
        </DialogContent>
        <DialogActions sx={{ px: 3, pb: 2.5 }}>
          <Button variant="outlined" color="inherit" onClick={onClose}>{t.cancel}</Button>
          <Button type="submit" variant="contained" disabled={saving || !name.trim() || (!fromCode && !scopes.some(s => s.name.trim()))}>{info ? t.save : t.add}</Button>
        </DialogActions>
      </form>
    </Dialog>
  );
}
