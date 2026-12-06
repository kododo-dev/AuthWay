import { useState } from 'react';
import { useShell } from '../components/shell';
import { createPasswordLink, sendPasswordLink, type UserDetails } from '../api/api';
import { useCapabilities } from '../context/Capabilities';
import { useI18n } from '../i18n/I18nContext';

/** The main way to let a user set a password: by email when the application sends emails, else a link to pass on. */
export function usePasswordLink(details: UserDetails | null, run: (action: () => Promise<void>, done: string) => Promise<void>) {
  const { api } = useShell();
  const capabilities = useCapabilities()!;
  const { t } = useI18n();
  const [link, setLink] = useState<string | null>(null);

  if (!details || !capabilities.accountPages || !capabilities.canEdit) return { link: null, label: '', start: null, create: null };
  const id = details.user.id;
  const create = () => run(async () => setLink((await createPasswordLink(api, id)).link), t.linkCreated);
  const mail = capabilities.sendEmails && !!details.user.email;
  return {
    link,
    label: mail ? t.sendPasswordLink : t.createPasswordLink,
    start: mail ? () => run(() => sendPasswordLink(api, id), t.emailSent) : create,
    /** Also without the email, when emails are the main way. */
    create: mail ? create : null,
  };
}
