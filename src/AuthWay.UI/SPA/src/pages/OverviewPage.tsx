import { useEffect, useState, type ReactNode } from 'react';
import Box from '@mui/material/Box';
import Typography from '@mui/material/Typography';
import { useTheme } from '@mui/material/styles';
import { LoadingRows, PageHeader, Section, StatusTag } from '@kododo-dev/way-shell';
import { useShell } from '../components/shell';
import { getActivity, getEvents, getUsers, type Activity, type EventPage, type UserPage } from '../api/api';
import { useCapabilities } from '../context/Capabilities';
import { useI18n } from '../i18n/I18nContext';
import { eventDetails } from '../components/texts';
import { fullTime, timeAgo } from '../components/time';
import { NoRows, UserTags, pageSx, useLockText } from '../components/parts';
import PageLink from '../components/PageLink';
import Sparkline from '../components/Sparkline';

const serious = ['signin.failed', 'user.locked_out', 'account.reported'];

interface Data {
  users: { total: number; attention: UserPage; locked: number } | null;
  activity: Activity | null;
  events: EventPage | null;
}

// The numbers worth a look first, the latest events and the accounts to check.
export default function OverviewPage() {
  const { api } = useShell();
  const capabilities = useCapabilities()!;
  const { t, lang } = useI18n();
  const theme = useTheme();
  const lockText = useLockText();
  const [data, setData] = useState<Data | null>(null);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    let current = true;
    const load = async () => {
      try {
        const events = capabilities.events;
        // A store that cannot list users still has the events.
        const listUsers = capabilities.listUsers;
        const [all, attention, locked, activity, recent] = await Promise.all([
          listUsers ? getUsers(api, { filter: 'all', page: 1, pageSize: 1 }) : null,
          listUsers ? getUsers(api, { filter: 'attention', page: 1, pageSize: 5 }) : null,
          listUsers ? getUsers(api, { filter: 'locked', page: 1, pageSize: 1 }) : null,
          events ? getActivity(api) : Promise.resolve(null),
          events ? getEvents(api, { page: 1, pageSize: 5 }) : Promise.resolve(null),
        ]);
        const users = all && attention && locked ? { total: all.total, attention, locked: locked.total } : null;
        if (current) {
          setData({ users, activity, events: recent });
          setFailed(false);
        }
      } catch {
        if (current) setFailed(true);
      }
    };
    load();
    const timer = setInterval(load, 30_000);
    return () => { current = false; clearInterval(timer); };
  }, [api, capabilities.events, capabilities.listUsers]);

  const sum = (values: number[]) => values.reduce((a, b) => a + b, 0);
  const hourLabel = (i: number, value: number) =>
    `${new Date(new Date(data!.activity!.from).getTime() + i * 3_600_000).toLocaleTimeString(lang, { hour: '2-digit', minute: '2-digit' })}: ${value}`;
  const names = t.eventNames as Record<string, string>;

  return (
    <Box sx={{ display: 'flex', flexDirection: 'column', flex: 1, minHeight: 0 }}>
      <PageHeader title={t.overview} />
      <Box sx={pageSx}>
        <Box sx={{ maxWidth: 1100, display: 'flex', flexDirection: 'column', gap: 2 }}>
          {failed && <NoRows>{t.loadError}</NoRows>}
          {!data && !failed && <LoadingRows />}
          {data && (
            <>
              <Box data-testid="tiles" sx={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(170px, 1fr))', gap: 2 }}>
                {data.users && (
                  <>
                    <Tile title={t.accounts} value={data.users.total} path="users" />
                    <Tile title={t.needAttentionTitle} value={data.users.attention.total} note={t.needAttentionText} level={data.users.attention.total > 0 ? 'warning' : undefined} path="users/attention" />
                    <Tile title={t.lockedAccounts} value={data.users.locked} note={t.lockedAccountsText} level={data.users.locked > 0 ? 'error' : undefined} path="users/locked" />
                  </>
                )}
                {data.activity && (
                  <>
                    <Tile
                      title={t.signIns24h}
                      value={sum(data.activity.signIns)}
                      path="events"
                      chart={<Sparkline values={data.activity.signIns} width={160} height={28} stretch color={theme.palette.primary.main} label={hourLabel} />}
                    />
                    <Tile
                      title={t.failedSignIns24h}
                      value={sum(data.activity.failed)}
                      level={sum(data.activity.failed) > 0 ? 'error' : undefined}
                      path="events"
                      chart={<Sparkline values={data.activity.failed} width={160} height={28} stretch label={hourLabel} />}
                    />
                  </>
                )}
              </Box>

              <Box sx={{ display: 'grid', gridTemplateColumns: { md: '1fr 1fr' }, gap: 2, alignItems: 'start' }}>
                {data.events && (
                  <Section title={t.recentEvents} flush actions={<PageLink path="events" sx={{ fontSize: '0.875rem' }}>{t.seeAll}</PageLink>}>
                    {data.events.items.map(e => {
                      const name = names[e.type] ?? e.type;
                      const about = [e.userName, eventDetails(t, lang, e.type, e.details ?? null)].filter(Boolean).join(', ');
                      return (
                        <Line
                          key={e.id}
                          title={serious.includes(e.type) ? <StatusTag level="error">{name}</StatusTag> : name}
                          text={about}
                          end={<Box component="time" dateTime={e.time} title={fullTime(e.time, lang)}>{timeAgo(e.time, lang)}</Box>}
                        />
                      );
                    })}
                    {data.events.total === 0 && <NoRows>{t.noEvents}</NoRows>}
                  </Section>
                )}
                {data.users && (
                  <Section title={t.needAttentionTitle} flush actions={data.users.attention.total > 0 && <PageLink path="users/attention" sx={{ fontSize: '0.875rem' }}>{t.seeAll}</PageLink>}>
                    {data.users.attention.items.map(u => (
                      <Line
                        key={u.id}
                        path={`user/${encodeURIComponent(u.id)}`}
                        title={u.userName ?? u.email ?? u.id}
                        text={u.locked ? lockText(u) : u.email}
                        end={<Box sx={{ display: 'flex', gap: 1, flexWrap: 'wrap', justifyContent: 'flex-end' }}><UserTags user={u} /></Box>}
                      />
                    ))}
                    {data.users.attention.total === 0 && <NoRows>{t.nothingNeedsAttention}</NoRows>}
                  </Section>
                )}
              </Box>
            </>
          )}
        </Box>
      </Box>
    </Box>
  );
}

interface TileProps { title: string; value: number; note?: string; level?: 'warning' | 'error'; chart?: ReactNode; path: string }

function Tile({ title, value, note, level, chart, path }: TileProps) {
  const theme = useTheme();
  const color = level === 'error' ? theme.palette.error.main : level === 'warning' ? theme.palette.warning.dark : undefined;
  return (
    <PageLink
      path={path}
      sx={{
        display: 'flex', flexDirection: 'column', gap: 0.25, bgcolor: 'background.paper', border: 1, borderColor: 'divider', borderRadius: '10px',
        px: 2.5, py: 2, minWidth: 0, textDecoration: 'none', color: 'inherit', '&:hover': { borderColor: 'text.secondary' },
      }}
    >
      <Typography component="span" sx={{ fontSize: '0.8125rem', fontWeight: 500, color: 'text.secondary' }}>{title}</Typography>
      <Typography component="span" sx={{ fontSize: '1.625rem', fontWeight: 600, lineHeight: 1.3, color, fontVariantNumeric: 'tabular-nums' }}>{value}</Typography>
      {note && <Typography component="span" sx={{ fontSize: '0.8125rem', color: 'text.secondary' }}>{note}</Typography>}
      {chart && <Box sx={{ mt: 'auto', pt: 1 }}>{chart}</Box>}
    </PageLink>
  );
}

/** A row of a card on the overview; the whole row opens the page when it has one. */
function Line({ title, text, end, path }: { title: ReactNode; text?: ReactNode; end?: ReactNode; path?: string }) {
  const content = (
    <>
      <Box sx={{ flex: '1 1 180px', minWidth: 0, overflowWrap: 'anywhere' }}>
        <Typography component="div" sx={{ fontSize: '0.9rem', fontWeight: 500 }}>{title}</Typography>
        {text && <Typography component="div" color="textSecondary" sx={{ fontSize: '0.8125rem' }}>{text}</Typography>}
      </Box>
      {end && <Box sx={{ fontSize: '0.8125rem', color: 'text.secondary', flexShrink: 0 }}>{end}</Box>}
    </>
  );
  const sx = {
    display: 'flex', alignItems: 'center', gap: 1.5, px: 2.5, py: 1.25, minHeight: 56, color: 'inherit', textDecoration: 'none',
    '&:not(:last-of-type)': { borderBottom: 1, borderColor: 'divider' },
  } as const;
  return path
    ? <PageLink path={path} sx={{ ...sx, '&:hover': { bgcolor: 'action.hover' } }}>{content}</PageLink>
    : <Box sx={sx}>{content}</Box>;
}
