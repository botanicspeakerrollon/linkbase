// Keyboard shortcuts. One listener for the whole app: the layout installs it for the keys that work everywhere, and a page
// registers the keys it handles itself while it's open. Keys typed into a field, or pressed with Ctrl, Alt or the
// Windows or Command key, are left alone, so typing and the browser's own shortcuts still work.

const chordTimeout = 1500;

let layout = null;
let pages = [];
let nextHandle = 1;
let chordStarted = 0;

function typingInto(target) {
    if (!(target instanceof Element)) {
        return false;
    }

    return target.isContentEditable || target.closest('input, textarea, select, [contenteditable="true"]') !== null;
}

function visible(element) {
    return element.offsetParent !== null || element.getClientRects().length > 0;
}

// The page's own search box if it marks one, or else the first field on the page.
function focusSearch() {
    const marked = [...document.querySelectorAll('[data-hotkey-search]')].find(visible);
    const field = marked?.matches('input, textarea') ? marked : marked?.querySelector('input, textarea');
    const target = field ?? [...document.querySelectorAll('.app-page input:not([type=hidden]):not([type=checkbox]):not([type=radio]):not([type=file]), .app-page textarea')].find(visible);
    if (!target) {
        return false;
    }

    target.focus();
    target.select?.();
    return true;
}

// A rail link by where it goes, for the ones that aren't numbered (g n is Notifications).
function goToRailLinkByHref(href) {
  const link = Array.from(document.querySelectorAll('.app-rail a.mud-nav-link')).find(a => (a.getAttribute('href') || '').replace(/^\//, '') === href);
  if (!link) {
    return false;
  }

  link.click();
  return true;
}

// The rail's links in order, so g then 1 is the first one.
function goToRailLink(index) {
    const links = [...document.querySelectorAll('.app-rail a.mud-nav-link')];
    const link = links[index];
    if (!link) {
        return false;
    }

    link.click();
    return true;
}

// Esc in a search box whose suggestions are closed leaves it for the page's marked home, or just leaves it, so the
// page's keys work straight away. Done here rather than on the server, so a key pressed just after can't land in the box.
function leaveSearch(event) {
    const box = event.target;
    if (event.key !== 'Escape' || !(box instanceof Element) || !box.matches('[data-hotkey-search]') || box.getAttribute('aria-expanded') === 'true') {
        return false;
    }

    const home = document.querySelector('[data-hotkey-home]');
    if (home) {
        home.focus({ preventScroll: true });
    } else {
        box.blur();
    }

    return true;
}

function onKeyDown(event) {
    // Quick-find works from anywhere, even a field, apart from over a dialog, which has the keyboard.
    if ((event.ctrlKey || event.metaKey) && !event.altKey && !event.shiftKey && event.key.toLowerCase() === 'k') {
        event.preventDefault();
        if (!document.querySelector('.mud-dialog-container')) {
            layout?.invokeMethodAsync('OnHotkey', 'quickfind');
        }

        return;
    }

    // Ctrl+O opens, in a new tab, the page that a visible link marked data-hotkey-open points to, so the page you're on
    // (an Explore graph, say) stays as it is. With no such link it's left to the browser's own Open file.
    if ((event.ctrlKey || event.metaKey) && !event.altKey && !event.shiftKey && event.key.toLowerCase() === 'o'
        && !typingInto(event.target) && !document.querySelector('.mud-dialog-container')) {
        const link = [...document.querySelectorAll('a[data-hotkey-open]')].find(visible);
        if (link) {
            event.preventDefault();
            window.open(link.href, '_blank', 'noopener');
        }

        return;
    }

    if (leaveSearch(event)) {
        return;
    }

    if (event.defaultPrevented || event.ctrlKey || event.altKey || event.metaKey || typingInto(event.target)) {
        return;
    }

    // While a dialog is open only it should react, apart from Escape, which MudBlazor's dialogs handle themselves.
    if (document.querySelector('.mud-dialog-container')) {
        return;
    }

    const key = event.key;

    // Esc belongs to an open menu or dropdown first.
    if (key === 'Escape' && document.querySelector('.mud-popover-open')) {
        return;
    }

    if (chordStarted && Date.now() - chordStarted < chordTimeout) {
        chordStarted = 0;
        const handled = /^[1-9]$/.test(key) ? goToRailLink(Number(key) - 1)
            : key === 'h' ? goToRailLink(0)
            : key === 'e' ? goToRailLink(1)
            : key === 'n' ? goToRailLinkByHref('notifications')
            : false;
        if (handled) {
            event.preventDefault();
        }

        return;
    }

    chordStarted = 0;
    if (key === 'g') {
        chordStarted = Date.now();
        event.preventDefault();
        return;
    }

    if (key === '/') {
        if (focusSearch()) {
            event.preventDefault();
        }

        return;
    }

    if (key === '?') {
        event.preventDefault();
        layout?.invokeMethodAsync('OnHotkey', key);
        return;
    }

    // The most recently opened page gets first refusal.
    const page = [...pages].reverse().find(p => p.keys.includes(key));
    if (page) {
        event.preventDefault();
        page.dotnet.invokeMethodAsync('OnHotkey', key);
    }
}

export function install(dotnet) {
    if (!layout) {
        document.addEventListener('keydown', onKeyDown);
    }

    layout = dotnet;
}

export function uninstall() {
    document.removeEventListener('keydown', onKeyDown);
    layout = null;
    pages = [];
}

// Brings what the keyboard just chose into view, such as a table row.
export function scrollIntoView(selector) {
    document.querySelector(selector)?.scrollIntoView({ block: 'nearest' });
}

// Stops the given keys scrolling the page or the list they're pressed in, for a widget that handles them itself.
export function keepKeys(selector, keys) {
    document.querySelector(selector)?.addEventListener('keydown', event => {
        if (keys.includes(event.key)) {
            event.preventDefault();
        }
    });
}

// A dialog's own focus handling, or a page's autofocus, can take focus back just after it opens, so keep asking for
// about a second, and stop as soon as the person has typed something.
export function focusWhenReady(selector) {
    let tries = 0;
    const attempt = () => {
        const target = document.querySelector(selector);
        if (target && target.value === '' && document.activeElement !== target) {
            target.focus();
        }

        if (++tries < 20 && (!target || target.value === '')) {
            setTimeout(attempt, 50);
        }
    };

    attempt();
}

export function register(dotnet, keys) {
    const handle = nextHandle++;
    pages.push({ handle, dotnet, keys });
    return handle;
}

export function unregister(handle) {
    pages = pages.filter(p => p.handle !== handle);
}
