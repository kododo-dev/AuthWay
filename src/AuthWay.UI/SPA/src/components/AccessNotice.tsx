import { useEffect, useState } from 'react';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import { useCapabilities } from '../context/Capabilities';
import { useI18n } from '../i18n/I18nContext';

/** Above every page: on whose account the user is, or that they may only look. */
export default function AccessNotice() {
  const capabilities = useCapabilities()!;
  const { t } = useI18n();
  const acting = capabilities.actingAs;
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (!acting) return;
    const timer = setInterval(() => setNow(Date.now()), 15000);
    return () => clearInterval(timer);
  }, [acting]);

  const sx = { flexShrink: 0, mx: { xs: 2, md: 3.5 }, mt: 2 };
  if (acting) {
    const left = Math.max(0, Math.ceil((new Date(acting.endsAt).getTime() - now) / 60000));
    return (
      <Alert
        severity="warning"
        sx={sx}
        data-testid="acting-as"
        action={(
          <form method="post" action={acting.endUrl}>
            <Button type="submit" size="small" variant="outlined" color="inherit">{t.backToMyAccount}</Button>
          </form>
        )}
      >
        {t.actingAs(acting.userName ?? '', left)}
      </Alert>
    );
  }
  return capabilities.canEdit ? null : <Alert severity="info" sx={sx} data-testid="view-only">{t.viewOnly}</Alert>;
}
