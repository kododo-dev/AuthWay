import { createContext, useCallback, useContext, useMemo, useRef, useState, type ReactNode } from 'react';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import KeyIcon from '@mui/icons-material/Key';
import { useShell as useWayShell, type WayApi } from '@kododo-dev/way-shell';
import { ApiError, confirmWho, getPasskeyRequest } from '../api/api';
import { useI18n } from '../i18n/I18nContext';
import { messagesOf } from './errors';

const ApiContext = createContext<WayApi | null>(null);

/** The shell, with an API that asks the user to confirm who they are when the server wants it. */
export function useShell() {
  const shell = useWayShell();
  return { ...shell, api: useContext(ApiContext) ?? shell.api };
}

interface Asked { methods: string[]; done: (confirmed: boolean) => void }

export function ConfirmProvider({ children }: { children: ReactNode }) {
  const { api } = useWayShell();
  const { t } = useI18n();
  const [asked, setAsked] = useState<Asked | null>(null);
  // Requests sent together wait for one answer.
  const pending = useRef<Promise<boolean> | null>(null);

  const ask = useCallback((methods: string[]) => {
    pending.current ??= new Promise<boolean>(resolve => {
      setAsked({ methods, done: resolve });
    }).finally(() => {
      pending.current = null;
      setAsked(null);
    });
    return pending.current;
  }, []);

  const confirming = useMemo<WayApi>(() => ({
    url: api.url,
    async post<T>(request: string, body?: unknown, init?: RequestInit): Promise<T> {
      try {
        return await api.post<T>(request, body, init);
      } catch (e) {
        if (!(e instanceof ApiError) || e.status !== 428 || !e.errors.confirm) throw e;
        if (!await ask(e.errors.confirm)) throw new Error(t.notConfirmed);
        try {
          return await api.post<T>(request, body, init);
        } catch (again) {
          // Asked once more, e.g. when the confirmation was not kept: the field names are no message.
          if (again instanceof ApiError && again.status === 428) throw new Error(t.notConfirmed);
          throw again;
        }
      }
    },
  }), [api, ask, t]);

  return (
    <ApiContext.Provider value={confirming}>
      {children}
      {asked && <ConfirmDialog asked={asked} />}
    </ApiContext.Provider>
  );
}

function ConfirmDialog({ asked }: { asked: Asked }) {
  const { api } = useWayShell();
  const { t } = useI18n();
  const [password, setPassword] = useState('');
  const [error, setError] = useState<unknown>(null);
  const [working, setWorking] = useState(false);
  const withPassword = asked.methods.includes('password');
  const withPasskey = asked.methods.includes('passkey');

  const run = async (action: () => Promise<void>) => {
    setError(null);
    setWorking(true);
    try {
      await action();
      asked.done(true);
    } catch (e) {
      setError(e);
    }
    setWorking(false);
  };

  const passkey = () => run(async () => {
    const { options } = await getPasskeyRequest(api);
    let credential: Credential | null;
    try {
      credential = await navigator.credentials.get({ publicKey: PublicKeyCredential.parseRequestOptionsFromJSON(JSON.parse(options)) });
    } catch {
      throw new Error(t.passkeyFailed);
    }
    await confirmWho(api, { credential: JSON.stringify(credential) });
  });

  return (
    <Dialog open onClose={() => asked.done(false)} fullWidth maxWidth="xs" data-testid="confirm-who">
      <form onSubmit={e => { e.preventDefault(); if (withPassword) run(() => confirmWho(api, { password })); }}>
        <DialogTitle>{t.confirmWho}</DialogTitle>
        <DialogContent>
          <Stack spacing={2}>
            <Typography color="textSecondary" sx={{ fontSize: '0.9rem' }}>{t.confirmWhoText}</Typography>
            {!!error && messagesOf(error, t.loadError).map(m => <Alert key={m} severity="error">{m}</Alert>)}
            {withPassword && (
              <TextField
                autoFocus
                fullWidth
                type="password"
                label={t.password}
                value={password}
                onChange={e => setPassword(e.target.value)}
                slotProps={{ htmlInput: { autoComplete: 'current-password' } }}
              />
            )}
            {withPasskey && (
              <Button variant="outlined" color="inherit" startIcon={<KeyIcon />} disabled={working} onClick={passkey}>{t.usePasskey}</Button>
            )}
          </Stack>
        </DialogContent>
        <DialogActions sx={{ px: 3, pb: 2.5 }}>
          <Button variant="outlined" color="inherit" onClick={() => asked.done(false)}>{t.cancel}</Button>
          {withPassword && <Button type="submit" variant="contained" disabled={!password || working}>{t.confirm}</Button>}
        </DialogActions>
      </form>
    </Dialog>
  );
}
