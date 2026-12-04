(() => {
  function update(select) {
    const form = select.form;
    for (const [selector, visible] of [
      ['[data-jd-recipients]', select.value === 'restricted'],
      ['[data-jd-agreement]', select.value === 'public']
    ]) {
      const group = form.querySelector(selector);
      if (!group) continue;
      group.hidden = !visible;
      const control = group.querySelector('input, textarea');
      control.disabled = !visible;
      control.required = visible;
    }
  }
  function sync() {
    document.querySelectorAll('.js-directory select[name="visibility"]').forEach(update);
  }
  document.addEventListener('change', event => {
    if (event.target.matches('.js-directory select[name="visibility"]')) update(event.target);
  });
  sync();
  window.addEventListener('pageshow', sync);
  document.querySelector('.jd-correction [role="alert"]')?.focus();
})();
