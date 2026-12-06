import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Typography from '@mui/material/Typography';
import { useI18n } from '../i18n/I18nContext';

interface SaveBarProps {
  changes: number;
  saving?: boolean;
  /** E.g. while a number is empty. */
  canSave?: boolean;
  onDiscard: () => void;
  onSave: () => void;
}

/** Under the page while something is not saved, as in ConfigWay and CultureWay. */
export default function SaveBar({ changes, saving = false, canSave = true, onDiscard, onSave }: SaveBarProps) {
  const { t } = useI18n();
  if (changes === 0) return null;
  return (
    <Box
      role="region"
      aria-label={t.unsavedChanges}
      sx={{
        display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 1, flexShrink: 0,
        mx: { xs: 2, md: 3.5 }, mb: { xs: 2, md: 2.5 }, px: 2, py: 1,
        border: 1, borderColor: 'divider', borderRadius: '10px', bgcolor: 'background.paper', boxShadow: '0 4px 16px rgba(0,0,0,0.08)',
      }}
    >
      <Box component="span" aria-hidden sx={{ width: 8, height: 8, borderRadius: '50%', bgcolor: 'primary.main' }} />
      <Typography sx={{ flex: { xs: '1 1 80%', sm: '1 1 160px' }, fontSize: '0.875rem', fontWeight: 500 }}>
        {`${t.unsavedChanges}: ${changes}`}
      </Typography>
      <Button variant="outlined" color="inherit" disabled={saving} onClick={onDiscard}>{t.discard}</Button>
      <Button variant="contained" disabled={saving || !canSave} onClick={onSave}>{saving ? t.saving : t.save}</Button>
    </Box>
  );
}
