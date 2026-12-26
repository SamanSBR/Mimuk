(() => {
  const key = 'mimuk-theme';
  const apply = value => {
    const dark = value === 'dark';
    document.documentElement.classList.toggle('theme-dark', dark);
    document.querySelectorAll('.theme-toggle').forEach(button => {
      // Blazor can replace these buttons. Avoid triggering our own childList observer.
      const glyph = dark ? '☼' : '◐';
      if (button.textContent !== glyph) button.textContent = glyph;
      button.setAttribute('aria-pressed', String(dark));
      button.setAttribute('aria-label', dark ? 'Switch to light theme' : 'Switch to dark theme');
    });
  };
  const refresh = () => apply(localStorage.getItem(key) ||
    (matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light'));
  refresh();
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
  }, close() {
    const form = document.querySelector('.header-search');
    form?.classList.remove('is-open');
    form?.querySelector('.header-search-open')?.focus();
  }};
  document.addEventListener('click', event => {
    const link = event.target.closest('.culture-link');
    if (link) link.href = link.pathname + '?returnUrl=' + encodeURIComponent(location.pathname + location.search);
  }, true);
  document.addEventListener('keydown', event => {
    if (event.key === 'Escape' && document.querySelector('.header-search.is-open')) MimukSearch.close();
  });
  new MutationObserver(refresh).observe(document.body, { childList: true, subtree: true });
})();
