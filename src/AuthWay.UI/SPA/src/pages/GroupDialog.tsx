import { useState } from 'react';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import type { GroupSummary } from '../api/api';
import { useI18n } from '../i18n/I18nContext';
import { fieldErrors, messagesOf } from '../components/errors';

interface GroupDialogProps {
  group?: GroupSummary;
  onClose: () => void;
  onSave: (name: string, description: string) => Promise<void>;
}

export default function GroupDialog({ group, onClose, onSave }: GroupDialogProps) {
  const { t } = useI18n();
  const [name, setName] = useState(group?.name ?? '');
  const [description, setDescription] = useState(group?.description ?? '');
  const [error, setError] = useState<unknown>(null);
  const [saving, setSaving] = useState(false);

  const submit = async () => {
    setError(null);
    setSaving(true);
    try {
      await onSave(name, description);
    } catch (e) {
      setError(e);
      setSaving(false);
    }
  };

  const general = !!error && !fieldErrors(error, 'name') && !fieldErrors(error, 'description');

  return (
    <Dialog open onClose={onClose} fullWidth maxWidth="xs">
      <DialogTitle>{group ? t.editGroup : t.newGroup}</DialogTitle>
      <DialogContent>
        <Stack spacing={2} sx={{ pt: 1 }}>
          {general && <Alert severity="error">{messagesOf(error, t.loadError).join(' ')}</Alert>}
          <TextField
            autoFocus
            label={t.groupName}
            value={name}
            onChange={e => setName(e.target.value)}
            error={!!fieldErrors(error, 'name')}
            helperText={fieldErrors(error, 'name')}
            slotProps={{ htmlInput: { 'data-testid': 'group-name' } }}
          />
          <TextField
            label={t.description}
            multiline
            minRows={2}
            value={description}
            onChange={e => setDescription(e.target.value)}
            error={!!fieldErrors(error, 'description')}
            helperText={fieldErrors(error, 'description')}
          />
        </Stack>
      </DialogContent>
      <DialogActions sx={{ px: 3, pb: 2.5 }}>
        <Button variant="outlined" color="inherit" onClick={onClose}>{t.cancel}</Button>
        <Button variant="contained" onClick={submit} disabled={saving || !name.trim()}>{group ? t.save : t.create}</Button>
      </DialogActions>
    </Dialog>
  );
}
