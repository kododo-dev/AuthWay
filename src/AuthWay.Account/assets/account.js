// Passkeys: the options from the server, the browser's answer into the form.
for (const form of document.querySelectorAll('form[data-passkey]')) {
  form.addEventListener('submit', async event => {
    if (form.elements.credential.value) return;
    event.preventDefault();
    const error = form.querySelector('.error');
    const show = text => { error.firstElementChild.textContent = text; error.hidden = false; };
    error.hidden = true;
    const create = form.dataset.passkey === 'create';
    if (!window.PublicKeyCredential?.parseCreationOptionsFromJSON) return show(form.dataset.unsupported);
    try {
      const response = await fetch(form.dataset.options, { method: 'POST', body: new FormData(form) });
      if (!response.ok) return show(response.status === 400 ? await response.text() : form.dataset.failed);
      const options = await response.json();
      const credential = create
        ? await navigator.credentials.create({ publicKey: PublicKeyCredential.parseCreationOptionsFromJSON(options) })
        : await navigator.credentials.get({ publicKey: PublicKeyCredential.parseRequestOptionsFromJSON(options) });
      form.elements.credential.value = JSON.stringify(credential);
      form.submit();
    } catch {
      show(form.dataset.failed);
    }
  });
}

// Recovery codes: buttons the page works without.
for (const list of document.querySelectorAll('[data-codes]')) {
  const codes = [...list.querySelectorAll('code')].map(code => code.textContent).join('\n');
  const actions = list.parentElement.querySelector('[data-codes-actions]');
  const copy = actions.querySelector('[data-copy]');
  copy.hidden = !navigator.clipboard;
  copy.addEventListener('click', async () => {
    try {
      await navigator.clipboard.writeText(codes);
      copy.textContent = copy.dataset.copy;
    } catch {
      copy.hidden = true;
    }
  });
  actions.querySelector('[data-download]').addEventListener('click', () => {
    const link = document.createElement('a');
    link.href = URL.createObjectURL(new Blob([codes + '\n'], { type: 'text/plain' }));
    link.download = 'recovery-codes.txt';
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 1000);
  });
  actions.hidden = false;
}

// The demo account of a public demo: fills in the sign-in form.
for (const button of document.querySelectorAll('[data-demo-name]')) {
  button.addEventListener('click', () => {
    const form = button.closest('main, body').querySelector('form input[name=Password]')?.form;
    if (!form) return;
    form.elements.Name.value = button.dataset.demoName;
    form.elements.Password.value = button.dataset.demoPassword;
    form.querySelector('button:not([type=button])')?.focus();
  });
}
