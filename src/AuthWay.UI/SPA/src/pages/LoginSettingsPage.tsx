import { useEffect, useState, type ReactNode } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Stack from '@mui/material/Stack';
import Switch from '@mui/material/Switch';
import TextField from '@mui/material/TextField';
import { LoadingRows, PageHeader, Section } from '@kododo-dev/way-shell';
import { getLoginSettings, saveLoginSettings, type LoginSettings, type LoginSettingsInfo } from '../api/api';
import { useCapabilities } from '../context/Capabilities';
import { useI18n } from '../i18n/I18nContext';
import { fieldErrors } from '../components/errors';
import { ErrorAlerts, Row, pageSx } from '../components/parts';
import { useShell } from '../components/shell';
import SaveBar from '../components/SaveBar';

const numbers = ['passwordLength', 'maxFailedAttempts', 'lockoutMinutes', 'reauthenticationMinutes'] as const;
type NumberField = typeof numbers[number];

// The numbers as typed, so that a field may be empty for a while.
type Values = Omit<LoginSettings, NumberField> & Record<NumberField, string>;

const toValues = (s: LoginSettings): Values => ({
  ...s,
  passwordLength: String(s.passwordLength),
  maxFailedAttempts: String(s.maxFailedAttempts),
  lockoutMinutes: String(s.lockoutMinutes),
  reauthenticationMinutes: String(s.reauthenticationMinutes),
});

export default function LoginSettingsPage() {
  const { api } = useShell();
  const capabilities = useCapabilities()!;
  const { t } = useI18n();
  const [info, setInfo] = useState<LoginSettingsInfo | null>(null);
  const [values, setValues] = useState<Values | null>(null);
  const [error, setError] = useState<unknown>(null);
  const [saved, setSaved] = useState(false);
  const [saving, setSaving] = useState(false);
  const readOnly = !capabilities.canEdit;

  const show = (i: LoginSettingsInfo) => {
    setInfo(i);
    setValues(toValues(i.settings));
  };
  useEffect(() => { getLoginSettings(api).then(show, setError); }, [api]);

  const set = (patch: Partial<Values>) => {
    setSaved(false);
    setValues(v => v && { ...v, ...patch });
  };

  const save = async () => {
    setError(null);
    setSaved(false);
    setSaving(true);
    try {
      const v = values!;
      await saveLoginSettings(api, {
        ...v,
        passwordLength: Number(v.passwordLength),
        maxFailedAttempts: Number(v.maxFailedAttempts),
        lockoutMinutes: Number(v.lockoutMinutes),
        reauthenticationMinutes: Number(v.reauthenticationMinutes),
      });
      show(await getLoginSettings(api));
      setSaved(true);
    } catch (e) {
      setError(e);
    } finally {
      setSaving(false);
    }
  };

  const discard = () => {
    setError(null);
    if (info) setValues(toValues(info.settings));
  };

  const toggle = (title: string, text: ReactNode, checked: boolean, onChange: (on: boolean) => void, disabled = false) => (
    <Row title={title} text={text}>
      <Switch
        checked={checked}
        disabled={readOnly || disabled}
        onChange={e => onChange(e.target.checked)}
        slotProps={{ input: { 'aria-label': title } }}
      />
    </Row>
  );

  const number = (field: NumberField, label: string, help: string) => (
    <TextField
      type="number"
      label={label}
      value={values![field]}
      disabled={readOnly}
      onChange={e => set({ [field]: e.target.value })}
      error={!!fieldErrors(error, field)}
      helperText={fieldErrors(error, field) ?? help}
    />
  );

  const initial = info && toValues(info.settings);
  const changes = !initial || !values ? 0
    : (Object.keys(values) as (keyof Values)[]).filter(k => JSON.stringify(values[k]) !== JSON.stringify(initial[k])).length;
  const incomplete = !values || numbers.some(n => !/^\d+$/.test(values[n]));

  return (
    <Box sx={{ display: 'flex', flexDirection: 'column', flex: 1, minHeight: 0 }}>
      <PageHeader title={t.loginSettings} />
      <Box sx={pageSx}>
        <Stack spacing={2} sx={{ maxWidth: 820 }}>
          <ErrorAlerts error={error} />
          {saved && <Alert severity="success" onClose={() => setSaved(false)}>{t.settingsSaved}</Alert>}
          {!values && !error && <LoadingRows />}
          {info && values && (
            <>
              {(values.allowRegistration !== null || capabilities.email) && (
                <Section title={t.newAccounts} flush>
                  {values.allowRegistration !== null
                    && toggle(t.allowRegistration, t.allowRegistrationText, values.allowRegistration, on => set({ allowRegistration: on }))}
                  {capabilities.email && toggle(
                    t.requireConfirmedEmail,
                    info.confirmationFixed ? t.setInCode : !info.canSend && !info.settings.requireConfirmedEmail ? t.needsMail : t.requireConfirmedEmailText,
                    values.requireConfirmedEmail || info.confirmationFixed,
                    on => set({ requireConfirmedEmail: on }),
                    info.confirmationFixed || (!info.canSend && !info.settings.requireConfirmedEmail),
                  )}
                  {values.allowDeletion !== null
                    && toggle(t.allowDeletion, t.allowDeletionText, values.allowDeletion, on => set({ allowDeletion: on }))}
                </Section>
              )}

              <Section title={t.passwordsAndLocks}>
                <Box sx={{ display: 'grid', gridTemplateColumns: { sm: '1fr 1fr' }, gap: 2 }}>
                  {number('passwordLength', t.passwordLength, t.passwordLengthText)}
                  {number('maxFailedAttempts', t.maxFailedAttempts, t.maxFailedAttemptsText)}
                  {number('lockoutMinutes', t.lockoutMinutes, t.inMinutes)}
                  {number('reauthenticationMinutes', t.reauthenticationMinutes, t.reauthenticationMinutesText)}
                </Box>
              </Section>

              {(values.passkeys !== null || info.providers.length > 0) && (
                <Section title={t.waysToSignIn} flush>
                  {values.passkeys !== null && toggle(t.passkeys, t.passkeysText, values.passkeys, on => set({ passkeys: on }))}
                  {info.providers.map(p => (
                    <div key={p.name}>
                      {toggle(p.title, t.externalProvider, !values.disabledProviders.includes(p.name), on => set({
                        disabledProviders: (on ? values.disabledProviders.filter(x => x !== p.name) : [...values.disabledProviders, p.name]).sort(),
                      }))}
                    </div>
                  ))}
                </Section>
              )}
            </>
          )}
        </Stack>
      </Box>
      {!readOnly && <SaveBar changes={changes} saving={saving} canSave={!incomplete} onDiscard={discard} onSave={() => void save()} />}
    </Box>
  );
}
