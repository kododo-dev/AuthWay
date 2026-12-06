import { useEffect, useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import { ConfirmDialog, Section, StatusTag } from '@kododo-dev/way-shell';
import { useShell } from '../components/shell';
import { getSessions, revokeSession, signOutEverywhere, type UserDetails, type UserSession } from '../api/api';
import { useCapabilities } from '../context/Capabilities';
import { useI18n } from '../i18n/I18nContext';
import { deviceOf } from '../components/device';
import { ListHead, NoRows, columnsSx, listSx, wideList } from '../components/parts';

const columns = 'minmax(0, 1fr) 150px 150px 110px';

interface SessionsCardProps {
  details: UserDetails;
  /** Runs a change, then loads the user again. */
  run: (action: () => Promise<void>) => Promise<void>;
}

export default function SessionsCard({ details, run }: SessionsCardProps) {
  const { api } = useShell();
  const capabilities = useCapabilities()!;
  const { t, lang } = useI18n();
  const id = details.user.id;
  const [sessions, setSessions] = useState<UserSession[] | null>(null);
  const [failed, setFailed] = useState(false);
  const [everywhere, setEverywhere] = useState(false);

  useEffect(() => {
    if (!capabilities.sessions) return;
    let current = true;
    getSessions(api, id).then(
      s => { if (current) { setSessions(s); setFailed(false); } },
      () => { if (current) setFailed(true); },
    );
    return () => { current = false; };
  }, [api, id, details, capabilities.sessions]);

  const time = (date: string) => new Date(date).toLocaleString(lang, { dateStyle: 'medium', timeStyle: 'short' });

  return (
    <Section
      title={t.sessions}
      flush
      actions={capabilities.canEdit && (capabilities.securityStamp || (sessions?.length ?? 0) > 0) && (
        <Button variant="outlined" color="error" onClick={() => setEverywhere(true)}>{t.signOutEverywhere}</Button>
      )}
    >
      {failed && <Alert severity="error" sx={{ m: 2 }}>{t.loadError}</Alert>}
      {!capabilities.sessions && <NoRows>{t.noSessionsSupport}</NoRows>}
      {sessions?.length === 0 && <NoRows>{t.noSessions}</NoRows>}
      {sessions && sessions.length > 0 && (
        <Box data-testid="sessions" sx={listSx}>
          <ListHead columns={columns} names={[t.device, t.signedInAt, t.lastSeen, '']} />
          {sessions.map(s => (
            <Box key={s.id} sx={columnsSx(columns)}>
              <Box title={s.userAgent ?? undefined} sx={{ fontSize: '0.9rem', fontWeight: 500, minWidth: 0, overflowWrap: 'anywhere' }}>
                <Box component="span" sx={{ mr: 1 }}>{[deviceOf(s.userAgent), s.ipAddress].filter(Boolean).join(', ') || t.unknownClient}</Box>
                {s.isCurrent && <StatusTag>{t.thisSession}</StatusTag>}
              </Box>
              {[[t.signedInAt, s.createdAt], [t.lastSeen, s.lastSeenAt]].map(([name, at]) => (
                <Box key={name} sx={{ fontSize: '0.8125rem', color: 'text.secondary' }}>
                  <Box component="span" sx={{ [wideList]: { display: 'none' } }}>{name}: </Box>{time(at)}
                </Box>
              ))}
              <Box sx={{ textAlign: { sm: 'right' } }}>
                {capabilities.canEdit && <Button variant="outlined" color="inherit" onClick={() => run(() => revokeSession(api, id, s.id))}>{t.endSession}</Button>}
              </Box>
            </Box>
          ))}
        </Box>
      )}
      <ConfirmDialog
        open={everywhere}
        title={t.signOutEverywhereConfirm}
        confirm={t.signOutEverywhere}
        danger
        onClose={() => setEverywhere(false)}
        onConfirm={() => { setEverywhere(false); run(() => signOutEverywhere(api, id)); }}
      >
        {t.signOutEverywhereText}
      </ConfirmDialog>
    </Section>
  );
}
