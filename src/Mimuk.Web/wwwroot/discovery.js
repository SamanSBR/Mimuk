(() => {
  const historyKey = 'mimuk-recent-searches';
  const recent = () => {
    try { return JSON.parse(localStorage.getItem(historyKey) || '[]').filter(x => typeof x === 'string').slice(0, 6); }
    catch { return []; }
  };
  const save = values => {
    try { localStorage.setItem(historyKey, JSON.stringify(values)); } catch {}
  };
  const wired = new WeakSet();
  let pendingScroll;
  const scrollKey = () => 'mimuk-discovery-scroll:' + (window.navigation?.currentEntry?.key || location.pathname + location.search);

  function connect(root) {
    if (wired.has(root)) return;
    wired.add(root);
    const form = root.querySelector('#discovery-form');
    const input = form.elements.q;
    const panel = root.querySelector('.discovery-suggestions');
    const list = root.querySelector('#discovery-options');
    const clear = root.querySelector('.discovery-clear-recent');
    const fa = document.documentElement.lang === 'fa';
    const small = matchMedia('(max-width: 860px)');
    let options = [], active = -1, timer, request, generation = 0, composing = false;

    function select(index) {
      active = index;
      [...list.children].forEach((item, i) => item.setAttribute('aria-selected', String(i === index)));
      if (index >= 0) input.setAttribute('aria-activedescendant', list.children[index].id);
      else input.removeAttribute('aria-activedescendant');
    }

    function render(items, showClear) {
      options = items;
      list.replaceChildren(...items.map((item, i) => {
        const option = document.createElement('div');
        option.id = 'discovery-option-' + i;
        option.setAttribute('role', 'option');
        option.setAttribute('dir', 'auto');
        option.dataset.index = i;
        option.textContent = item.label;
        if (item.kind) {
          const label = document.createElement('small');
          label.textContent = item.kind;
          option.append(label);
        }
        return option;
      }));
      select(-1);
      clear.hidden = !showClear;
      panel.hidden = !items.length && !showClear;
      input.setAttribute('aria-expanded', String(!panel.hidden));
    }

    function stop() {
      generation++;
      clearTimeout(timer);
      request?.abort();
    }

    function close() {
      stop();
      render([], false);
    }

    function suggest() {
      stop();
      const value = input.value.trim();
      const history = recent();
      const matching = history.filter(label => !value || label.toLowerCase().includes(value.toLowerCase()))
        .map(label => ({ label, kind: fa ? 'اخیر' : 'Recent' }));
      render(matching, history.length > 0);
      if (value.length < 2 || composing) return;
      const version = generation;
      timer = setTimeout(async () => {
        request = new AbortController();
        try {
          const response = await fetch('/search/suggestions?' + new URLSearchParams({ q: value }), { signal: request.signal });
          if (!response.ok) return;
          const matches = await response.json();
          if (version !== generation || !root.isConnected) return;
          render([...matches.filter(item => item.category || !matching.some(x => x.label === item.label))
            .map(item => ({ ...item, kind: item.category ? (fa ? 'دسته' : 'Category') : '' })), ...matching].slice(0, 10), history.length > 0);
        } catch { /* Recent searches stay available if the request is interrupted. */ }
      }, 225);
    }

    function choose(index) {
      const item = options[index];
      if (!item) return;
      input.value = item.category ? '' : item.label;
      if (item.category && form.elements.category) form.elements.category.value = item.category;
      if (item.category && !form.elements.category) {
        location.assign('/search?' + new URLSearchParams({ category: item.category }));
        return;
      }
      form.requestSubmit();
    }

    input.addEventListener('focus', suggest);
    input.addEventListener('input', () => { if (!composing) suggest(); });
    input.addEventListener('compositionstart', () => { composing = true; close(); });
    input.addEventListener('compositionend', () => { composing = false; suggest(); });
    input.addEventListener('keydown', event => {
      if (event.isComposing || composing) return;
      if (event.key === 'Escape' && !panel.hidden) {
        event.preventDefault();
        close();
      }
      if (!options.length) return;
      if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
        event.preventDefault();
        select(active < 0 ? (event.key === 'ArrowDown' ? 0 : options.length - 1) :
          (active + (event.key === 'ArrowDown' ? 1 : -1) + options.length) % options.length);
        list.children[active].scrollIntoView({ block: 'nearest' });
      }
      if (event.key === 'Enter' && active >= 0) {
        event.preventDefault();
        choose(active);
      }
    });
    list.addEventListener('pointerdown', event => event.preventDefault());
    list.addEventListener('click', event => {
      const option = event.target.closest('[data-index]');
      if (option) choose(Number(option.dataset.index));
    });
    clear.addEventListener('click', () => {
      save([]);
      input.focus();
      suggest();
    });
    form.addEventListener('focusout', event => {
      if (!form.contains(event.relatedTarget)) close();
    });
    form.addEventListener('submit', event => {
      event.preventDefault();
      const query = input.value.trim();
      if (query) save([query, ...recent().filter(value => value.toLowerCase() !== query.toLowerCase())].slice(0, 6));
      const params = new URLSearchParams();
      for (const [name, value] of new FormData(form)) if (value.trim()) params.set(name, value.trim());
      close();
      const status = document.createElement('p');
      status.className = 'discovery-progress';
      status.setAttribute('role', 'status');
      status.textContent = fa ? 'در حال بارگیری آگهی‌ها…' : 'Loading listings…';
      if (!root.querySelector('.discovery-progress')) form.after(status);
      location.assign(params.size ? '/search?' + params : '/search');
    });

    root.addEventListener('change', event => {
      if (event.target.id === 'discovery-sort') form.requestSubmit();
    });
    root.addEventListener('click', event => {
      const dialog = root.querySelector('.discovery-dialog');
      const sidebar = root.querySelector('.discovery-filters');
      if (event.target.closest('.discovery-open')) {
        dialog.append(sidebar.querySelector('.discovery-filter-fields'));
        dialog.showModal();
        dialog.addEventListener('close', () => {
          sidebar.append(dialog.querySelector('.discovery-filter-fields'));
          root.querySelector('.discovery-open')?.focus();
        }, { once: true });
      }
      if (event.target.closest('.discovery-close') || event.target === dialog) dialog?.close();
      const link = event.target.closest('a');
      if (link?.matches('.discovery-results a') && event.button === 0 &&
          !event.ctrlKey && !event.metaKey && !event.shiftKey && !event.altKey) {
        try { sessionStorage.setItem(scrollKey(), String(window.scrollY)); } catch {}
        event.preventDefault();
        event.stopPropagation();
        location.assign(link.href);
      }
    });
    // Desktop form controls return to the sidebar if the viewport grows while the drawer is open.
    const resize = () => {
      if (!root.isConnected) return small.removeEventListener('change', resize);
      if (!small.matches) root.querySelector('.discovery-dialog[open]')?.close();
    };
    small.addEventListener('change', resize);
  }

  function initialize() {
    document.querySelectorAll('.app-shell[data-interactive=true] [data-discovery]').forEach(connect);
    if (pendingScroll?.key === scrollKey() && document.querySelector('[data-discovery] .discovery-card')) {
      const { y } = pendingScroll;
      pendingScroll = undefined;
      requestAnimationFrame(() => scrollTo(0, y));
    }
  }

  function restore() {
    pendingScroll = undefined;
    if (location.pathname !== '/search') return;
    try {
      const key = scrollKey();
      const saved = sessionStorage.getItem(key);
      if (saved !== null) pendingScroll = { key, y: Number(saved) };
    } catch {}
    initialize();
  }

  window.addEventListener('popstate', restore);
  window.addEventListener('pageshow', event => {
    document.querySelector('.discovery-progress')?.remove();
    if (event.persisted || performance.getEntriesByType('navigation')[0]?.type === 'back_forward') restore();
  });
  new MutationObserver(initialize).observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ['data-interactive'] });
  initialize();
})();
