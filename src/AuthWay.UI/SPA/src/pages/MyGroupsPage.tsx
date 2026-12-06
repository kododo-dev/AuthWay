import { useCallback, useEffect, useRef, useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogContentText from '@mui/material/DialogContentText';
import DialogTitle from '@mui/material/DialogTitle';
import MenuItem from '@mui/material/MenuItem';
import Paper from '@mui/material/Paper';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { ConfirmDialog, EmptyState, LoadingRows, PageHeader, SearchField, StatusTag, WayMenu, WayMenuItem } from '@kododo-dev/way-shell';
import {
  addMyGroupMember, ApiError, getMyGroupMembers, getMyGroups, moveMyGroupMember, removeMyGroupMember,
  type ManagedGroup, type ManagedMember, type ManagedMemberPage,
} from '../api/api';
import { ErrorAlerts, pageSx, Pager, Row, UserAvatar } from '../components/parts';
import { useShell } from '../components/shell';
import { useI18n } from '../i18n/I18nContext';

const pageSize = 25;

/** For the administrator of a group: the members of the group and of those below it, and nothing else of the panel. */
export default function MyGroupsPage() {
  const { api } = useShell();
  const { t } = useI18n();
  const [groups, setGroups] = useState<ManagedGroup[] | null>(null);
  const [members, setMembers] = useState<ManagedMemberPage | null>(null);
  const [group, setGroup] = useState('');
  const [text, setText] = useState('');
  const [search, setSearch] = useState('');
  const [page, setPage] = useState(0);
  const [error, setError] = useState<unknown>(null);
  const [notice, setNotice] = useState('');
  const [adding, setAdding] = useState(false);
  const [moving, setMoving] = useState<ManagedMember | null>(null);
  const [removing, setRemoving] = useState<ManagedMember | null>(null);

  useEffect(() => { getMyGroups(api).then(setGroups, setError); }, [api]);

  useEffect(() => {
    const timer = setTimeout(() => { setSearch(text); setPage(0); }, 300);
    return () => clearTimeout(timer);
  }, [text]);

  // Only the answer to the latest request counts: a reload of the old page may come after the new one.
  const latest = useRef(0);
  const load = useCallback(() => {
    const call = ++latest.current;
    return getMyGroupMembers(api, { groupId: group || null, search, page: page + 1, pageSize }).then(
      r => { if (call === latest.current) setMembers(r); },
      e => { if (call === latest.current) setError(e); },
    );
  }, [api, group, search, page]);
  useEffect(() => { load(); }, [load]);

  const done = async (message: string) => {
    setNotice(message);
    await load();
  };

  const open = groups?.filter(g => !g.locked) ?? [];
  const tops = groups?.filter(g => !g.parentId) ?? [];
  const nameOf = (m: ManagedMember) => m.userName ?? t.deletedUser(m.id);

  return (
    <Box sx={{ display: 'flex', flexDirection: 'column', flex: 1, minHeight: 0 }}>
      <WayMenu><WayMenuItem path="" label={t.myGroups} selected /></WayMenu>
      <PageHeader title={tops.length === 1 ? tops[0].name : t.myGroups}>
        {open.length > 0 && <Button variant="contained" sx={{ flexShrink: 0 }} onClick={() => { setNotice(''); setAdding(true); }}>{t.addPerson}</Button>}
      </PageHeader>

      <Box sx={pageSx}>
        <Stack spacing={2} sx={{ maxWidth: 860 }}>
          <Typography color="textSecondary" sx={{ fontSize: '0.875rem' }}>{tops.length > 1 ? t.myGroupsHintMany : t.myGroupsHint}</Typography>
          <Stack direction="row" useFlexGap spacing={1.5} sx={{ flexWrap: 'wrap' }}>
            <Box sx={{ flex: '1 1 220px', maxWidth: 420 }}>
              <SearchField value={text} onChange={setText} label={t.searchInGroup} />
            </Box>
            {groups && groups.length > 1 && (
              <TextField
                select
                value={group}
                onChange={e => { setGroup(e.target.value); setPage(0); }}
                sx={{ flex: '0 1 260px', '& .MuiOutlinedInput-root': { bgcolor: 'background.paper' } }}
                slotProps={{ select: { displayEmpty: true, 'aria-label': t.group } }}
              >
                <MenuItem value="">{t.allMyGroups}</MenuItem>
                {groups.map(g => <MenuItem key={g.id} value={g.id}>{g.path}</MenuItem>)}
              </TextField>
            )}
          </Stack>

          <ErrorAlerts error={error} onClose={() => setError(null)} />
          {notice && <Alert severity="success" onClose={() => setNotice('')}>{notice}</Alert>}
          {groups?.some(g => g.locked) && <Alert severity="info">{t.lockedGroups}</Alert>}

          <Paper variant="outlined" data-testid="my-members">
            {!members && !error && <LoadingRows />}
            {members?.total === 0 && (
              <EmptyState title={search ? t.nobodyFound : t.noMembers} text={search ? t.nobodyFoundHint : t.noMembersHint} />
            )}
            {members?.items.map(m => (
              <Row key={`${m.id}/${m.groupId}`} avatar={<UserAvatar name={nameOf(m)} />} title={nameOf(m)} text={m.email}>
                {m.admin && <StatusTag>{t.groupAdmin}</StatusTag>}
                {groups && groups.length > 1 && <StatusTag>{m.group}</StatusTag>}
                {m.canChange && (
                  <>
                    {open.length > 1 && m.userName && (
                      <Button variant="outlined" color="inherit" onClick={() => { setNotice(''); setMoving(m); }}>{t.moveMember}</Button>
                    )}
                    <Button variant="outlined" color="inherit" onClick={() => { setNotice(''); setRemoving(m); }}>{t.removeMember}</Button>
                  </>
                )}
              </Row>
            ))}
            {members && <Pager total={members.total} page={page} pageSize={pageSize} onPage={setPage} />}
          </Paper>
        </Stack>
      </Box>

      {adding && (
        <GroupDialog
          title={t.addPerson}
          hint={t.addPersonHint}
          withName
          action={t.addMember}
          groups={open}
          initial={open.some(g => g.id === group) ? group : open[0].id}
          onClose={() => setAdding(false)}
          onSave={async (to, name) => {
            await addMyGroupMember(api, to, name);
            setAdding(false);
            await done(t.personAdded);
          }}
        />
      )}
      {moving && (
        <GroupDialog
          title={t.moveMemberTitle(nameOf(moving))}
          action={t.moveMember}
          groups={open.filter(g => g.id !== moving.groupId)}
          initial={open.find(g => g.id !== moving.groupId)!.id}
          onClose={() => setMoving(null)}
          onSave={async to => {
            await moveMyGroupMember(api, moving.groupId, to, moving.id);
            setMoving(null);
            await done(t.personMoved);
          }}
        />
      )}
      {removing && (
        <ConfirmDialog
          open
          danger
          title={t.removeMemberConfirm(nameOf(removing), removing.group)}
          confirm={t.removeMember}
          onClose={() => setRemoving(null)}
          onConfirm={async () => {
            const member = removing;
            setRemoving(null);
            setError(null);
            try {
              await removeMyGroupMember(api, member.groupId, member.id);
              // The last one of a page: the page before it is the last one now.
              if (members!.items.length === 1 && page > 0) setPage(page - 1);
              await done(t.personRemoved);
            } catch (e) {
              setError(e);
            }
          }}
        >
          <DialogContentText>{t.removePersonText}</DialogContentText>
        </ConfirmDialog>
      )}
    </Box>
  );
}

interface GroupDialogProps {
  title: string;
  hint?: string;
  withName?: boolean;
  action: string;
  groups: ManagedGroup[];
  initial: string;
  onClose: () => void;
  onSave: (group: string, name: string) => Promise<void>;
}

function GroupDialog({ title, hint, withName, action, groups, initial, onClose, onSave }: GroupDialogProps) {
  const { t } = useI18n();
  const [name, setName] = useState('');
  const [group, setGroup] = useState(initial);
  const [error, setError] = useState<unknown>(null);
  const [working, setWorking] = useState(false);

  const save = async () => {
    setError(null);
    setWorking(true);
    try {
      await onSave(group, name.trim());
    } catch (e) {
      setError(withName && e instanceof ApiError && e.status === 404 ? new Error(t.noSuchAccount) : e);
      setWorking(false);
    }
  };

  return (
    <Dialog open onClose={onClose} fullWidth maxWidth="xs">
      <form onSubmit={e => { e.preventDefault(); save(); }}>
        <DialogTitle>{title}</DialogTitle>
        <DialogContent>
          <Stack spacing={2} sx={{ pt: 1 }}>
            {hint && <DialogContentText>{hint}</DialogContentText>}
            <ErrorAlerts error={error} />
            {withName && <TextField autoFocus fullWidth label={t.nameOrEmail} value={name} onChange={e => setName(e.target.value)} />}
            {groups.length > 1 || !withName
              ? (
                <TextField select fullWidth label={t.group} value={group} onChange={e => setGroup(e.target.value)}>
                  {groups.map(g => <MenuItem key={g.id} value={g.id}>{g.path}</MenuItem>)}
                </TextField>
              )
              : null}
          </Stack>
        </DialogContent>
        <DialogActions>
          <Button color="inherit" onClick={onClose}>{t.cancel}</Button>
          <Button type="submit" variant="contained" disabled={working || (withName && !name.trim())}>{action}</Button>
        </DialogActions>
      </form>
    </Dialog>
  );
}
