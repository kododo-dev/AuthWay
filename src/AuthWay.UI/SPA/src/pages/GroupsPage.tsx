import { useCallback, useEffect, useState, type DragEvent } from 'react';
import { useParams } from 'react-router-dom';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import IconButton from '@mui/material/IconButton';
import List from '@mui/material/List';
import ListItemButton from '@mui/material/ListItemButton';
import ListItemText from '@mui/material/ListItemText';
import Paper from '@mui/material/Paper';
import Tooltip from '@mui/material/Tooltip';
import Typography from '@mui/material/Typography';
import ChevronRightIcon from '@mui/icons-material/ChevronRight';
import UnfoldLessIcon from '@mui/icons-material/UnfoldLess';
import { EmptyState, PageHeader } from '@kododo-dev/way-shell';
import { useShell } from '../components/shell';
import { createGroup, getGroups, moveGroup, type GroupSummary } from '../api/api';
import { useCapabilities } from '../context/Capabilities';
import { useI18n } from '../i18n/I18nContext';
import { messagesOf } from '../components/errors';
import { ancestors, flatten, subtreeIds } from '../components/groupTree';
import { pageSx } from '../components/parts';
import GroupDetails from './GroupDetails';
import GroupDialog from './GroupDialog';

// The tree on the left, the selected group on the right; the first group when none is chosen. Dragging a group onto another moves it there; the details
// have the same as a list, for those who do not drag.
export default function GroupsPage() {
  const { api, navigate, wayId } = useShell();
  const capabilities = useCapabilities()!;
  const { t } = useI18n();
  const id = useParams().group;
  const [groups, setGroups] = useState<GroupSummary[] | null>(null);
  const [error, setError] = useState<unknown>(null);
  const [creatingIn, setCreatingIn] = useState<string | null | undefined>(undefined);
  const [dragged, setDragged] = useState<string | null>(null);
  const [over, setOver] = useState<string | null>(null);
  // The groups whose subgroups show: at first the top ones and the path to the chosen group.
  const [expanded, setExpanded] = useState<Set<string> | null>(null);

  const load = useCallback(async () => {
    try {
      setGroups(await getGroups(api));
    } catch (e) {
      setError(e);
    }
  }, [api]);

  useEffect(() => { if (capabilities.groups) load(); }, [load, capabilities.groups]);

  // A group chosen from elsewhere, e.g. from a user's page, shows in the tree.
  const [shownFor, setShownFor] = useState<string | undefined>(undefined);
  if (groups && (expanded === null || shownFor !== id)) {
    const path = id ? ancestors(groups, id).map(g => g.id) : [];
    const start = expanded ?? new Set(groups.filter(g => g.parentId === null).map(g => g.id));
    setShownFor(id);
    if (expanded === null || path.some(p => !start.has(p))) setExpanded(new Set([...start, ...path]));
  }

  const first = groups && flatten(groups)[0]?.group.id;
  useEffect(() => {
    if (!id && first) navigate(wayId, `groups/${first}`, { replace: true });
  }, [id, first, navigate, wayId]);

  if (!capabilities.groups) return <Alert severity="info" sx={{ m: 3 }}>{t.noGroupsSupport}</Alert>;

  const open = (group: string | null) => navigate(wayId, group ? `groups/${group}` : 'groups');

  const move = async (group: string, parentId: string | null) => {
    setError(null);
    try {
      await moveGroup(api, group, parentId);
    } catch (e) {
      setError(e);
    }
    await load();
  };

  const canDrop = (target: string | null) => {
    if (!groups || !dragged) return false;
    const current = groups.find(g => g.id === dragged);
    return !!current && current.parentId !== target && !(target && subtreeIds(groups, dragged).has(target));
  };

  const dropTarget = (target: string | null) => {
    const key = target ?? 'top';
    return {
      onDragOver: (e: DragEvent) => {
        if (!canDrop(target)) return;
        e.preventDefault();
        setOver(key);
      },
      onDragLeave: () => setOver(o => (o === key ? null : o)),
      onDrop: (e: DragEvent) => {
        e.preventDefault();
        if (canDrop(target)) move(dragged!, target);
        setDragged(null);
        setOver(null);
      },
    };
  };

  const selected = groups?.find(g => g.id === id);
  const shown = expanded ?? new Set<string>();
  const hasChildren = (group: string) => !!groups?.some(g => g.parentId === group);
  const toggle = (group: string) => setExpanded(prev => {
    const next = new Set(prev);
    if (next.has(group)) next.delete(group); else next.add(group);
    return next;
  });
  const visible = flatten(groups ?? []).filter(({ group }) => ancestors(groups!, group.id).every(g => shown.has(g.id)));
  const anyOpen = [...shown].some(hasChildren);

  return (
    <Box sx={{ display: 'flex', flexDirection: 'column', flex: 1, minHeight: 0 }}>
      <PageHeader title={t.groups}>
        {capabilities.canEdit && <Button variant="contained" onClick={() => setCreatingIn(null)}>{t.newGroup}</Button>}
      </PageHeader>

      {!!error && (
        <Alert severity="error" sx={{ mx: { xs: 2, md: 3.5 }, mb: 2 }} onClose={() => setError(null)}>{messagesOf(error, t.loadError).join(' ')}</Alert>
      )}

      <Box sx={{ ...pageSx, display: 'flex', flexDirection: { xs: 'column', md: 'row' }, alignItems: { md: 'flex-start' }, gap: 2.5 }}>
        <Paper variant="outlined" sx={{ width: { md: 320 }, flexShrink: 0, p: 1 }}>
          {groups?.length === 0 && <EmptyState title={t.noGroups} text={t.noGroupsHint} />}
          {!!groups?.length && (
            <Box sx={{ display: 'flex', alignItems: 'center', minHeight: 32, pl: 1.5, mb: 0.5 }}>
              <Typography color="textSecondary" sx={{ flex: 1, fontSize: '0.8125rem', fontWeight: 500 }}>{t.count(groups.length)}</Typography>
              {anyOpen && (
                <Tooltip title={t.collapseAll}>
                  <IconButton size="small" aria-label={t.collapseAll} onClick={() => setExpanded(new Set())}><UnfoldLessIcon fontSize="small" /></IconButton>
                </Tooltip>
              )}
            </Box>
          )}
          <List dense disablePadding data-testid="groups">
            {visible.map(({ group, depth }) => {
              const kids = hasChildren(group.id);
              const isOpen = shown.has(group.id);
              return (
                <Box key={group.id} component="li" sx={{ listStyle: 'none', display: 'flex', alignItems: 'center', pl: depth * 2.5 }}>
                  {kids ? (
                    <IconButton
                      size="small"
                      aria-label={`${isOpen ? t.collapse : t.expand}: ${group.name}`}
                      aria-expanded={isOpen}
                      onClick={() => toggle(group.id)}
                      sx={{ width: 28, height: 28, flexShrink: 0 }}
                    >
                      <ChevronRightIcon fontSize="small" sx={{ transition: 'transform .15s', transform: isOpen ? 'rotate(90deg)' : undefined }} />
                    </IconButton>
                  ) : <Box sx={{ width: 28, flexShrink: 0 }} />}
                  <ListItemButton
                    selected={group.id === id}
                    onClick={() => open(group.id)}
                    draggable={capabilities.canEdit}
                    onDragStart={e => { e.dataTransfer.effectAllowed = 'move'; e.dataTransfer.setData('text/plain', group.id); setDragged(group.id); }}
                    onDragEnd={() => { setDragged(null); setOver(null); }}
                    {...dropTarget(group.id)}
                    sx={{
                      pl: 1, borderRadius: '8px', gap: 1, minWidth: 0,
                      outline: over === group.id ? '2px solid' : 'none', outlineColor: 'primary.main', outlineOffset: -2,
                    }}
                  >
                    <ListItemText primary={group.name} secondary={group.roles.join(', ') || undefined} />
                    <Typography color="textSecondary" title={t.members} sx={{ fontSize: '0.8125rem' }}>{group.members}</Typography>
                  </ListItemButton>
                </Box>
              );
            })}
          </List>
          {dragged && (
            <Box
              {...dropTarget(null)}
              sx={{
                mt: 1, p: 1.5, border: '1px dashed', borderRadius: 1, textAlign: 'center', color: 'text.secondary',
                borderColor: over === 'top' ? 'primary.main' : 'divider',
              }}
            >
              {t.dropAtTop}
            </Box>
          )}
        </Paper>

        <Box sx={{ flex: 1, minWidth: 0, width: '100%' }}>
          {selected
            ? (
              <GroupDetails
                key={selected.id}
                group={selected}
                groups={groups!}
                onChanged={load}
                onMove={parentId => move(selected.id, parentId)}
                onNewSubgroup={() => setCreatingIn(selected.id)}
                onDeleted={async () => { open(null); await load(); }}
              />
            )
            : null}
        </Box>
      </Box>

      {creatingIn !== undefined && (
        <GroupDialog
          onClose={() => setCreatingIn(undefined)}
          onSave={async (name, description) => {
            const created = await createGroup(api, name, description, creatingIn);
            setCreatingIn(undefined);
            await load();
            open(created.id);
          }}
        />
      )}
    </Box>
  );
}
