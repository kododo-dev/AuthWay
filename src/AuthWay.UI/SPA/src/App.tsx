import { Route, Routes, useParams } from 'react-router-dom';
import Alert from '@mui/material/Alert';
import { CapabilitiesProvider } from './context/Capabilities';
import { useShell } from './components/shell';
import AccessNotice from './components/AccessNotice';
import { ConfirmProvider } from './components/shell';
import SideMenu from './components/SideMenu';
import UsersPage from './pages/UsersPage';
import UserPage from './pages/UserPage';
import AppPage from './pages/AppPage';
import AppsPage from './pages/AppsPage';
import EventsPage from './pages/EventsPage';
import GroupsPage from './pages/GroupsPage';
import LoginSettingsPage from './pages/LoginSettingsPage';
import MyGroupsPage from './pages/MyGroupsPage';
import OverviewPage from './pages/OverviewPage';
import RolesPage from './pages/RolesPage';
import { useI18n } from './i18n/I18nContext';

// The panel inside Way.Shell: the shell provides the router, theme, language and layout; the views go by what the
// application's Identity supports.
function App() {
  const { t } = useI18n();
  const { wayId } = useShell();
  // The administrators of groups have a page of their own, apart from the panel.
  if (wayId === 'my-groups') return <ConfirmProvider><MyGroupsPage /></ConfirmProvider>;
  return (
    <ConfirmProvider>
      <CapabilitiesProvider>
        {failed => failed
          ? <Alert severity="error" sx={{ m: 3 }}>{t.loadError}</Alert>
          : <Views />}
      </CapabilitiesProvider>
    </ConfirmProvider>
  );
}

function Views() {
  return (
    <>
      <SideMenu />
      <AccessNotice />
      <Routes>
        <Route path="roles" element={<RolesPage />} />
        <Route path="roles/:roleId" element={<RolesPage />} />
        <Route path="settings" element={<LoginSettingsPage />} />
        <Route path="apps" element={<AppsPage />} />
        <Route path="apps/app/:id" element={<AppPage />} />
        <Route path="apps/:tab" element={<AppsPage />} />
        <Route path="events" element={<EventsPage />} />
        <Route path="groups" element={<GroupsPage />} />
        <Route path="groups/:group" element={<GroupsPage />} />
        <Route path="users" element={<UsersPage />} />
        <Route path="users/:filter" element={<UsersPage />} />
        <Route path="role/:role" element={<UsersPage />} />
        <Route path="role/:role/:filter" element={<UsersPage />} />
        <Route path="user/:id" element={<UserRoute />} />
        <Route path="user/:id/:tab" element={<UserRoute />} />
        <Route path="*" element={<OverviewPage />} />
      </Routes>
    </>
  );
}

// Another user, another state.
function UserRoute() {
  const id = useParams().id;
  return <UserPage key={id} />;
}

export default App;
