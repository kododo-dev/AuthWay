import { useCallback, useEffect, useState } from 'react';
import { useParams } from 'react-router-dom';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Stack from '@mui/material/Stack';
import Tab from '@mui/material/Tab';
import Tabs from '@mui/material/Tabs';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { ConfirmDialog, EmptyState, LoadingRows, PageHeader, Section, StatusTag } from '@kododo-dev/way-shell';
import { createKey, deleteApi, getApis, getApps, getKeys, type ApiInfo, type ApiList, type AppSummary, type KeyList } from '../api/apps';
import { ErrorAlerts, NoRows, Row, pageSx } from '../components/parts';
import { useShell } from '../components/shell';
import { useCapabilities } from '../context/Capabilities';
import { useI18n } from '../i18n/I18nContext';
import { ApiDialog } from './ApiDialog';
import { AppTags, NewAppDialog } from './appParts';

const tabs = ['apps', 'apis', 'keys'] as const;

// Applications that sign in with the accounts here, the APIs they use, and the keys.
export default function AppsPage() {
  const { navigate, wayId } = useShell();
  const capabilities = useCapabilities()!;
  const { t } = useI18n();
  const param = useParams().tab;
  const tab = tabs.find(x => x === param) ?? 'apps';
  const [adding, setAdding] = useState(false);
  const names = { apps: t.tabApps, apis: t.tabApis, keys: t.tabKeys };
  const actions = { apps: t.addApp, apis: t.addApi, keys: t.createKey };
  const close = useCallback(() => setAdding(false), []);

  return (
    <Box sx={{ display: 'flex', flexDirection: 'column', flex: 1, minHeight: 0 }}>
      <PageHeader title={t.connectedApps} subtitle={<Box sx={{ overflow: 'hidden', textOverflow: 'ellipsis' }}>{t.connectedAppsText}</Box>}>
        {capabilities.canEdit && <Button variant="contained" aria-label={actions[tab]} sx={{ flexShrink: 0 }} onClick={() => setAdding(true)}>
            <Box component="span" sx={{ display: { xs: 'none', sm: 'inline' } }}>{actions[tab]}</Box>
            <Box component="span" sx={{ display: { sm: 'none' } }}>{tab === 'keys' ? t.create : t.add}</Box>
          </Button>}
      </PageHeader>
      <Tabs
        value={tab}
        onChange={(_, v) => { setAdding(false); navigate(wayId, v === 'apps' ? 'apps' : `apps/${v}`); }}
        variant="scrollable"
        allowScrollButtonsMobile
        sx={{ flexShrink: 0, mx: { xs: 2, md: 3.5 }, mb: 2, borderBottom: 1, borderColor: 'divider' }}
      >
        {tabs.map(x => <Tab key={x} value={x} label={names[x]} sx={{ textTransform: 'none' }} />)}
      </Tabs>
      <Box sx={pageSx}>
        <Stack spacing={2} sx={{ maxWidth: 960 }}>
          {tab === 'apps' && <AppList adding={adding} onAdd={() => setAdding(true)} onClose={close} />}
          {tab === 'apis' && <Apis adding={adding} onClose={close} />}
          {tab === 'keys' && <Keys adding={adding} onClose={close} />}
        </Stack>
      </Box>
    </Box>
  );
}

function AppList({ adding, onAdd, onClose }: { adding: boolean; onAdd: () => void; onClose: () => void }) {
  const { api, navigate, wayId } = useShell();
  const capabilities = useCapabilities()!;
  const { t, lang } = useI18n();
  const [apps, setApps] = useState<AppSummary[] | null>(null);
  const [error, setError] = useState<unknown>(null);
  const [search, setSearch] = useState('');

  useEffect(() => { getApps(api).then(setApps, setError); }, [api]);

  const term = search.trim().toLowerCase();
  const found = apps?.filter(a => `${a.name} ${a.clientId}`.toLowerCase().includes(term)) ?? [];

  return (
    <>
      <ErrorAlerts error={error} />
      {!apps && !error && <LoadingRows />}
      {apps?.length === 0 && (
        <Section>
          <EmptyState title={t.noApps} text={t.noAppsHint} action={capabilities.canEdit && <Button variant="outlined" color="inherit" onClick={onAdd}>{t.addApp}</Button>} />
        </Section>
      )}
      {apps && apps.length > 0 && (
        <>
          <TextField
            size="small"
            label={t.searchApps}
            value={search}
            onChange={e => setSearch(e.target.value)}
            sx={{ maxWidth: 420, '& .MuiOutlinedInput-root': { bgcolor: 'background.paper' } }}
          />
          <Section flush>
            <Box data-testid="apps">
              {found.map(a => (
                <Row
                  key={a.id}
                  title={a.name}
                  text={`${t.appKinds[a.kind]}. ${a.lastUsedAt ? t.lastUsed(new Date(a.lastUsedAt).toLocaleString(lang, { dateStyle: 'medium', timeStyle: 'short' })) : t.neverUsed}`}
                >
                  <AppTags app={a} />
                  {a.kind !== 'machine' && <Typography color="textSecondary" sx={{ fontSize: '0.8125rem' }}>{t.people(a.people)}</Typography>}
                  <Button variant="outlined" color="inherit" aria-label={`${t.open}: ${a.name}`} onClick={() => navigate(wayId, `apps/app/${a.id}`)}>{t.open}</Button>
                </Row>
              ))}
              {found.length === 0 && <NoRows>{t.nothingFound}</NoRows>}
            </Box>
          </Section>
        </>
      )}
      {adding && <NewAppDialog onClose={onClose} onCreated={id => navigate(wayId, `apps/app/${id}`)} />}
    </>
  );
}

function Apis({ adding, onClose }: { adding: boolean; onClose: () => void }) {
  const { api } = useShell();
  const capabilities = useCapabilities()!;
  const { t } = useI18n();
  const [list, setList] = useState<ApiList | null>(null);
  const [error, setError] = useState<unknown>(null);
  const [editing, setEditing] = useState<ApiInfo | null>(null);
  const [deleting, setDeleting] = useState<ApiInfo | null>(null);

  const load = useCallback(() => getApis(api).then(setList, setError), [api]);
  useEffect(() => { load(); }, [load]);

  const remove = async (name: string) => {
    setDeleting(null);
    setError(null);
    try {
      await deleteApi(api, name);
      await load();
    } catch (e) {
      setError(e);
    }
  };
  const close = () => { setEditing(null); onClose(); };

  return (
    <>
      <Typography color="textSecondary" sx={{ fontSize: '0.875rem' }}>{t.apisText}</Typography>
      <ErrorAlerts error={error} onClose={() => setError(null)} />
      {!list && !error && <LoadingRows />}
      {list && (
        <Section title={t.builtInScopes} flush>
          {list.standard.map(s => (
            <Row key={s.name} title={t.scopeNames[s.name]} text={<><code>{s.name}</code> {t.scopeTexts[s.name]}</>}>
              <Typography color="textSecondary" sx={{ fontSize: '0.8125rem' }}>{t.usedBy(s.apps)}</Typography>
            </Row>
          ))}
        </Section>
      )}
      {list?.apis.map(a => (
        <Section
          key={a.name}
          flush
          title={a.title}
          actions={(
            <Box sx={{ display: 'flex', alignItems: 'center', gap: 1, flexWrap: 'wrap' }}>
              {a.fromCode && <StatusTag>{t.inCode}</StatusTag>}
              {capabilities.canEdit && <Button variant="outlined" color="inherit" aria-label={`${t.edit}: ${a.title}`} onClick={() => setEditing(a)}>{t.edit}</Button>}
              {capabilities.canEdit && !a.fromCode && <Button variant="outlined" color="error" aria-label={`${t.delete}: ${a.title}`} onClick={() => setDeleting(a)}>{t.delete}</Button>}
            </Box>
          )}
        >
          {a.scopes.map(s => (
            <Row key={s.name} title={s.description ?? s.name} text={<code>{s.name}</code>}>
              <Typography color="textSecondary" sx={{ fontSize: '0.8125rem' }}>{t.usedBy(s.apps)}</Typography>
            </Row>
          ))}
          <Row title={t.permissionsHow(t.modes[a.mode ?? a.codeMode])} text={a.permissions.join(', ') || t.none} />
        </Section>
      ))}
      {list && (adding || editing) && (
        <ApiDialog list={list} info={editing} onClose={close} onSaved={() => { close(); load(); }} />
      )}
      <ConfirmDialog
        open={!!deleting}
        danger
        title={t.deleteApiConfirm(deleting?.title ?? '')}
        confirm={t.delete}
        onClose={() => setDeleting(null)}
        onConfirm={() => remove(deleting!.name)}
      >
        {t.deleteApiText}
      </ConfirmDialog>
    </>
  );
}

function Keys({ adding, onClose }: { adding: boolean; onClose: () => void }) {
  const { api } = useShell();
  const { t, lang } = useI18n();
  const [list, setList] = useState<KeyList | null>(null);
  const [error, setError] = useState<unknown>(null);
  const [created, setCreated] = useState(false);

  const load = useCallback(() => getKeys(api).then(setList, setError), [api]);
  useEffect(() => { load(); }, [load]);

  const date = (d: string) => new Date(d).toLocaleDateString(lang, { dateStyle: 'long' });
  const create = async () => {
    onClose();
    setError(null);
    try {
      await createKey(api);
      setCreated(true);
      await load();
    } catch (e) {
      setError(e);
    }
  };

  return (
    <>
      <Typography color="textSecondary" sx={{ fontSize: '0.875rem' }}>{t.keysText}</Typography>
      <ErrorAlerts error={error} onClose={() => setError(null)} />
      {created && <Alert severity="success" onClose={() => setCreated(false)}>{t.keyCreated}</Alert>}
      {!list && !error && <LoadingRows />}
      {list && (
        <>
          <Section flush>
            <Box data-testid="keys">
              {list.keys.map(k => (
                <Row key={k.number} title={t.keyOf(date(k.activatesAt))} text={t.keyTexts[k.state](date(k.state === 'next' ? k.activatesAt : k.endsAt!))}>
                  <StatusTag level={k.state === 'old' ? 'warning' : undefined}>{t.keyStates[k.state]}</StatusTag>
                </Row>
              ))}
            </Box>
          </Section>
          <Section title={t.keyChange} flush><Row title={t.keyEvery(list.lifetimeDays)} text={t.keyEveryText} /></Section>
          <ConfirmDialog open={adding} title={t.createKeyConfirm} confirm={t.createKey} onClose={onClose} onConfirm={create}>
            {t.createKeyText(list.publishDays)}
          </ConfirmDialog>
        </>
      )}
    </>
  );
}
