(() => {
  const key = 'mimuk-personalize';
  const defaults = { preset: 'classic', accent: '#c94f32' };
  const presets = {
    classic: { radius: '14px', controlRadius: '10px', gap: '16px', cardPadding: '16px' },
    calm: { radius: '22px', controlRadius: '14px', gap: '22px', cardPadding: '20px' },
    compact: { radius: '10px', controlRadius: '8px', gap: '10px', cardPadding: '12px' }
  };
  let preferences = defaults;
  let authenticated = false;
  let dirty = false;
  let hasStoredPreference = false;

  const load = () => {
    try {
      const stored = localStorage.getItem(key);
      hasStoredPreference = stored !== null;
      const saved = JSON.parse(stored || 'null');
      if (!saved || !presets[saved.preset] || !/^#[0-9a-f]{6}$/i.test(saved.accent)) return defaults;
      return { preset: saved.preset, accent: saved.accent };
    } catch {
      return defaults;
    }
  };

  const apply = value => {
    preferences = value;
    const preset = presets[value.preset];
    const root = document.documentElement;
    root.style.setProperty('--accent', value.accent);
    root.style.setProperty('--accent-dark', `color-mix(in srgb, ${value.accent} 72%, #000)`);
    root.style.setProperty('--radius', preset.radius);
    root.style.setProperty('--control-radius', preset.controlRadius);
    root.style.setProperty('--personalize-gap', preset.gap);
    root.style.setProperty('--personalize-card-padding', preset.cardPadding);
    root.dataset.personalizePreset = value.preset;
    root.dataset.personalizeAccent = value.accent;

    document.querySelectorAll('[data-preset]').forEach(button =>
      button.setAttribute('aria-pressed', String(button.dataset.preset === value.preset)));
    document.querySelectorAll('[data-accent]').forEach(button =>
      button.setAttribute('aria-pressed', String(button.dataset.accent.toLowerCase() === value.accent.toLowerCase())));
    const custom = document.querySelector('#personalize-custom-accent');
    if (custom) custom.value = value.accent;
  };

  const save = value => {
    preferences = value;
    dirty = true;
    hasStoredPreference = true;
    apply(value);
    const status = document.querySelector('.personalize-status');
    let storageSaved = true;
    try {
      localStorage.setItem(key, JSON.stringify(value));
    } catch {
      storageSaved = false;
      if (status) {
        status.textContent = document.documentElement.dir === 'rtl'
          ? 'تنظیمات روی این دستگاه ذخیره نشد'
          : 'Preferences could not be saved';
      }
    }
    if (storageSaved && status) {
      status.textContent = document.documentElement.dir === 'rtl'
        ? 'تنظیمات ذخیره شد'
        : 'Preferences saved';
    }
    syncReady.then(() => {
      if (authenticated) saveToAccount(preferences);
    });
  };

  const saveToAccount = async value => {
    const token = document.querySelector('#personalize-antiforgery input[name=__RequestVerificationToken]')?.value;
    try {
      const response = await fetch('/api/ui-preferences', {
        method: 'PUT',
        credentials: 'same-origin',
        headers: {
          'Content-Type': 'application/json',
          'RequestVerificationToken': token || ''
        },
        body: JSON.stringify(value)
      });
      if (!response.ok) throw new Error(`Preference sync failed (${response.status})`);
      const status = document.querySelector('.personalize-status');
      if (status) {
        status.textContent = document.documentElement.dir === 'rtl'
          ? 'تنظیمات حساب ذخیره شد'
          : 'Account preferences saved';
      }
    } catch {
      const status = document.querySelector('.personalize-status');
      if (status) {
        status.textContent = document.documentElement.dir === 'rtl'
          ? 'همگام‌سازی حساب انجام نشد'
          : 'Account preferences could not be saved';
      }
    }
  };

  const syncAccount = async () => {
    try {
      const response = await fetch('/api/ui-preferences', {
        credentials: 'same-origin',
        headers: { Accept: 'application/json' }
      });
      if (response.status === 401) {
        authenticated = false;
        return;
      }
      if (!response.ok) throw new Error(`Preference load failed (${response.status})`);
      authenticated = true;
      if (response.status === 204) {
        if (dirty || hasStoredPreference) await saveToAccount(preferences);
        return;
      }
      if (dirty) {
        await saveToAccount(preferences);
        return;
      }
      const serverPreferences = await response.json();
      if (!presets[serverPreferences.preset] || !/^#[0-9a-f]{6}$/i.test(serverPreferences.accent)) return;
      preferences = serverPreferences;
      apply(preferences);
      localStorage.setItem(key, JSON.stringify(preferences));
      hasStoredPreference = true;
    } catch {
      authenticated = false;
    }
  };

  const open = () => {
    const dialog = document.querySelector('#personalize-dialog');
    if (!dialog) return;
    apply(preferences);
    if (typeof dialog.showModal === 'function') dialog.showModal();
    else dialog.setAttribute('open', '');
    document.querySelector('.personalize-close')?.focus();
  };

  const close = () => {
    const dialog = document.querySelector('#personalize-dialog');
    if (!dialog) return;
    if (typeof dialog.close === 'function') dialog.close();
    else dialog.removeAttribute('open');
    document.querySelector('.personalize-trigger')?.focus();
  };

  document.addEventListener('click', event => {
    const preset = event.target.closest('[data-preset]');
    if (preset) {
      save({ ...preferences, preset: preset.dataset.preset });
      return;
    }

    const accent = event.target.closest('[data-accent]');
    if (accent) {
      save({ ...preferences, accent: accent.dataset.accent });
      return;
    }

    if (event.target.closest('.personalize-close') || event.target.closest('.personalize-done')) {
      close();
      return;
    }

    if (event.target.closest('.personalize-reset')) {
      save(defaults);
      return;
    }

    const dialog = event.target.closest('#personalize-dialog');
    if (event.target === dialog) close();
  });

  document.addEventListener('input', event => {
    if (event.target.matches('#personalize-custom-accent')) {
      save({ ...preferences, accent: event.target.value });
    }
  });

  document.addEventListener('keydown', event => {
    if (event.key === 'Escape' && document.querySelector('#personalize-dialog[open]')) close();
  });

  preferences = load();
  apply(preferences);
  const syncReady = syncAccount();
  window.MimukPersonalize = { open, close, apply, reset: () => save(defaults) };
})();
