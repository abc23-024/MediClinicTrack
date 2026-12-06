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

        board.innerHTML = html;
        lastHtml = html;

        var after = board.querySelectorAll('.schedule-scroll');
        after.forEach(function (el, i) { el.scrollLeft = lefts[i] || 0; });
        if (focused >= 0 && after[focused]) { after[focused].focus(); }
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