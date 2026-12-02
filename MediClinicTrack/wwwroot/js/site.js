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
