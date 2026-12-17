// Please see documentation at https://learn.microsoft.com/aspnet/core/client-side/bundling-and-minification
// for details on configuring this project to bundle and minify static web assets.

// Write your JavaScript code.

// Forms with data-confirm="message" ask before submitting (e.g. Deactivate account).
// The server still checks the role and the rules; this only prevents a slip of the finger.
document.addEventListener("submit", function (event) {
    var message = event.target.getAttribute("data-confirm");
    if (message && !window.confirm(message)) {
        event.preventDefault();
    }
});

// Buttons with data-copy-target="inputId" copy that input's value (e.g. the set-password link).
document.addEventListener("click", function (event) {
    var button = event.target.closest("[data-copy-target]");
    if (!button) return;
    var input = document.getElementById(button.getAttribute("data-copy-target"));
    var status = document.getElementById("copy-status");
    input.select();
    var done = function () { if (status) status.textContent = "Link copied."; };
    if (navigator.clipboard) {
        navigator.clipboard.writeText(input.value).then(done, function () {
            if (status) status.textContent = "Could not copy. Select the link and press Ctrl+C.";
        });
    } else {
        document.execCommand("copy");
        done();
    }
});

// Show / hide password buttons: <button data-toggle-password="inputId" aria-pressed="false">.
// The button's label tells screen readers what it will do next.
document.addEventListener("click", function (event) {
    var button = event.target.closest("[data-toggle-password]");
    if (!button) return;
    var input = document.getElementById(button.getAttribute("data-toggle-password"));
    var show = input.type === "password";
    input.type = show ? "text" : "password";
    button.setAttribute("aria-pressed", show ? "true" : "false");
    button.setAttribute("aria-label", show ? "Hide password" : "Show password");
    button.querySelector("[data-eye='open']").hidden = show;
    button.querySelector("[data-eye='closed']").hidden = !show;
});

// Dark mode switch. Remembered on this device only.
// _ThemeInit.cshtml applies the saved choice before the page draws.
(function () {
    var root = document.documentElement;
    var buttons = document.querySelectorAll("[data-theme-toggle]");

    function isDark() { return root.getAttribute("data-bs-theme") === "dark"; }

    // The switch says whether it is on (screen readers announce "on" / "off").
    function showState() {
        buttons.forEach(function (b) { b.setAttribute("aria-checked", isDark() ? "true" : "false"); });
    }

    buttons.forEach(function (button) {
        button.addEventListener("click", function () {
            var on = !isDark();
            if (on) root.setAttribute("data-bs-theme", "dark");
            else root.removeAttribute("data-bs-theme");
            localStorage.setItem("mct-theme", on ? "dark" : "light");
            showState();
        });
    });

    showState();
})();

// ===== Icon buttons and tooltips =====
// The words stay in the page (screen readers still read them); CSS hides them on mouse devices.
(function () {
    var icons = [
        [/^(previous)/i, "<path d='M15 6l-6 6 6 6'/>"],
        [/^next/i, "<path d='M9 6l6 6-6 6'/>"],
        [/^(back|go to|return)/i, "<path d='M19 12H5M11 6l-6 6 6 6'/>"],
        [/^today/i, "<rect x='3' y='5' width='18' height='16' rx='2'/><path d='M3 10h18M8 3v4M16 3v4M9 15l2 2 4-4'/>"],
        [/^pause/i, "<path d='M9 5v14M15 5v14'/>"],
        [/^resume/i, "<path d='M7 5l12 7-12 7z'/>"],
        [/^expand/i, "<path d='M7 10l5-5 5 5M7 14l5 5 5-5'/>"],
        [/^collapse/i, "<path d='M7 5l5 5 5-5M7 19l5-5 5 5'/>"],
        [/^(search|find)/i, "<circle cx='11' cy='11' r='7'/><path d='M20 20l-4-4'/>"],
        [/^(apply|clear).*filter/i, "<path d='M3 5h18l-7 8v6l-4-2v-4z'/>"],
        [/^(add|create|register|request|book)/i, "<path d='M12 5v14M5 12h14'/>"],
        [/^(save)/i, "<path d='M5 4h11l3 3v13H5zM8 4v5h7M8 20v-6h8v6'/>"],
        [/^(show|open|see|view|my |working)/i, "<path d='M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7S2 12 2 12z'/><circle cx='12' cy='12' r='3'/>"],
        [/^(deactivate|remove|decline|cancel)/i, "<circle cx='12' cy='12' r='9'/><path d='M9 9l6 6M15 9l-6 6'/>"],
        [/^copy/i, "<rect x='8' y='8' width='12' height='12' rx='2'/><path d='M16 8V4H4v12h4'/>"],
        [/^(send|make a new link)/i, "<path d='M21 3L3 11l7 3 3 7z'/>"]
    ];

    function words(el) {
        var copy = el.cloneNode(true);
        copy.querySelectorAll(".visually-hidden, svg").forEach(function (n) { n.remove(); });
        return copy.textContent.replace(/\s+/g, " ").trim();
    }

    function enhance() {
        document.querySelectorAll(".btn").forEach(function (button) {
            // Confirmations of destructive actions and the sign-in button keep their words.
            if (button.querySelector(".btn-label") || button.matches(".btn-danger, .btn-auth, .btn-close")) return;
            var text = words(button);
            var match = icons.filter(function (i) { return i[0].test(text); })[0];
            if (!match) return;
            var label = document.createElement("span");
            label.className = "btn-label";
            Array.from(button.childNodes).forEach(function (n) {
                if (n.nodeName.toLowerCase() !== "svg") label.appendChild(n);
            });
            if (!button.querySelector("svg")) {
                button.insertAdjacentHTML("afterbegin",
                    "<svg class='icon' width='20' height='20' viewBox='0 0 24 24' fill='none' stroke='currentColor' stroke-width='1.8' stroke-linecap='round' stroke-linejoin='round' aria-hidden='true'>" + match[1] + "</svg>");
            }
            button.appendChild(label);
            button.classList.add("icon-only");
            button.setAttribute("data-tip", text);
        });
    }

    var tip = document.createElement("div");
    tip.id = "tip";
    tip.hidden = true;
    tip.setAttribute("aria-hidden", "true");
    document.body.appendChild(tip);

    function tipFor(target) {
        var el = target.closest && target.closest("[data-tip], .app-nav-link, .app-help, .app-icon-btn, .theme-switch, .back-button, .password-toggle");
        if (!el) return null;
        var rail = el.matches(".app-nav-link, .app-help");
        if (rail && !window.matchMedia("(min-width: 992px) and (hover: hover)").matches) return null;
        // A native title would draw a second tooltip on top of ours.
        if (el.title) { el.setAttribute("data-tip", el.title); el.removeAttribute("title"); }
        var text = el.matches(".password-toggle") ? el.getAttribute("aria-label")
            : el.getAttribute("data-tip") || el.getAttribute("aria-label") || words(el);
        return { el: el, text: text, right: rail };
    }

    function show(event) {
        var found = tipFor(event.target);
        if (!found) { tip.hidden = true; return; }
        tip.textContent = found.text;
        tip.hidden = false;
        var box = found.el.getBoundingClientRect();
        var left = found.right ? box.right + 10 : box.left + (box.width - tip.offsetWidth) / 2;
        var top = found.right ? box.top + (box.height - tip.offsetHeight) / 2 : box.bottom + 8;
        if (top + tip.offsetHeight > window.innerHeight) top = box.top - tip.offsetHeight - 8;
        tip.style.left = Math.max(8, Math.min(left, window.innerWidth - tip.offsetWidth - 8)) + "px";
        tip.style.top = top + "px";
    }

    function hide() { tip.hidden = true; }
    document.addEventListener("mouseover", show);
    document.addEventListener("focusin", show);
    document.addEventListener("focusout", hide);
    document.addEventListener("click", hide);
    document.addEventListener("scroll", hide, true);
    document.addEventListener("keydown", function (e) { if (e.key === "Escape") hide(); });

    enhance();
    // The schedule replaces its board and renames its pause button while the page is open.
    new MutationObserver(enhance).observe(document.querySelector("main") || document.body, { childList: true, subtree: true });
})();

// ===== Loading states: a top bar between pages and a spinner on the pressed button =====
(function () {
    var bar = document.createElement("div");
    bar.id = "page-loader";
    bar.hidden = true;
    bar.setAttribute("role", "progressbar");
    bar.setAttribute("aria-label", "Loading");
    document.body.appendChild(bar);

    // setTimeout lets other handlers (confirm box, validation) cancel first.
    document.addEventListener("submit", function (event) {
        var button = event.submitter;
        setTimeout(function () {
            if (event.defaultPrevented) return;
            bar.hidden = false;
            if (button) button.classList.add("is-loading");
        });
    });

    document.addEventListener("click", function (event) {
        var link = event.target.closest("a[href]");
        if (!link || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        if (link.target || link.hasAttribute("download") || link.getAttribute("href").charAt(0) === "#" || link.origin !== location.origin) return;
        setTimeout(function () { if (!event.defaultPrevented) bar.hidden = false; });
    });

    // Coming back with the browser's Back button must not leave a spinner running.
    window.addEventListener("pageshow", function () {
        bar.hidden = true;
        document.querySelectorAll(".is-loading").forEach(function (b) { b.classList.remove("is-loading"); });
    });
})();
