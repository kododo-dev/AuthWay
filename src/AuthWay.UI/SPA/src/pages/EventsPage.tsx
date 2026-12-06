import { useMemo, useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import MenuItem from '@mui/material/MenuItem';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import { PageHeader, Section } from '@kododo-dev/way-shell';
import { useCapabilities } from '../context/Capabilities';
import { useI18n } from '../i18n/I18nContext';
import EventTable from '../components/EventTable';
import { pageSx, dateSx } from '../components/parts';

/** Midnight of a date input, in the browser's time zone; some days later for the end of a range. */
function midnight(date: string, plusDays = 0): string | null {
  if (!date) return null;
  const day = new Date(`${date}T00:00:00`);
  day.setDate(day.getDate() + plusDays);
  return day.toISOString();
}

export default function EventsPage() {
  const capabilities = useCapabilities()!;
  const { t } = useI18n();
  const [category, setCategory] = useState('');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const query = useMemo(
    () => ({ category: category || null, from: midnight(from), to: midnight(to, 1) }),
    [category, from, to],
  );

  if (!capabilities.events) return <Alert severity="info" sx={{ m: 3 }}>{t.noEventsSupport}</Alert>;

  return (
    <Box sx={{ display: 'flex', flexDirection: 'column', flex: 1, minHeight: 0 }}>
      <PageHeader title={t.events} />
      <Box sx={pageSx}>
        <Stack
          direction={{ xs: 'column', sm: 'row' }}
          spacing={1.5}
          sx={{ pt: 1, mb: 2, '& .MuiOutlinedInput-root': { bgcolor: 'background.paper' } }}
        >
          <TextField
            select
            size="small"
            label={t.category}
            value={category}
            onChange={e => setCategory(e.target.value)}
            sx={{ minWidth: 220 }}
            slotProps={{ inputLabel: { shrink: true }, select: { displayEmpty: true } }}
          >
            <MenuItem value="">{t.anyCategory}</MenuItem>
            {Object.entries(t.eventCategories).map(([value, name]) => <MenuItem key={value} value={value}>{name}</MenuItem>)}
          </TextField>
          <TextField size="small" type="date" sx={dateSx} label={t.from} value={from} onChange={e => setFrom(e.target.value)} slotProps={{ inputLabel: { shrink: true } }} />
          <TextField size="small" type="date" sx={dateSx} label={t.to} value={to} onChange={e => setTo(e.target.value)} slotProps={{ inputLabel: { shrink: true } }} />
        </Stack>
        <Section flush><EventTable query={query} /></Section>
      </Box>
    </Box>
  );
}
