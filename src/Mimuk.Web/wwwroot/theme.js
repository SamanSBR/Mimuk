(() => {
  const key = 'mimuk-theme';
  const apply = value => {
    const dark = value === 'dark';
    document.documentElement.classList.toggle('theme-dark', dark);
    document.querySelectorAll('.theme-toggle').forEach(button => {
      button.textContent = dark ? '☼' : '◐';
      button.setAttribute('aria-pressed', String(dark));
      button.setAttribute('aria-label', dark ? 'Switch to light theme' : 'Switch to dark theme');
    });
  };
  const saved = localStorage.getItem(key);
  apply(saved || (matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light'));
  window.MimukTheme = { toggle() {
    const next = document.documentElement.classList.contains('theme-dark') ? 'light' : 'dark';
    localStorage.setItem(key, next);
    apply(next);
  }};
  window.MimukSearch = { open() {
    const form = document.querySelector('.header-search');
    if (!form) return;
    form.classList.add('is-open');
    form.querySelector('input')?.focus();
  }};
  new MutationObserver(() => apply(localStorage.getItem(key) || 'light')).observe(document.body, { childList: true, subtree: true });
})();
