// The bar over the application while an administrator acts as another user. The server fills in the data.
(() => {
  const data = /*data*/null;
  if (!data) return;
  const bar = document.createElement('div');
  const form = document.createElement('form');
  form.method = 'post';
  form.action = data.action;
  form.style.margin = '0';
  bar.setAttribute('role', 'region');
  bar.setAttribute('aria-label', data.label);
  bar.id = 'authway-impersonation';
  Object.assign(bar.style, {
    position: 'sticky', top: '0', zIndex: '2147483647', display: 'flex', flexWrap: 'wrap', gap: '8px 16px',
    alignItems: 'center', justifyContent: 'center', margin: '0', padding: '8px 16px', boxSizing: 'border-box', width: '100%',
    background: '#fbe3b5', color: '#3d2a00', font: '500 14px/1.4 Inter, system-ui, sans-serif', borderBottom: '1px solid #c98a00',
  });
  const text = document.createElement('span');
  const button = document.createElement('button');
  button.textContent = data.back;
  Object.assign(button.style, {
    font: 'inherit', fontWeight: '600', minHeight: '32px', padding: '4px 12px', borderRadius: '8px', cursor: 'pointer',
    border: '1px solid #3d2a00', background: 'transparent', color: 'inherit', width: 'auto', margin: '0',
  });
  form.append(button);
  bar.append(text, form);
  const ends = performance.now() / 1000 + data.seconds;
  const show = () => {
    const left = Math.ceil((ends - performance.now() / 1000) / 60);
    // The time is over: the next request needs signing in again.
    if (left <= 0) return location.reload();
    text.textContent = data.text.replace('{0}', left);
    setTimeout(show, 15000);
  };
  const start = () => { document.body.prepend(bar); show(); };
  if (document.body) start(); else document.addEventListener('DOMContentLoaded', start);
})();
