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
            draw(entry.target);
        });
    }, { threshold: 0.35 });

    // The line's own length (in px) is used as one long dash, then slid into place.
    function arm(chart) {
        var line = chart.querySelector(".line");
        if (!line || !line.getTotalLength) return false;
        var length = line.getTotalLength();
        if (!length) return false;
        line.style.strokeDasharray = length + " " + length;
        line.style.strokeDashoffset = String(length);
        chart.classList.add("is-armed");   // hides dots and labels until the line is drawn
        return true;
    }

    function draw(chart) {
        var line = chart.querySelector(".line");
        chart.classList.add("is-drawn");
        if (!line) return;
        line.getBoundingClientRect();   // make sure the start position is painted first
        line.style.transition = "stroke-dashoffset 1.4s cubic-bezier(0.4, 0, 0.2, 1)";
        line.style.strokeDashoffset = "0";
    }

    charts.forEach(function (chart) {
        if (arm(chart)) observer.observe(chart);
    });
})();

// ===== Phase 4 micro-interactions =====

// Clear (x) button inside text fields that have a value. Not on password fields.
// Clearing fades the text out, empties the field and puts the cursor back in it.
// The button is skipped by Tab (tabindex -1): keyboard users can also press Escape in the field.
(function () {
    var selector = "input.form-control[type=text], input.form-control[type=search], input.form-control[type=email], input.form-control[type=tel], input.form-control:not([type])";
    document.querySelectorAll(selector).forEach(function (input) {
        if (input.readOnly || input.disabled) return;
        var host = input.parentElement;
        if (!host.classList.contains("input-icon")) {
            var wrap = document.createElement("div");
            wrap.className = "has-clear";
            host.insertBefore(wrap, input);
            wrap.appendChild(input);
            host = wrap;
        }
        var label = input.id ? document.querySelector("label[for='" + input.id + "']") : null;
        var button = document.createElement("button");
        button.type = "button";
        button.className = "input-clear";
        button.tabIndex = -1;
        button.setAttribute("aria-label", "Clear " + (label ? label.textContent.trim() : "field"));
        button.innerHTML = "<svg width='16' height='16' viewBox='0 0 24 24' fill='none' stroke='currentColor' stroke-width='2' stroke-linecap='round' aria-hidden='true' focusable='false'><path d='M6 6l12 12M18 6L6 18'/></svg>";
        host.appendChild(button);

        function sync() { button.hidden = input.value.length === 0; }

        function clear() {
            var finish = function () {
                input.value = "";
                input.classList.remove("is-clearing");
                input.dispatchEvent(new Event("input", { bubbles: true }));
                input.dispatchEvent(new Event("change", { bubbles: true }));
                sync();
                input.focus();
            };
            if (mctMotionOk) {
                input.classList.add("is-clearing");
                setTimeout(finish, 160);
            } else {
                finish();
            }
        }

        button.addEventListener("click", clear);
        input.addEventListener("input", sync);
        input.addEventListener("keydown", function (e) {
            if (e.key === "Escape" && input.value) { e.preventDefault(); clear(); }
        });
        sync();
    });
})();

// Submit buttons swap their label briefly ("Sign in" -> "Signing in..."). The real submit is
// never blocked: the button is not disabled, and a form that was stopped (validation errors,
// a "Are you sure?" answered No) keeps its label.
(function () {
    document.addEventListener("submit", function (event) {
        if (event.defaultPrevented) return;
        var form = event.target;
        var button = event.submitter || form.querySelector("button[type=submit], button:not([type])");
        if (!button || !button.classList.contains("btn")) return;
        var busy = button.getAttribute("data-busy-label") || "Please wait…";
        if (button.dataset.idleHtml === undefined) button.dataset.idleHtml = button.innerHTML;
        button.classList.add("is-busy");
        button.textContent = busy;
        setTimeout(function () { restore(button); }, 5000);   // e.g. a download: nothing navigates
    });

    function restore(button) {
        if (button.dataset.idleHtml === undefined) return;
        button.innerHTML = button.dataset.idleHtml;
        delete button.dataset.idleHtml;
        button.classList.remove("is-busy");
    }

    // Back button (page restored from cache): put the labels back.
    window.addEventListener("pageshow", function () {
        document.querySelectorAll(".btn.is-busy").forEach(restore);
    });
})();

// Errors shake once when they appear after a submit (client-side validation adds the classes).
(function () {
    if (!mctMotionOk || !("MutationObserver" in window)) return;
    var observer = new MutationObserver(function (records) {
        records.forEach(function (r) {
            var el = r.target;
            if (r.attributeName !== "class" || !el.classList) return;
            if ((el.classList.contains("input-validation-error") || el.classList.contains("validation-summary-errors"))
                && !(r.oldValue || "").match(/input-validation-error|validation-summary-errors/)) {
                el.classList.remove("shake-once");
                void el.offsetWidth;   // restart the animation
                el.classList.add("shake-once");
            }
        });
    });
    document.querySelectorAll("form").forEach(function (form) {
        observer.observe(form, { subtree: true, attributes: true, attributeFilter: ["class"], attributeOldValue: true });
    });
})();
