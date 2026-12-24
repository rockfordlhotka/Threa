// Threa Theme Management
// Handles applying and transitioning between the neutral (out-of-game), fantasy and sci-fi themes.
// Which pages are game pages is decided by ThemePageRule.IsGamePage (Threa/Services/ThemePageRule.cs);
// the isGamePage function below mirrors that C# rule - keep the two in sync.

window.threaTheme = {
    // The themes a page can wear: fantasy/scifi are the game themes, neutral is the out-of-game theme.
    validThemes: ['fantasy', 'scifi', 'neutral'],

    // Mirror of Threa.Services.ThemePageRule.IsGamePage - keep the two in sync.
    // Game pages: /play/{number} (and anything after it), /gamemaster/table/... and /table/{id}/map.
    // Everything else (including /play and /play/join/...) is out-of-game and neutral.
    isGamePage: function (pathname) {
        if (!pathname) return false;
        var path = String(pathname).split('#')[0].split('?')[0].toLowerCase();
        var segments = path.split('/').filter(function (s) { return s.length > 0; });
        if (segments.length === 0) return false;
        if (segments[0] === 'play') {
            return segments.length >= 2 && /^\d+$/.test(segments[1]);
        }
        if (segments[0] === 'gamemaster' && segments[1] === 'table') {
            return segments.length >= 3;
        }
        if (segments[0] === 'table' && segments.length >= 3 && segments[2] === 'map') {
            return true;
        }
        return false;
    },

    // Apply theme to document
    apply: function(theme) {
        // An unknown value on a game page still means fantasy; anywhere else it means neutral.
        var selectedTheme = this.validThemes.includes(theme)
            ? theme
            : (this.isGamePage(location.pathname) ? 'fantasy' : 'neutral');

        // A game page still loading when the user leaves it calls this late: only the stored theme
        // changes then, the out-of-game page stays neutral.
        if (selectedTheme === 'neutral' || this.isGamePage(location.pathname)) {
            document.documentElement.setAttribute('data-theme', selectedTheme);
        }

        // Store in sessionStorage for persistence during session. Neutral is never stored: it is
        // the out-of-game default, not a table theme, and must not overwrite the stored table theme.
        if (selectedTheme !== 'neutral') {
            sessionStorage.setItem('threa-theme', selectedTheme);
        }

        console.log(`[Threa] Theme applied: ${this.get()}`);
    },

    // Get current theme
    get: function() {
        return document.documentElement.getAttribute('data-theme') || 'neutral';
    },

    // Initialize the theme for the current page: a game page takes the stored theme or fantasy;
    // any other page is neutral, WITHOUT overwriting the stored table theme.
    init: function() {
        if (this.isGamePage(location.pathname)) {
            const storedTheme = sessionStorage.getItem('threa-theme');
            this.apply(storedTheme === 'fantasy' || storedTheme === 'scifi' ? storedTheme : 'fantasy');
        } else {
            document.documentElement.setAttribute('data-theme', 'neutral');
        }
    }
};

// Auto-initialize on page load
// Handle both initial load and cases where DOM is already loaded
// (e.g., when script loads after Blazor hydration or enhanced navigation)
if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', function() {
        window.threaTheme.init();
    });
} else {
    // DOM already loaded, init immediately
    window.threaTheme.init();
}

// Enhanced navigation: no page load happens, so re-run init() for every client-side navigation
// (including Back/Forward) to pick the theme for the new page in both directions.
if (typeof Blazor !== 'undefined' && typeof Blazor.addEventListener === 'function') {
    Blazor.addEventListener('enhancedload', function() {
        window.threaTheme.init();
    });
}

// Bootstrap Tooltip Management
// Handles initializing tooltips on dynamically rendered Blazor content

// Initialize Bootstrap tooltips on dynamically rendered elements. An element carries its
// text in data-tooltip (not title: Bootstrap rewrites title, and Blazor wouldn't know), read
// each time the tooltip shows, so a re-render that changes the text needs no new instance.
// Safe to call after every render: a showing tooltip is left alone.
window.initializeTooltips = function() {
    if (typeof bootstrap === 'undefined' || !bootstrap.Tooltip) return;

    // A tooltip whose element a render removed while it was showing stays in the body
    document.querySelectorAll('body > .tooltip').forEach(function(tip) {
        if (!tip.id || !document.querySelector('[aria-describedby="' + tip.id + '"]')) {
            tip.remove();
        }
    });

    document.querySelectorAll('[data-bs-toggle="tooltip"]').forEach(function(el) {
        if (bootstrap.Tooltip.getInstance(el)) return;
        new bootstrap.Tooltip(el, {
            container: 'body',
            trigger: 'hover',
            title: function() { return this.getAttribute('data-tooltip') || ''; }
        });
    });
};

// Reinitialize tooltips after a delay (useful for Blazor re-renders)
window.reinitializeTooltipsAfterDelay = function(delayMs) {
    setTimeout(function() {
        window.initializeTooltips();
    }, delayMs || 100);
};

// Busy submit button
// The account forms (<form data-busy-text="Signing in...">) post a whole page, and checking a
// password takes a while: say so on the button, and don't let a second press cancel the first
// request and start another.
window.busySubmit = {
    // After this long the button works again, in case the request was stopped or lost
    resetAfterMs: 30000,

    start: function(form) {
        const button = form.querySelector('button[type="submit"]');
        if (!button || button.disabled) return;

        const text = button.textContent;
        button.disabled = true;
        button.textContent = form.dataset.busyText;

        const reset = function() {
            clearTimeout(timer);
            window.removeEventListener('pageshow', onPageShow);
            form.removeEventListener('input', reset);
            // Enhanced navigation may have reused the button for another page: leave that one alone
            if (button.textContent !== form.dataset.busyText) return;
            button.disabled = false;
            button.textContent = text;
        };
        // Back to this page from the browser's cache: it returns as it was left, still busy
        const onPageShow = function(e) {
            if (e.persisted) reset();
        };
        const timer = setTimeout(reset, this.resetAfterMs);
        window.addEventListener('pageshow', onPageShow);
        // Correcting a field means the request was given up on: let the new values be sent
        form.addEventListener('input', reset);
    }
};

document.addEventListener('submit', function(e) {
    if (e.target.matches('form[data-busy-text]') && !e.defaultPrevented) {
        window.busySubmit.start(e.target);
    }
});

// Unsaved Changes Warning
// Prevents user from navigating away when there are unsaved changes

window.unsavedChangesWarning = {
    _handler: null,
    _isEnabled: false,

    // Enable the warning (shows browser dialog when trying to leave)
    enable: function() {
        if (this._isEnabled) return;

        this._handler = function(e) {
            e.preventDefault();
            // Modern browsers ignore custom messages, but we still need to set returnValue
            e.returnValue = '';
            return '';
        };

        window.addEventListener('beforeunload', this._handler);
        this._isEnabled = true;
        console.log('[Threa] Unsaved changes warning enabled');
    },

    // Disable the warning
    disable: function() {
        if (!this._isEnabled) return;

        if (this._handler) {
            window.removeEventListener('beforeunload', this._handler);
            this._handler = null;
        }
        this._isEnabled = false;
        console.log('[Threa] Unsaved changes warning disabled');
    }
};
