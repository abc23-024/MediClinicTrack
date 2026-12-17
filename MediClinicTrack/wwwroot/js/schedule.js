(function () {
    'use strict';

    var board = document.getElementById('schedule-board');
    if (!board) { return; }

    var url = board.getAttribute('data-url');
    var lastUpdated = document.getElementById('last-updated');
    var errorBox = document.getElementById('refresh-error');
    var toggle = document.getElementById('refresh-toggle');

    var paused = false;
    var stopped = false;
    var inFlight = false;
    var lastHtml = board.innerHTML;

    function normalise(html) { return html.replace(/\s+/g, ' ').trim(); }

    // ---- Collapsed facility cards, remembered for this browser tab ----
    // sessionStorage can throw (private mode, storage disabled), so every use is wrapped.
    var STORE_KEY = 'mct.schedule.collapsedFacilities';

    function readCollapsed() {
        try {
            var ids = JSON.parse(sessionStorage.getItem(STORE_KEY) || '[]');
            return Array.isArray(ids) ? ids.map(String) : [];
        } catch (e) { return []; }
    }

    function writeCollapsed(ids) {
        try { sessionStorage.setItem(STORE_KEY, JSON.stringify(ids)); } catch (e) { /* not saved; still works on this page */ }
    }

    function setCollapsed(id, collapsed) {
        var ids = readCollapsed().filter(function (x) { return x !== id; });
        if (collapsed) { ids.push(id); }
        writeCollapsed(ids);
    }

    // Works on the live board or on a detached fragment (before it is inserted).
    function applyCollapsed(root) {
        var ids = readCollapsed();
        root.querySelectorAll('details[data-facility-id]').forEach(function (d) {
            d.open = ids.indexOf(d.getAttribute('data-facility-id')) === -1;
        });
    }

    function cards() { return board.querySelectorAll('details[data-facility-id]'); }

    function sessionEnded() {
        stopped = true;
        toggle.disabled = true;
        errorBox.textContent = 'Your session has ended. ';
        var link = document.createElement('a');
        link.href = '/Identity/Account/Login?ReturnUrl=' +
            encodeURIComponent(location.pathname + location.search);
        link.textContent = 'Log in again';
        errorBox.appendChild(link);
    }

    // Only touch the page when something actually changed, so keyboard focus
    // and scroll position are not disturbed every 5 seconds.
    function swap(html) {
        var before = board.querySelectorAll('.schedule-scroll');
        var lefts = [];
        var focused = -1;
        before.forEach(function (el, i) {
            lefts.push(el.scrollLeft);
            if (el === document.activeElement) { focused = i; }
        });
        // A keyboard user may be sitting on a card's summary line: remember which card.
        var active = document.activeElement;
        var focusedCard = active && active.tagName === 'SUMMARY' && board.contains(active)
            ? active.parentElement.getAttribute('data-facility-id') : null;

        // Build the new content off-screen and close the collapsed cards there first,
        // so they never appear open for a moment (no flicker).
        var template = document.createElement('template');
        template.innerHTML = html;
        applyCollapsed(template.content);
        board.replaceChildren(template.content);
        lastHtml = html;   // the server's HTML, used only to spot real changes

        // Soft fade-in of the new content instead of a flash (CSS: only with no-preference).
        board.classList.remove('is-swapped');
        void board.offsetWidth;
        board.classList.add('is-swapped');

        var after = board.querySelectorAll('.schedule-scroll');
        after.forEach(function (el, i) { el.scrollLeft = lefts[i] || 0; });
        if (focused >= 0 && after[focused]) { after[focused].focus(); }
        if (focusedCard !== null) {
            var card = board.querySelector('details[data-facility-id="' + focusedCard + '"] > summary');
            if (card) { card.focus(); }
        }
    }

    async function refresh() {
        if (paused || stopped || inFlight || document.hidden) { return; }
        inFlight = true;
        try {
            var response = await fetch(url, {
                credentials: 'same-origin',
                cache: 'no-store',
                headers: { 'X-Requested-With': 'XMLHttpRequest' }
            });

            // A redirect means the login page answered: the session has ended.
            if (response.redirected || response.status === 401 || response.status === 403) {
                sessionEnded();
                return;
            }
            if (!response.ok) { throw new Error('HTTP ' + response.status); }

            var html = await response.text();
            var generated = response.headers.get('X-Schedule-Generated');
            if (generated) { lastUpdated.textContent = generated; }
            if (normalise(html) !== normalise(lastHtml)) { swap(html); }
            errorBox.textContent = '';
        } catch (e) {
            errorBox.textContent = 'Could not refresh the schedule. The times shown may be out of date. Still trying.';
        } finally {
            inFlight = false;
        }
    }

    // ---- Card state on first load, and when the user opens/closes a card ----
    applyCollapsed(board);

    // "toggle" does not bubble, so listen in the capture phase on the board.
    // Reading d.open (the real state) keeps storage right however the card changed.
    board.addEventListener('toggle', function (e) {
        var d = e.target;
        if (d.tagName !== 'DETAILS' || !d.hasAttribute('data-facility-id')) { return; }
        setCollapsed(d.getAttribute('data-facility-id'), !d.open);
    }, true);

    var controls = document.getElementById('card-controls');
    if (controls) {
        controls.hidden = false;
        document.getElementById('expand-all').addEventListener('click', function () {
            var keep = readCollapsed();
            cards().forEach(function (d) {
                d.open = true;
                keep = keep.filter(function (x) { return x !== d.getAttribute('data-facility-id'); });
            });
            writeCollapsed(keep);
        });
        document.getElementById('collapse-all').addEventListener('click', function () {
            var ids = readCollapsed();
            cards().forEach(function (d) {
                d.open = false;
                var id = d.getAttribute('data-facility-id');
                if (ids.indexOf(id) === -1) { ids.push(id); }
            });
            writeCollapsed(ids);
        });
    }

    setInterval(refresh, 5000);

    document.addEventListener('visibilitychange', function () {
        if (!document.hidden) { refresh(); }
    });

    toggle.addEventListener('click', function () {
        paused = !paused;
        toggle.textContent = paused ? 'Resume auto-refresh' : 'Pause auto-refresh';
        if (!paused) { refresh(); }
    });
})();