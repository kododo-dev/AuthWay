import { useParams } from 'react-router-dom';
import { WayMenu, WayMenuItem } from '@kododo-dev/way-shell';
import { useCapabilities } from '../context/Capabilities';
import { useI18n } from '../i18n/I18nContext';

// AuthWay's pages in the shell's side menu; paths are relative to the Way's root.
export default function SideMenu() {
  const capabilities = useCapabilities();
  const { t } = useI18n();
  const path = useParams()['*'] ?? '';
  // A user's page and the users of a role belong to the accounts.
  const section = path.startsWith('user/') || path.startsWith('role/') ? 'users'
    : ['users', 'roles', 'groups', 'events', 'apps', 'settings'].find(x => path === x || path.startsWith(`${x}/`)) ?? '';

  const items = [
    { path: '', label: t.overview, show: true },
    { path: 'users', label: t.accounts, show: true },
    { path: 'groups', label: t.groups, show: capabilities?.groups },
    { path: 'roles', label: capabilities?.permissions ? t.rolesAndPermissions : t.roles, show: capabilities?.roles },
    { path: 'events', label: t.events, show: capabilities?.events },
    { path: 'apps', label: t.connectedApps, show: capabilities?.applications },
    { path: 'settings', label: t.loginSettings, show: capabilities?.loginSettings },
  ];

  return (
    <WayMenu>
      {items.filter(i => i.show).map(i => <WayMenuItem key={i.path} path={i.path} label={i.label} selected={section === i.path} />)}
    </WayMenu>
  );
}
