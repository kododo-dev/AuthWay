// Browser scenarios of the panel in Way.Shell, against the running demo (Production, AllowAnonymous):
//   node check.mjs http://localhost:5093 [chrome|msedge] [screenshots-dir]
// Needs the playwright package (npm i --no-save playwright). Changes the demo's data: creates a user and a role.
import { chromium } from 'playwright';

const base = process.argv[2].replace(/\/$/, '');
const channel = process.argv[3] ?? 'chrome';
const shots = process.argv[4];
const browser = await chromium.launch({ channel });
const results = [];
const record = (name, ok, detail = '') => results.push({ name, ok, detail });
const visible = (l) => l.first().waitFor({ timeout: 10000 }).then(() => true, () => false);
const shot = async (page, name) => { if (shots) await page.screenshot({ path: `${shots}/${name}.png`, fullPage: true }); };

const context = await browser.newContext({ locale: 'en-US', colorScheme: 'light', viewport: { width: 1360, height: 860 } });
const page = await context.newPage();
const errors = [];
page.on('pageerror', (e) => errors.push(e.message));
page.on('console', (m) => { if (m.type() === 'error' && !m.text().startsWith('Failed to load resource')) errors.push(m.text()); });
page.on('response', (r) => { if (r.status() >= 500) errors.push(`${r.status()} ${r.url()}`); });

const rows = () => page.getByTestId('users').getByTestId('user-name');
const search = () => page.getByLabel('Search by name or email');
// A row opens the side panel, the button there the full profile.
const openProfile = async (name, tab) => {
  await search().fill(name);
  await page.waitForTimeout(800);
  await rows().first().click();
  await page.getByTestId('user-panel').getByRole('button', { name: 'Full profile' }).click();
  if (tab) await page.getByRole('tab', { name: tab }).click();
};
// The panel asks who one is before an important change.
const confirmWho = async (password) => {
  const dialog = page.getByRole('dialog').filter({ hasText: 'First confirm that it is you' });
  const asked = await visible(dialog);
  await dialog.getByLabel('Password').fill(password);
  await dialog.getByRole('button', { name: 'Confirm', exact: true }).click();
  return asked;
};
const suffix = Date.now().toString(36);

await page.goto(`${base}/auth/`);
record('panel opens on the overview', await visible(page.getByRole('heading', { name: 'Overview' })));
record('overview tiles', await visible(page.getByTestId('tiles').getByText('Need attention')) && await visible(page.getByTestId('tiles').getByText('Sign-ins, 24 h')));
await shot(page, '00-overview');
await page.getByTestId('way-menu').getByText('Accounts').click();
record('panel opens in the shell', await visible(page.getByRole('heading', { name: 'Accounts' })));
record('users listed', await visible(rows()));
record('roles in the side menu', await visible(page.getByTestId('way-menu').getByText('Roles')));
await shot(page, '01-users');

await search().fill('anna');
await page.waitForTimeout(800);
const names = await rows().allInnerTexts();
record('search narrows the list', names.length > 0 && names.every(n => n.includes('anna')), names.join(', '));

await search().fill('no such user');
record('empty list offers to clear the filters', await visible(page.getByRole('button', { name: 'Clear the filters' })));
await page.getByRole('button', { name: 'Clear the filters' }).click();
record('filters cleared', await visible(rows()));
await page.getByRole('button', { name: /Need attention: \d+/ }).click();
await page.waitForTimeout(800);
const attention = await page.getByTestId('users').getByText(/^(Locked|Email not confirmed)$/).count();
record('users that need attention', attention > 0 && attention >= await rows().count());
await rows().first().click();
record('side panel', await visible(page.getByTestId('user-panel').getByText('Second factor')));
await shot(page, '01b-panel');
await page.getByTestId('user-panel').getByRole('button', { name: 'Close' }).click();
await page.getByRole('button', { name: /Need attention/ }).click();

await page.getByRole('button', { name: 'Add a user' }).click();
await page.getByTestId('new-user-name').fill(`e2e.${suffix}`);
await page.getByLabel('Password').fill('short');
await page.getByTestId('create-user').click();
record('password rules shown', await visible(page.getByText(/at least 6 characters|Passwords must/)));
await page.getByLabel('Password').fill('E2e-Passw0rd!');
await page.getByTestId('create-user').click();
record('created user opens', await visible(page.getByRole('heading', { name: `e2e.${suffix}` })));

await page.getByRole('tab', { name: 'Security' }).click();
await page.getByRole('button', { name: 'Lock' }).click();
await page.getByTestId('lock').click();
record('user locked', await visible(page.getByTestId('lock-state').getByText('Locked until unlocked')));
await shot(page, '02-user');
await page.getByRole('button', { name: 'Unlock' }).first().click();
record('user unlocked', await visible(page.getByTestId('lock-state').getByText('Not locked')));

await page.getByRole('tab', { name: 'Access' }).click();
await page.getByRole('button', { name: 'Add a role' }).click();
await page.getByRole('menuitem', { name: 'Editor' }).click();
record('role given', await visible(page.getByTestId('user-roles').getByText('Editor')));

await page.getByTestId('way-menu').getByText('Roles').click();
record('roles page', await visible(page.getByTestId('roles').getByText('Editor')));
await page.getByRole('button', { name: 'New role' }).click();
await page.getByTestId('role-name').fill(`E2E ${suffix}`);
await page.getByRole('button', { name: 'Create' }).click();
record('created role opens', await visible(page.getByTestId('role').getByRole('heading', { name: `E2E ${suffix}` })));
await shot(page, '03-roles');

// Permissions, groups, and what they give a signed-in user of the demo.
record('permissions of the role', await visible(page.getByTestId('permissions').getByText('See orders')));
const box = page.getByRole('switch', { name: 'See orders' });
await box.check();
await page.waitForTimeout(800);
await page.reload();
record('permission saved', await visible(page.getByTestId('permissions')) && await box.isChecked());
await page.getByTestId('role').getByRole('button', { name: 'Add', exact: true }).click();
await page.getByRole('dialog').getByLabel('Search by name or email').fill(`e2e.${suffix}`);
await page.getByRole('option', { name: `e2e.${suffix}` }).click();
await page.getByRole('button', { name: 'Give', exact: true }).click();
record('role given to a user', await visible(page.getByTestId('role-members').getByText(`e2e.${suffix}`, { exact: true })));
await page.getByRole('button', { name: `Revoke from e2e.${suffix}` }).click();
await page.getByRole('dialog').getByRole('button', { name: 'Revoke' }).click();
record('role revoked', await visible(page.getByText('Nobody has this role.')));
await page.getByTestId('roles').getByText('Admin', { exact: true }).click();
await page.getByTestId('role').getByRole('heading', { name: 'Admin', exact: true }).waitFor();
record('admin has all, locked', await box.isChecked() && await box.isDisabled());
await shot(page, '04-permissions');

await page.getByTestId('way-menu').getByText('Groups', { exact: true }).click();
await page.getByRole('button', { name: 'New group' }).click();
await page.getByTestId('group-name').fill(`Company ${suffix}`);
await page.getByRole('button', { name: 'Create' }).click();
record('group created', await visible(page.getByTestId('group').getByRole('heading', { name: `Company ${suffix}` })));
await page.getByRole('button', { name: 'New subgroup' }).click();
await page.getByTestId('group-name').fill(`Branch ${suffix}`);
await page.getByRole('button', { name: 'Create' }).click();
record('subgroup created', await visible(page.getByTestId('group').getByText(`Company ${suffix} > Branch ${suffix}`)));

await page.getByTestId('group').getByLabel('Search by name or email').fill(`e2e.${suffix}`);
await page.getByRole('option', { name: `e2e.${suffix}` }).click();
await page.getByRole('button', { name: 'Add', exact: true }).click();
record('member added', await visible(page.getByTestId('members').getByText(`e2e.${suffix}`, { exact: true })));

await page.getByTestId('groups').getByText(`Company ${suffix}`).click();
await page.getByTestId('group').getByLabel(`E2E ${suffix}`).check();
await page.getByRole('button', { name: 'Save roles' }).click();
record('group role saved', await visible(page.getByText('Saved.')));
await page.getByTestId('groups').getByText(`Branch ${suffix}`).click();
record('role inherited', await visible(page.getByText(`Inherited from the groups above: E2E ${suffix}`)));
await shot(page, '05-groups');

await page.getByTestId('members').getByText(`e2e.${suffix}`, { exact: true }).click();
record('permission explained', await visible(
  page.getByTestId('user-permissions').getByText(`Because of the role E2E ${suffix} (from the group Company ${suffix}`)));
await shot(page, '06-user-access');

await page.goto(`${base}/`);
const signIn = async () => (await page.request.post(`${base}/sign-in`, { form: { user: `e2e.${suffix}` } })).ok();
record('signed in', await signIn());
await page.reload();
record('role from the group in claims', (await page.locator('#roles').innerText()).includes(`E2E ${suffix}`));
record('permitted page opens', (await page.request.get(`${base}/orders`)).status() === 200);
record('other page is forbidden', (await page.request.get(`${base}/invoices`)).status() === 403);

// Dragging the subgroup to the top of the tree takes the inherited role, and the permission, away.
await page.goto(`${base}/auth/#/groups`);
const node = page.getByTestId('groups').getByText(`Branch ${suffix}`);
await node.waitFor();
await node.hover();
await page.mouse.down();
await page.mouse.move(400, 500, { steps: 5 });
const top = page.getByText('Drop here to move to the top of the tree');
record('drop zone shown', await visible(top));
await top.hover();
await top.hover();
await page.mouse.up();
record('asks for the password before an important change', await confirmWho('E2e-Passw0rd!'));
await page.waitForTimeout(1000);
record('permission gone at once', (await page.request.get(`${base}/orders`)).status() === 403);

await page.getByTestId('groups').getByText(`Company ${suffix}`).click();
await page.getByTestId('group').getByRole('button', { name: 'Delete' }).click();
await page.getByRole('dialog').getByRole('button', { name: 'Delete the group' }).click();
record('group deleted', await page.getByTestId('groups').getByText(`Company ${suffix}`).waitFor({ state: 'detached', timeout: 10000 }).then(() => true, () => false));

// Sessions: the demo page is signed in, the panel ends its session.
await page.goto(`${base}/auth/#/users`);
await openProfile(`e2e.${suffix}`, 'History');
record('history of the user', await visible(page.getByTestId('events').getByText('Signed in', { exact: true })));
await page.getByRole('tab', { name: 'Security' }).click();
record('session listed', await visible(page.getByTestId('sessions').getByText('This session')));
await shot(page, '07-sessions');
await page.getByTestId('sessions').getByRole('button', { name: 'End' }).click();
record('session ended in the list', await visible(page.getByText('No active sessions.')));
await page.goto(`${base}/`);
record('signed out at once', (await page.locator('#user').innerText()) === 'nobody');

await page.goto(`${base}/auth/#/events`);
record('events page', await visible(page.getByTestId('events').getByText('Session ended').first()));
record('time of an event relative, exact in the tooltip', /ago|now/.test(await page.getByTestId('event').first().locator('time').innerText())
  && !!await page.getByTestId('event').first().locator('time').getAttribute('title'));
await page.getByLabel('Category').click();
await page.getByRole('option', { name: 'Groups' }).click();
record('events filtered', await visible(page.getByTestId('events').getByText('Group deleted').first())
  && await page.getByTestId('events').getByText('Session ended').first().waitFor({ state: 'detached', timeout: 5000 }).then(() => true, () => false));
await shot(page, '08-events');

// Account pages: registration, a passkey on a virtual authenticator, a password link from the panel.
const email = `e2e.${suffix}@example.com`;
await page.goto(`${base}/account/register?returnUrl=%2Faccount%2Fprofile`);
await page.getByLabel('Email').fill(email);
await page.getByLabel('New password').fill('Passw0rd!');
await page.getByLabel('Repeat the password').fill('Passw0rd!');
await page.getByRole('button', { name: 'Create an account' }).click();
record('registered and signed in', await visible(page.getByRole('heading', { name: 'Profile' })));
await shot(page, '09-profile');

const cdp = await page.context().newCDPSession(page);
await cdp.send('WebAuthn.enable');
await cdp.send('WebAuthn.addVirtualAuthenticator', {
  options: { protocol: 'ctap2', transport: 'internal', hasResidentKey: true, hasUserVerification: true, isUserVerified: true, automaticPresenceSimulation: true },
});
await page.goto(`${base}/account/passkeys`);
await page.getByLabel('Name').fill('Laptop');
await page.getByLabel('Current password').last().fill('wrong');
await page.getByRole('button', { name: 'Add a passkey' }).click();
record('passkey needs the password', await visible(page.getByText('The password is wrong.')));
await page.getByLabel('Current password').last().fill('Passw0rd!');
await page.getByRole('button', { name: 'Add a passkey' }).click();
record('passkey added', await visible(page.getByText('Laptop')));
await shot(page, '10-passkeys');
await page.goto(`${base}/account`);
record('overview of the account', await visible(page.getByRole('heading', { name: 'How you sign in' })) && await visible(page.getByText('Laptop')));
await shot(page, '09b-overview');
await page.getByRole('button', { name: 'Sign out' }).click();
await page.waitForURL(`${base}/`);
await page.goto(`${base}/account/login?returnUrl=%2Faccount%2Ftwo-factor`);
await shot(page, '11-login');
await page.getByRole('button', { name: 'Sign in with a passkey' }).click();
record('signed in with the passkey', await visible(page.locator('.qr svg')));
await shot(page, '12-two-factor');

await page.goto(`${base}/auth/#/users`);
await openProfile(email);
await page.getByRole('button', { name: 'Create a link to set the password' }).click();
await shot(page, '13-confirm');
record('asks for the password, or a passkey', await visible(page.getByRole('button', { name: 'Use a passkey' })));
await page.getByRole('button', { name: 'Use a passkey' }).click();
const link = await page.getByTestId('password-link').inputValue();
record('password link created', link.startsWith(`${base}/account/reset-password?`));
await page.goto(link);
await page.getByLabel('New password').fill('N3w-Passw0rd!');
await page.getByLabel('Repeat the password').fill('N3w-Passw0rd!');
await page.getByRole('button', { name: 'Set the password' }).click();
record('password set with the link', await visible(page.getByText('The password is set.')));

await page.goto(`${base}/auth/#/users`);
await openProfile(`e2e.${suffix}`);
await page.getByRole('button', { name: 'More actions' }).click();
await page.getByRole('menuitem', { name: 'Delete the account' }).click();
const remove = page.getByRole('dialog').getByRole('button', { name: 'Delete the account' });
record('deleting waits for the name', await remove.isDisabled());
await page.getByRole('dialog').getByRole('textbox').fill(`e2e.${suffix}`);
await remove.click();
record('asks again after a new password', await confirmWho('N3w-Passw0rd!'));
record('user deleted', await visible(page.getByRole('heading', { name: 'Accounts' })));

// On someone else's account, then back; and the settings of signing in.
await page.goto(`${base}/`);
await page.getByLabel('User').selectOption('anna.nowak');
await page.getByRole('button', { name: 'Sign in as this user' }).click();
await page.goto(`${base}/auth/#/users`);
await page.reload();
await openProfile('tomasz');
const emma = await page.getByRole('heading', { level: 1 }).innerText();
await page.getByRole('button', { name: 'More actions' }).click();
await page.getByRole('menuitem', { name: 'Sign in as this person' }).click();
await page.getByLabel('Reason').fill('e2e');
await shot(page, '14-impersonate');
await page.getByRole('button', { name: 'Enter', exact: true }).click();
record('asks before entering an account', await confirmWho('Demo-Passw0rd!'));
record('bar in the application', await visible(page.locator('#authway-impersonation').getByText(/You see the application as/)));
await shot(page, '15-acting');
await page.goto(`${base}/account`);
record('someone else\'s account is only to look at', await visible(page.getByText(/On someone else/)) && !await page.getByRole('link', { name: 'Edit' }).isVisible());
await shot(page, '16-account');
await page.goto(`${base}/auth/#/users`);
record('panel says whose account it is', await visible(page.getByTestId('acting-as')) && !await page.getByRole('button', { name: 'Add a user' }).isVisible());
await shot(page, '17-panel');
await page.getByRole('button', { name: 'Back to my account' }).click();
record('back on the own account', await visible(page.getByRole('heading', { level: 1, name: emma.split('\n').pop() })));
await page.goto(`${base}/`);
record('signed in as before', (await page.locator('#user').innerText()) === 'anna.nowak');

await page.goto(`${base}/auth/#/settings`);
await page.reload();
const passkeys = page.getByRole('switch', { name: 'Passkeys' });
await visible(passkeys);
await passkeys.click();
await page.getByLabel('Shortest password').fill('3');
record('bar of unsaved changes', await visible(page.getByRole('region', { name: 'Unsaved changes' }).getByText('Unsaved changes: 2')));
await page.getByRole('button', { name: 'Save' }).click();
record('asks again after a new sign-in', await confirmWho('Demo-Passw0rd!'));
record('wrong number refused', await visible(page.getByText('Give a number from 6 to 128.').first()));
await page.getByLabel('Shortest password').fill('9');
await page.getByRole('button', { name: 'Save' }).click();
record('settings saved', await visible(page.getByText('The settings are saved')));
await shot(page, '18-settings');
const anonymous = await browser.newContext();
record('passkeys off at once', !(await (await anonymous.request.get(`${base}/account/login`)).text()).includes('data-passkey'));
await anonymous.close();
await passkeys.click();
await page.getByLabel('Shortest password').fill('6');
await page.getByRole('button', { name: 'Save' }).click();
await visible(page.getByText('The settings are saved'));

// On a phone a row opens the profile at once, and nothing is wider than the screen.
await page.setViewportSize({ width: 390, height: 844 });
await page.goto(`${base}/auth/#/users`);
await page.reload();
await rows().first().click();
record('phone: a row opens the profile', await visible(page.getByRole('tab', { name: 'Overview' })));
const wide = [];
for (const path of ['login', 'register', 'access-denied']) {
  await page.goto(`${base}/account/${path}`);
  if (await page.evaluate(() => document.documentElement.scrollWidth > innerWidth)) wide.push(path);
}
for (const path of ['', 'users', 'roles', 'groups', 'events', 'settings']) {
  await page.goto(`${base}/auth/#/${path}`);
  await page.waitForTimeout(1200);
  if (await page.evaluate(() => [...document.querySelectorAll('main, body, main *')].some((e) => e.scrollWidth > e.clientWidth + 1 && getComputedStyle(e).overflowX === 'auto'))) wide.push(path || 'overview');
}
record('phone: fits the screen', wide.length === 0, wide.join(', '));

record('no errors in the page', errors.length === 0, errors.join(' | '));
await browser.close();

for (const r of results) console.log(`${r.ok ? 'OK  ' : 'FAIL'} ${r.name}${r.detail ? `  (${r.detail})` : ''}`);
process.exit(results.every(r => r.ok) ? 0 : 1);
