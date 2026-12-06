import { useEffect, useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Link from '@mui/material/Link';
import { LoadingRows, StatusTag } from '@kododo-dev/way-shell';
import { useShell } from './shell';
import { getEvents, type EventPage, type EventQuery } from '../api/api';
import { useI18n } from '../i18n/I18nContext';
import { deviceOf } from './device';
import { eventDetails } from './texts';
import { fullTime, timeAgo } from './time';
import { ListHead, NoRows, Pager, columnsSx, listSx, wideList } from './parts';

interface EventTableProps {
  /** Memoized by the caller: a new one loads the events again. */
  query: EventQuery;
  pageSize?: number;
}

const columns = 'minmax(0, 2fr) minmax(0, 1fr) minmax(0, 1fr) 180px';

const serious = ['signin.failed', 'user.locked_out', 'account.reported'];

export default function EventTable({ query, pageSize = 50 }: EventTableProps) {
  const { api, navigate, wayId } = useShell();
  const { t, lang } = useI18n();
  const [result, setResult] = useState<EventPage | null>(null);
  const [failed, setFailed] = useState(false);
  const [page, setPage] = useState(0);

  const [lastQuery, setLastQuery] = useState(query);
  if (lastQuery !== query) {
    setLastQuery(query);
    setPage(0);
  }

  useEffect(() => {
    let current = true;
    getEvents(api, { ...query, page: page + 1, pageSize }).then(
      r => { if (current) { setResult(r); setFailed(false); } },
      () => { if (current) setFailed(true); },
    );
    return () => { current = false; };
  }, [api, query, page, pageSize]);

  if (failed) return <Alert severity="error" sx={{ m: 2 }}>{t.loadError}</Alert>;
  if (!result) return <LoadingRows />;

  const user = (id: string, name: string | null) => (
    <Link component="button" onClick={() => navigate(wayId, `user/${encodeURIComponent(id)}`)} sx={{ verticalAlign: 'baseline', textAlign: 'left', overflowWrap: 'anywhere' }}>{name ?? id}</Link>
  );
  // In place of the names of the columns, on narrow lists.
  const label = (text: string) => <Box component="span" sx={{ color: 'text.secondary', [wideList]: { display: 'none' } }}>{text}: </Box>;
  const small = { minWidth: 0, fontSize: '0.8125rem' };
  const names = t.eventNames as Record<string, string>;

  return (
    <>
      <Box data-testid="events" sx={listSx}>
        {result.items.length > 0 && <ListHead columns={columns} names={[t.event, t.account, t.actor, t.time]} />}
        {result.items.map(e => {
          const name = names[e.type] ?? e.type;
          const details = eventDetails(t, lang, e.type, e.details ?? null);
          return (
            <Box key={e.id} data-testid="event" sx={columnsSx(columns)}>
              <Box sx={{ minWidth: 0, overflowWrap: 'anywhere' }}>
                <Box sx={{ fontSize: '0.9rem', fontWeight: 500 }}>{serious.includes(e.type) ? <StatusTag level="error">{name}</StatusTag> : name}</Box>
                {details && <Box sx={{ ...small, color: 'text.secondary' }}>{details}</Box>}
              </Box>
              <Box sx={small}>{e.userId && <>{label(t.account)}{user(e.userId, e.userName)}</>}</Box>
              <Box sx={small}>{e.actorId && <>{label(t.actor)}{user(e.actorId, e.actorName)}</>}</Box>
              <Box sx={{ ...small, color: 'text.secondary' }}>
                <Box component="time" dateTime={e.time} title={fullTime(e.time, lang)}>{timeAgo(e.time, lang)}</Box>
                <Box component="span" title={e.userAgent ?? undefined} sx={{ display: 'block' }}>{[deviceOf(e.userAgent), e.ipAddress].filter(Boolean).join(', ')}</Box>
              </Box>
            </Box>
          );
        })}
        {result.total === 0 && <NoRows>{t.noEvents}</NoRows>}
      </Box>
      <Pager total={result.total} page={page} pageSize={pageSize} onPage={setPage} />
    </>
  );
}
