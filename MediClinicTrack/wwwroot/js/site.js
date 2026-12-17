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

// Login page: rotate the quotes in the brand panel every 6 seconds.
// Pauses while the pointer or keyboard focus is on them, and with the Pause button
// (WCAG 2.2.2). With "reduce motion" on, the swap is instant (site.css has no transition then).
(function () {
    var box = document.querySelector("[data-quotes]");
    if (!box) return;
    var quotes = box.querySelectorAll(".quote");
    var dots = box.querySelectorAll(".quote-dots span");
    var pauseButton = box.querySelector("[data-quotes-pause]");
    if (quotes.length < 2) return;

    var index = 0;
    var paused = false;
    var hovering = false;

    function show(next) {
        quotes[index].classList.remove("is-active");
        if (dots[index]) dots[index].classList.remove("is-active");
        index = next;
        quotes[index].classList.add("is-active");
        if (dots[index]) dots[index].classList.add("is-active");
    }

    setInterval(function () {
        if (paused || hovering || document.hidden) return;
        show((index + 1) % quotes.length);
    }, 6000);

    box.addEventListener("mouseenter", function () { hovering = true; });
    box.addEventListener("mouseleave", function () { hovering = false; });
    box.addEventListener("focusin", function () { hovering = true; });
    box.addEventListener("focusout", function () { hovering = false; });

    if (pauseButton) {
        pauseButton.addEventListener("click", function () {
            paused = !paused;
            pauseButton.setAttribute("aria-pressed", paused ? "true" : "false");
            pauseButton.textContent = paused ? "Play quotes" : "Pause quotes";
        });
    }
})();

// Live character counter for textareas with data-char-count="max": shows "n/max" under the field.
// The limit itself is the textarea's maxlength and the server's own check; this only helps.
(function () {
    document.querySelectorAll("textarea[data-char-count]").forEach(function (area) {
        var max = parseInt(area.getAttribute("data-char-count"), 10);
        var out = document.querySelector("[data-char-count-for='" + area.id + "']");
        if (!out || !max) return;
        function update() {
            var n = area.value.length;
            out.textContent = n + "/" + max;
            out.classList.toggle("is-near", n >= max * 0.9);
        }
        area.addEventListener("input", update);
        update();
    });
})();

// Motion helpers. Everything below does nothing when the device asks for reduced motion:
// numbers and charts are then simply shown as they are.
var mctMotionOk = window.matchMedia && window.matchMedia("(prefers-reduced-motion: no-preference)").matches;

// KPI numbers (data-count-up) count up from 0 the first time they scroll into view.
// The real number is in the HTML from the start, so without JavaScript nothing is lost.
(function () {
    var items = document.querySelectorAll("[data-count-up]");
    if (!items.length || !mctMotionOk || !("IntersectionObserver" in window)) return;

    function run(el) {
        var match = /^(\d+)(%?)$/.exec(el.textContent.trim());
        if (!match) return;
        var target = parseInt(match[1], 10);
        var suffix = match[2];
        if (target === 0) return;
        var start = null;
        var duration = 900;
        function frame(now) {
            if (start === null) start = now;
            var t = Math.min(1, (now - start) / duration);
            var eased = 1 - Math.pow(1 - t, 3);
            el.textContent = Math.round(target * eased) + suffix;
            if (t < 1) requestAnimationFrame(frame);
        }
        el.textContent = "0" + suffix;
        requestAnimationFrame(frame);
    }

    var observer = new IntersectionObserver(function (entries) {
        entries.forEach(function (entry) {
            if (!entry.isIntersecting) return;
            observer.unobserve(entry.target);
            run(entry.target);
        });
    }, { threshold: 0.4 });

    items.forEach(function (el) { observer.observe(el); });
})();

// Line charts (data-draw-chart) draw their line when scrolled into view.
(function () {
    var charts = document.querySelectorAll("[data-draw-chart]");
    if (!charts.length || !mctMotionOk || !("IntersectionObserver" in window)) return;

    var observer = new IntersectionObserver(function (entries) {
        entries.forEach(function (entry) {
            if (!entry.isIntersecting) return;
            observer.unobserve(entry.target);
            entry.target.classList.add("is-drawn");
        });
    }, { threshold: 0.35 });

    charts.forEach(function (chart) {
        chart.classList.add("is-armed");   // hides the line until it is drawn
        observer.observe(chart);
    });
})();
