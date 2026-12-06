(function () {
  try {
    var pref =
      localStorage.getItem('agentsflow-theme') ||
      localStorage.getItem('aiswarmx-theme') ||
      localStorage.getItem('mobadev-theme') ||
      'system';
    var resolved =
      pref === 'light' || pref === 'dark'
        ? pref
        : window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches
          ? 'dark'
          : 'light';
    document.documentElement.dataset.theme = resolved;
  } catch (e) {
    document.documentElement.dataset.theme = 'dark';
  }
})();
