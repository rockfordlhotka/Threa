// Threa Theme Management
// Handles applying and transitioning between fantasy and sci-fi themes

window.threaTheme = {
    // Apply theme to document
    apply: function(theme) {
        const validThemes = ['fantasy', 'scifi'];
        const selectedTheme = validThemes.includes(theme) ? theme : 'fantasy';

        document.documentElement.setAttribute('data-theme', selectedTheme);

        // Store in sessionStorage for persistence during session
        sessionStorage.setItem('threa-theme', selectedTheme);

        console.log(`[Threa] Theme applied: ${selectedTheme}`);
    },

    // Get current theme
    get: function() {
        return document.documentElement.getAttribute('data-theme') || 'fantasy';
    },

    // Initialize theme from storage or default
    init: function() {
        const storedTheme = sessionStorage.getItem('threa-theme');
        if (storedTheme) {
            this.apply(storedTheme);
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
