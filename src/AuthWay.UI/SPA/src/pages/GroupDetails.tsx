import { useCallback, useEffect, useRef, useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Checkbox from '@mui/material/Checkbox';
import DialogContentText from '@mui/material/DialogContentText';
import FormControl from '@mui/material/FormControl';
import FormControlLabel from '@mui/material/FormControlLabel';
import FormGroup from '@mui/material/FormGroup';
import FormLabel from '@mui/material/FormLabel';
import Link from '@mui/material/Link';
import MenuItem from '@mui/material/MenuItem';
import Radio from '@mui/material/Radio';
import RadioGroup from '@mui/material/RadioGroup';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { ConfirmDialog, Section, StatusTag } from '@kododo-dev/way-shell';
import { useShell } from '../components/shell';
import {
  deleteGroup, getGroupMembers, getRoles, setGroupAdmin, setGroupMember, setGroupRoles, updateGroup,
  type GroupMemberPage, type GroupSummary, type RoleSummary, type UserSummary,
} from '../api/api';
import { useCapabilities } from '../context/Capabilities';
import { useI18n } from '../i18n/I18nContext';
import { ancestors, flatten, pathOf, subtreeIds } from '../components/groupTree';
import { ErrorAlerts, NoRows, Pager, Row, UserAvatar, UserPicker } from '../components/parts';
import GroupDialog from './GroupDialog';

const pageSize = 25;

interface GroupDetailsProps {
  group: GroupSummary;
  groups: GroupSummary[];
  onChanged: () => Promise<void>;
  onMove: (parentId: string | null) => Promise<void>;
  onNewSubgroup: () => void;
  onDeleted: () => void;
}

export default function GroupDetails({ group, groups, onChanged, onMove, onNewSubgroup, onDeleted }: GroupDetailsProps) {
  const { api, navigate, wayId } = useShell();
  const capabilities = useCapabilities()!;
  const { t } = useI18n();
  const [roles, setRoles] = useState<RoleSummary[]>([]);
  const [selectedRoles, setSelectedRoles] = useState(group.roles);
  const [members, setMembers] = useState<GroupMemberPage | null>(null);
  const [page, setPage] = useState(0);
  const [editing, setEditing] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const [withSubgroups, setWithSubgroups] = useState(false);
  const [error, setError] = useState<unknown>(null);
  const [notice, setNotice] = useState(false);

  // Only the answer to the latest request counts: a reload of the old page may come after the new one.
  const latest = useRef(0);
  const loadMembers = useCallback(() => {
    const call = ++latest.current;
    return getGroupMembers(api, group.id, page + 1, pageSize).then(
      r => { if (call === latest.current) setMembers(r); },
      e => { if (call === latest.current) setError(e); },
    );
  }, [api, group.id, page]);
  useEffect(() => { loadMembers(); }, [loadMembers]);
  useEffect(() => {
    if (capabilities.roles) getRoles(api).then(setRoles, () => setRoles([]));
  }, [api, capabilities.roles]);

  // Only when the roles themselves change: every reload of the tree brings a new array.
  const savedRoles = group.roles.join('\n');
  useEffect(() => setSelectedRoles(savedRoles ? savedRoles.split('\n') : []), [savedRoles]);

  const run = async (action: () => Promise<void>) => {
    setError(null);
    setNotice(false);
    try {
      await action();
      await Promise.all([onChanged(), loadMembers()]);
      return true;
    } catch (e) {
      setError(e);
      return false;
    }
  };

  const below = subtreeIds(groups, group.id);
  const above = ancestors(groups, group.id);
  const inherited = [...new Set(above.flatMap(g => g.roles))];

  const remove = async (deleteChildren: boolean) => {
    setDeleting(false);
    setError(null);
    try {
      await deleteGroup(api, group.id, deleteChildren);
      onDeleted();
    } catch (e) {
      setError(e);
    }
  };

  return (
    <Stack spacing={2} sx={{ maxWidth: 780 }} data-testid="group">
      <Stack direction="row" spacing={1} useFlexGap sx={{ alignItems: 'center', flexWrap: 'wrap' }}>
        <Box sx={{ flex: '1 1 200px', minWidth: 0 }}>
          <Typography component="h2" sx={{ fontSize: '1.25rem', fontWeight: 600 }}>{group.name}</Typography>
          {above.length > 0 && <Typography variant="body2" color="textSecondary">{pathOf(groups, group.id)}</Typography>}
          {group.description && <Typography variant="body2" sx={{ mt: 0.5 }}>{group.description}</Typography>}
        </Box>
        {capabilities.canEdit && (
          <>
            <Button variant="outlined" color="inherit" onClick={onNewSubgroup}>{t.newSubgroup}</Button>
            <Button variant="outlined" color="inherit" onClick={() => setEditing(true)}>{t.edit}</Button>
            <Button variant="outlined" color="error" onClick={() => { setWithSubgroups(false); setDeleting(true); }}>{t.delete}</Button>
          </>
        )}
      </Stack>

      <ErrorAlerts error={error} />
      {notice && <Alert severity="success" onClose={() => setNotice(false)}>{t.saved}</Alert>}

      <TextField
        select
        label={t.parentGroup}
        disabled={!capabilities.canEdit}
        value={group.parentId ?? ''}
        onChange={e => onMove(e.target.value || null)}
        sx={{ maxWidth: 420, '& .MuiOutlinedInput-root': { bgcolor: 'background.paper' } }}
        slotProps={{ inputLabel: { shrink: true }, select: { displayEmpty: true } }}
      >
        <MenuItem value="">{t.topOfTree}</MenuItem>
        {flatten(groups).filter(n => !below.has(n.group.id)).map(n => (
          <MenuItem key={n.group.id} value={n.group.id}>{pathOf(groups, n.group.id)}</MenuItem>
        ))}
      </TextField>

      {capabilities.roles && (
        <Section title={t.roles}>
          <Typography variant="body2" color="textSecondary" sx={{ mb: 1 }}>{t.groupRolesHint}</Typography>
          <FormGroup row>
            {roles.map(r => (
              <FormControlLabel
                key={r.id}
                control={(
                  <Checkbox
                    checked={selectedRoles.includes(r.name)}
                    disabled={!capabilities.canEdit}
                    onChange={() => setSelectedRoles(s => (s.includes(r.name) ? s.filter(x => x !== r.name) : [...s, r.name]))}
                  />
                )}
                label={r.name}
              />
            ))}
          </FormGroup>
          {inherited.length > 0 && (
            <Typography variant="body2" color="textSecondary" sx={{ mt: 1 }}>{t.inheritedRoles(inherited.join(', '))}</Typography>
          )}
          {capabilities.canEdit && <Button
            sx={{ mt: 1 }}
            variant="outlined"
            color="inherit"
            disabled={[...selectedRoles].sort().join('\n') === [...group.roles].sort().join('\n')}
            onClick={async () => { if (await run(() => setGroupRoles(api, group.id, selectedRoles))) setNotice(true); }}
          >
            {t.saveRoles}
          </Button>}
        </Section>
      )}

      <Section title={t.members} flush>
        <Typography variant="body2" color="textSecondary" sx={{ px: 2.5, pt: 1.5 }}>{t.groupAdminHint}</Typography>
        {capabilities.canEdit && capabilities.listUsers && <AddMember onAdd={user => run(() => setGroupMember(api, group.id, user.id, true))} />}
        <div data-testid="members">
          {members?.items.map(m => {
            const name = m.userName ?? t.deletedUser(m.id);
            return (
              <Row
                key={m.id}
                avatar={<UserAvatar name={name} />}
                title={m.userName
                  ? <Link component="button" onClick={() => navigate(wayId, `user/${encodeURIComponent(m.id)}/access`)}>{name}</Link>
                  : name}
                text={m.email}
              >
                {!capabilities.canEdit
                  ? m.admin && <StatusTag>{t.groupAdmin}</StatusTag>
                  : (m.admin || m.userName) && (
                    <FormControlLabel
                      sx={{ mr: 0 }}
                      label={t.groupAdmin}
                      control={(
                        <Checkbox
                          checked={m.admin}
                          onChange={(_, admin) => run(() => setGroupAdmin(api, group.id, m.id, admin))}
                        />
                      )}
                    />
                  )}
                {capabilities.canEdit && <Button
                  variant="outlined"
                  color="inherit"
                  onClick={async () => {
                    // The last one of a page: the page before it is the last one now.
                    if (await run(() => setGroupMember(api, group.id, m.id, false)) && members.items.length === 1 && page > 0)
                      setPage(page - 1);
                  }}
                >
                  {t.removeMember}
                </Button>}
              </Row>
            );
          })}
          {members?.total === 0 && <NoRows>{t.noMembers}</NoRows>}
        </div>
        {members && <Pager total={members.total} page={page} pageSize={pageSize} onPage={setPage} />}
      </Section>

      {editing && (
        <GroupDialog
          group={group}
          onClose={() => setEditing(false)}
          onSave={async (name, description) => {
            await updateGroup(api, group.id, name, description);
            setEditing(false);
            await onChanged();
          }}
        />
      )}

      <ConfirmDialog
        open={deleting}
        title={t.deleteGroupConfirm(group.name)}
        confirm={t.deleteGroup}
        danger
        onClose={() => setDeleting(false)}
        onConfirm={() => remove(below.size > 1 && withSubgroups)}
      >
        <DialogContentText>{t.deleteGroupText}</DialogContentText>
        {below.size > 1 && (
          <FormControl sx={{ mt: 2 }}>
            <FormLabel>{t.whatWithSubgroups(below.size - 1)}</FormLabel>
            <RadioGroup value={withSubgroups ? 'delete' : 'move'} onChange={(_, v) => setWithSubgroups(v === 'delete')}>
              <FormControlLabel value="move" control={<Radio />} label={t.moveSubgroupsUp} />
              <FormControlLabel value="delete" control={<Radio />} label={t.deleteSubgroups} />
            </RadioGroup>
          </FormControl>
        )}
      </ConfirmDialog>
    </Stack>
  );
}

function AddMember({ onAdd }: { onAdd: (user: UserSummary) => Promise<boolean> }) {
  const { t } = useI18n();
  const [value, setValue] = useState<UserSummary | null>(null);
  return (
    <Stack direction="row" spacing={1} sx={{ p: 2, pb: 1, maxWidth: 560 }}>
      <UserPicker value={value} onChange={setValue} />
      <Button variant="outlined" color="inherit" disabled={!value} onClick={async () => { if (await onAdd(value!)) setValue(null); }}>
        {t.addMember}
      </Button>
    </Stack>
  );
}
