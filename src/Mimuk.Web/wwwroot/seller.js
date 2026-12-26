(() => {
  const key = 'mimuk-seller-scroll';
  window.mimukSeller = {
    captureScroll() {
      try { sessionStorage.setItem(key, String(window.scrollY)); } catch {}
    },
    restoreScroll() {
      let y;
      try { y = Number(sessionStorage.getItem(key)); } catch {}
      if (!Number.isFinite(y)) return;
      requestAnimationFrame(() => window.scrollTo(0, y));
    }
  };
})();
