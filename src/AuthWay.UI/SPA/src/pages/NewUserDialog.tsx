import { useState } from 'react';
import Button from '@mui/material/Button';
import Checkbox from '@mui/material/Checkbox';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import FormControlLabel from '@mui/material/FormControlLabel';
import Alert from '@mui/material/Alert';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import { useShell } from '../components/shell';
import { createUser } from '../api/api';
import { useCapabilities } from '../context/Capabilities';
import { useI18n } from '../i18n/I18nContext';
import { fieldErrors, messagesOf } from '../components/errors';

interface NewUserDialogProps {
  open: boolean;
  onClose: () => void;
  onCreated: (id: string) => void;
}

export default function NewUserDialog({ open, onClose, onCreated }: NewUserDialogProps) {
  const { api } = useShell();
  const capabilities = useCapabilities()!;
  const { t } = useI18n();
  const [userName, setUserName] = useState('');
  const [email, setEmail] = useState('');
  const [emailConfirmed, setEmailConfirmed] = useState(true);
  const [password, setPassword] = useState('');
  const [error, setError] = useState<unknown>(null);
  const [saving, setSaving] = useState(false);

  const reset = () => { setUserName(''); setEmail(''); setPassword(''); setEmailConfirmed(true); setError(null); };

  const submit = async () => {
    setSaving(true);
    setError(null);
    try {
      const { id } = await createUser(api, { userName, email, emailConfirmed, password });
      reset();
      onCreated(id);
    } catch (e) {
      setError(e);
    } finally {
      setSaving(false);
    }
  };

  const general = error && !fieldErrors(error, 'userName') && !fieldErrors(error, 'email') && !fieldErrors(error, 'password')
    ? messagesOf(error, t.loadError) : [];

  return (
    <Dialog open={open} onClose={() => { reset(); onClose(); }} fullWidth maxWidth="xs">
      <DialogTitle>{t.newUser}</DialogTitle>
      <DialogContent>
        <Stack spacing={2} sx={{ pt: 1 }}>
          {general.map(m => <Alert key={m} severity="error">{m}</Alert>)}
          <TextField
            label={t.userName}
            value={userName}
            onChange={e => setUserName(e.target.value)}
            error={!!fieldErrors(error, 'userName')}
            helperText={fieldErrors(error, 'userName')}
            required
            autoFocus
            slotProps={{ htmlInput: { 'data-testid': 'new-user-name' } }}
          />
          {capabilities.email && (
            <>
              <TextField
                label={t.email}
                type="email"
                value={email}
                onChange={e => setEmail(e.target.value)}
                error={!!fieldErrors(error, 'email')}
                helperText={fieldErrors(error, 'email')}
              />
              <FormControlLabel
                control={<Checkbox checked={emailConfirmed} onChange={e => setEmailConfirmed(e.target.checked)} />}
                label={t.emailConfirmed}
              />
            </>
          )}
          {capabilities.passwords && (
            <TextField
              label={t.password}
              type="password"
              autoComplete="new-password"
              value={password}
              onChange={e => setPassword(e.target.value)}
              error={!!fieldErrors(error, 'password')}
              helperText={fieldErrors(error, 'password') ?? t.passwordHint}
            />
          )}
        </Stack>
      </DialogContent>
      <DialogActions sx={{ px: 3, pb: 2.5 }}>
        <Button variant="outlined" color="inherit" onClick={() => { reset(); onClose(); }}>{t.cancel}</Button>
        <Button variant="contained" onClick={submit} disabled={saving || !userName.trim()} data-testid="create-user">
          {t.create}
        </Button>
      </DialogActions>
    </Dialog>
  );
}
