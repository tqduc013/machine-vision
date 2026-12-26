const i18n = (() => {
  const storageKey = 'machine-vision.locale';
  const dynamic = new WeakMap();
  const supported = new Set(languages.map(([code]) => code));

  function normalize(value) {
    const code = value?.toLowerCase().split(/[-_]/)[0];
    return supported.has(code) ? code : null;
  }

  function savedLanguage() {
    try {
      return normalize(localStorage.getItem(storageKey));
    } catch {
      return null;
    }
  }

  const requested = normalize(new URL(location.href).searchParams.get('lang'));
  const preferred = (navigator.languages || [navigator.language]).map(normalize).find(Boolean);
  let code = requested || savedLanguage() || preferred || 'en';
  let column = languages.findIndex(([id]) => id === code);
  function number(value, digits) {
    return value.toLocaleString(code, { minimumFractionDigits: digits, maximumFractionDigits: digits });
  }

  function t(key, values = {}) {
    if (!Object.hasOwn(messages, key)) return key;
    const message = messages[key][column] ?? messages[key][0];
    return message.replace(/\{(\w+)\}/g, (_, name) => values[name]);
  }

  // Keep the original values for changing captions and the most recent PLC log entries.
  function bind(target, render) {
    const element = typeof target === 'string' ? document.getElementById(target) : target;
    element.dataset.localized = '';
    dynamic.set(element, render);
    element.textContent = render();
  }

  function update(codeToUse) {
    code = codeToUse;
    column = languages.findIndex(([id]) => id === code);
    document.documentElement.lang = code === 'zh' ? 'zh-Hans' : code;
    document.getElementById('language').value = code;

    document.querySelectorAll('[data-i18n]').forEach(element => {
      element.textContent = t(element.dataset.i18n);
    });
    document.title = t(document.querySelector('title').dataset.i18n) + ' — ' + t('author');
    for (const attribute of ['title', 'aria-label', 'alt', 'content']) {
      const marker = 'data-i18n-' + attribute;
      document.querySelectorAll('[' + marker + ']').forEach(element => {
        element.setAttribute(attribute, t(element.getAttribute(marker)));
      });
    }
    document.querySelectorAll('[data-localized]').forEach(element => {
      element.textContent = dynamic.get(element)();
    });
    document.dispatchEvent(new Event('localechange'));
  }

  function selectLanguage(next) {
    const url = new URL(location.href);
    url.searchParams.set('lang', next);
    try {
      localStorage.setItem(storageKey, next);
    } catch {
      // Internal links carry the language even when storage is unavailable.
    }
    if (location.protocol !== 'file:') history.replaceState(history.state, '', url);
    update(next);
  }

  document.addEventListener('DOMContentLoaded', () => {
    const menu = document.getElementById('language');
    for (const [id, name] of languages) {
      const option = new Option(name, id);
      option.lang = id;
      menu.add(option);
    }
    menu.onchange = () => selectLanguage(menu.value);
    document.addEventListener('localechange', () => {
      for (const link of document.querySelectorAll('a[href]')) {
        if (link.getAttribute('href').startsWith('#') || link.origin !== location.origin) continue;
        const url = new URL(link.href);
        url.searchParams.set('lang', code);
        link.href = url.href;
      }
    });
    if (requested) selectLanguage(requested);
    else update(code);
  });

  window.addEventListener('pageshow', event => {
    if (event.persisted) update(savedLanguage() || code);
  });

  return { t, bind, number };
})();
